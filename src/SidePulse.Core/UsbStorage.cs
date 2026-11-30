using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SidePulse.Core;

public sealed record DotUsbDevice(byte Bus, byte Address, string Serial, string Version);
public sealed record StorageStatus(bool Saved, bool Active, string State);
public sealed record StorageReply(string Serial, string Device, bool Saved, bool Active, string State);

/// <summary>Dot SPS1 storage protocol. OUT commands are never replayed after an uncertain result.</summary>
public static class UsbStorage
{
    public static StorageStatus Decode(byte[] bytes)
    {
        if (bytes.Length != 8 || !bytes.AsSpan(0, 4).SequenceEqual("SPS1"u8) || bytes[4] > 1 || bytes[5] > 1 || bytes[6] > 2 || bytes[7] != 0)
            throw new InvalidDataException("Invalid SPS1 status. The Dot may need newer firmware; Pro does not support storage control.");
        return new(bytes[4] != 0, bytes[5] != 0, new[] { "READY", "BUSY", "FAILED" }[bytes[6]]);
    }

    public static DotUsbDevice DecodeInfo(byte bus, byte address, byte[] data)
    {
        if (data.Length != 48 || !data.AsSpan(0, 4).SequenceEqual("SPI1"u8) || data[4] != 1 || data[5] is < 1 or > 3 || data[6] is not 2 and not 4
            || (data[7] & ~7) != 0 || data[43] != 0 || data.AsSpan(44).ContainsAnyExcept((byte)0)) throw new InvalidDataException("Invalid Dot USB identity.");
        var end = Array.IndexOf(data, (byte)0, 12, 32);
        if (end < 0 || data.AsSpan(12, end - 12).ToArray().Any(b => b is < 33 or > 126)) throw new InvalidDataException("Invalid Dot firmware version bytes.");
        var version = Encoding.ASCII.GetString(data, 12, end - 12);
        if (version.Length == 0 || version.Any(c => c is < '!' or > '~')) throw new InvalidDataException("Invalid Dot firmware version.");
        var serial = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        return new(bus, address, serial == 0 ? "unassigned" : $"SPD-{serial:D6}", version);
    }

    public static async Task<StorageStatus> Save(Func<StorageStatus> read, Action<bool> write, bool enabled, CancellationToken token = default)
    {
        var before = read();
        if (before.State == "BUSY") throw new IOException("Dot is saving a setting. Try again when it finishes.");
        if (before.Saved == enabled && before.State == "READY") return before;
        token.ThrowIfCancellationRequested();
        write(enabled); // Never retry this OUT, even after a timeout or disconnect.
        var watch = Stopwatch.StartNew();
        do
        {
            var status = read();
            if (status.State == "FAILED") throw new IOException("Dot could not save the storage preference.");
            if (status.State == "READY" && status.Saved == enabled) return status;
            await Task.Delay(20, token);
        } while (watch.Elapsed < TimeSpan.FromSeconds(5));
        throw new IOException("Storage save acknowledgement lost. Check status before retrying.");
    }

    public static async Task<IReadOnlyList<StorageReply>> Execute(string action, string? selector, bool reconnect, CancellationToken token = default)
    {
        if (action is not "status" and not "on" and not "off") throw new ArgumentException("Storage action must be status, on or off.");
        using var usb = new DotUsb();
        var all = usb.Discover();
        var devices = selector is null ? all : all.Where(d => d.Serial == selector || $"usb:{d.Bus}:{d.Address}" == selector).ToArray();
        if (devices.Count == 0) throw new IOException("No compatible Dot found. Use its SPD serial or usb:BUS:ADDRESS; check USB access and firmware.");
        if (action != "status" && devices.Count != 1) throw new IOException("Select one Dot using --device SERIAL or usb:BUS:ADDRESS.");
        var results = new List<StorageReply>();
        foreach (var device in devices)
        {
            token.ThrowIfCancellationRequested();
            var currentDevice = device;
            var status = usb.Status(device);
            if (action != "status")
            {
                var enabled = action == "on";
                // A saved setting may be changed without disconnecting any mounted filesystem.
                // Reconnect is permitted only when storage is currently inactive; disabling an active
                // volume requires host ejection first, which this version deliberately leaves manual.
                if (reconnect && status.Active && status.Active != enabled)
                    throw new IOException("Storage is active. Omit --reconnect, safely eject the Dot in your OS, then unplug and reconnect to apply the saved setting.");
                if (reconnect && status.Active != enabled && (device.Serial == "unassigned" || all.Count(d => d.Serial == device.Serial) != 1))
                    throw new IOException("A unique assigned serial is required to verify reconnect.");
                status = await Save(() => usb.Status(device), value => usb.Set(device, value), enabled, token);
                if (reconnect && status.Active != enabled)
                {
                    usb.Reconnect(device);
                    await Task.Delay(2100, token);
                    var watch = Stopwatch.StartNew();
                    var verified = false;
                    do
                    {
                        var matches = usb.Discover().Where(d => d.Serial == device.Serial).ToArray();
                        if (matches.Length == 1)
                        {
                            status = usb.Status(matches[0]);
                            if (status == new StorageStatus(enabled, enabled, "READY")) { currentDevice = matches[0]; verified = true; break; }
                        }
                        await Task.Delay(200, token);
                    } while (watch.Elapsed < TimeSpan.FromSeconds(8));
                    if (!verified) throw new IOException("Setting saved; USB reconnect was not verified. Check status after reconnecting the Dot.");
                }
            }
            results.Add(new(currentDevice.Serial, $"usb:{currentDevice.Bus}:{currentDevice.Address}", status.Saved, status.Active, status.State));
        }
        return results;
    }
}

/// <summary>libusb endpoint-zero control requests; never claims, detaches or resets interfaces.</summary>
internal sealed class DotUsb : IDisposable
{
    private readonly IntPtr context;
    private static readonly Lazy<IntPtr> SharedContext = new(CreateContext);
    static DotUsb()
    {
        NativeLibrary.SetDllImportResolver(typeof(DotUsb).Assembly, (name, assembly, path) =>
        {
            if (name != "spn-libusb") return IntPtr.Zero;
            var names = OperatingSystem.IsWindows() ? new[] { "libusb-1.0.dll" } : OperatingSystem.IsMacOS() ? new[] { "libusb-1.0.dylib", "/opt/homebrew/lib/libusb-1.0.dylib", "/usr/local/lib/libusb-1.0.dylib" } : new[] { "libusb-1.0.so.0", "libusb-1.0.so" };
            foreach (var candidate in names) if (NativeLibrary.TryLoad(candidate, assembly, path, out var handle)) return handle;
            throw new DllNotFoundException("Dot USB control requires libusb 1.0. On Windows install UsbDk and libusb with UsbDk support; keep the mass-storage driver installed.");
        });
    }
    public DotUsb() => context = SharedContext.Value;
    private static IntPtr CreateContext()
    {
        Check(Init(out var context));
        try
        {
            if (OperatingSystem.IsWindows()) Check(SetOption(context, 1)); // LIBUSB_OPTION_USE_USBDK
        }
        catch { Exit(context); throw; }
        return context;
    }
    public IReadOnlyList<DotUsbDevice> Discover()
    {
        var result = new List<DotUsbDevice>();
        var count = GetList(context, out var list);
        Check(count.ToInt64());
        try
        {
            for (long i = 0; i < count.ToInt64(); i++)
            {
                var device = Marshal.ReadIntPtr(list, checked((int)i * IntPtr.Size));
                var descriptor = new byte[18]; Check(GetDescriptor(device, descriptor));
                if (BitConverter.ToUInt16(descriptor, 8) != 0x1a86 || BitConverter.ToUInt16(descriptor, 10) != 0xfe10) continue;
                var bus = GetBus(device); var address = GetAddress(device);
                Check(Open(device, out var handle));
                try { result.Add(UsbStorage.DecodeInfo(bus, address, Transfer(handle, 0xc0, 0x54, 0, 48))); }
                finally { Close(handle); }
            }
        }
        finally { FreeList(list, 1); }
        return result;
    }
    private byte[] On(DotUsbDevice selected, byte type, byte request, ushort value, int size)
    {
        var count = GetList(context, out var list); Check(count.ToInt64());
        try
        {
            for (long i = 0; i < count.ToInt64(); i++)
            {
                var device = Marshal.ReadIntPtr(list, checked((int)i * IntPtr.Size));
                if (GetBus(device) != selected.Bus || GetAddress(device) != selected.Address) continue;
                var descriptor = new byte[18]; Check(GetDescriptor(device, descriptor));
                if (BitConverter.ToUInt16(descriptor, 8) != 0x1a86 || BitConverter.ToUInt16(descriptor, 10) != 0xfe10) continue;
                Check(Open(device, out var handle));
                try
                {
                    if (UsbStorage.DecodeInfo(selected.Bus, selected.Address, Transfer(handle, 0xc0, 0x54, 0, 48)) != selected)
                        throw new IOException("The selected USB device changed.");
                    return Transfer(handle, type, request, value, size);
                }
                finally { Close(handle); }
            }
        }
        finally { FreeList(list, 1); }
        throw new IOException("Selected Dot disconnected.");
    }
    public StorageStatus Status(DotUsbDevice device) => UsbStorage.Decode(On(device, 0xc0, 0x53, 0, 8));
    public void Set(DotUsbDevice device, bool enabled) => On(device, 0x40, 0x52, (ushort)(enabled ? 1 : 0), 0);
    public void Reconnect(DotUsbDevice device) => On(device, 0x40, 0x55, 0, 0);
    private static byte[] Transfer(IntPtr handle, byte type, byte request, ushort value, int size)
    {
        var bytes = new byte[size]; var count = Control(handle, type, request, value, 0x5350, bytes, (ushort)size, 1000); Check(count);
        if (count != size) throw new IOException("Short Dot USB transfer. Result may be uncertain; check status before retrying.");
        return bytes;
    }
    private static void Check(long result)
    {
        if (result < 0) throw new IOException($"Dot USB request failed ({result}). Check permissions, libusb/UsbDk installation and firmware. Do not replace the mass-storage driver.");
    }
    // Keep one context for the process lifetime: repeated libusb_exit can hang on macOS.
    // All device handles and enumeration lists are still released after each operation.
    public void Dispose() { }
    [DllImport("spn-libusb", EntryPoint = "libusb_init", CallingConvention = CallingConvention.Cdecl)] private static extern int Init(out IntPtr context);
    [DllImport("spn-libusb", EntryPoint = "libusb_exit", CallingConvention = CallingConvention.Cdecl)] private static extern void Exit(IntPtr context);
    [DllImport("spn-libusb", EntryPoint = "libusb_set_option", CallingConvention = CallingConvention.Cdecl)] private static extern int SetOption(IntPtr context, int option);
    [DllImport("spn-libusb", EntryPoint = "libusb_get_device_list", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr GetList(IntPtr context, out IntPtr list);
    [DllImport("spn-libusb", EntryPoint = "libusb_free_device_list", CallingConvention = CallingConvention.Cdecl)] private static extern void FreeList(IntPtr list, int unref);
    [DllImport("spn-libusb", EntryPoint = "libusb_get_device_descriptor", CallingConvention = CallingConvention.Cdecl)] private static extern int GetDescriptor(IntPtr device, [Out] byte[] descriptor);
    [DllImport("spn-libusb", EntryPoint = "libusb_get_bus_number", CallingConvention = CallingConvention.Cdecl)] private static extern byte GetBus(IntPtr device);
    [DllImport("spn-libusb", EntryPoint = "libusb_get_device_address", CallingConvention = CallingConvention.Cdecl)] private static extern byte GetAddress(IntPtr device);
    [DllImport("spn-libusb", EntryPoint = "libusb_open", CallingConvention = CallingConvention.Cdecl)] private static extern int Open(IntPtr device, out IntPtr handle);
    [DllImport("spn-libusb", EntryPoint = "libusb_close", CallingConvention = CallingConvention.Cdecl)] private static extern void Close(IntPtr handle);
    [DllImport("spn-libusb", EntryPoint = "libusb_control_transfer", CallingConvention = CallingConvention.Cdecl)] private static extern int Control(IntPtr handle, byte type, byte request, ushort value, ushort index, [In, Out] byte[] data, ushort length, uint timeout);
}
