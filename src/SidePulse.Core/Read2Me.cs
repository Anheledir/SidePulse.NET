using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace SidePulse.Core;

public sealed record Read2MeStatus(byte State, byte Error, byte Target, uint TransferId, uint Total, uint Received, uint Symbols, uint Capacity, ushort PayloadCrc, uint ReadRequests);

/// <summary>READ2ME v1 framing from the public SidePulse protocol. Never retries a firmware transfer.</summary>
public static class Read2Me
{
    private static readonly int[] Start = [16, 16, 1, 2, 3, 4];
    private static readonly int[] Stop = [17, 17, 4, 3, 2, 1];
    public static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (var value in bytes)
        {
            crc ^= (ushort)(value << 8);
            for (var i = 0; i < 8; i++) crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    public static int[] Frame(uint id, int total, int offset, ReadOnlySpan<byte> bytes)
    {
        if (id == 0 || total <= 0 || offset < 0 || bytes.Length is < 1 or > 512 || (long)offset + bytes.Length > total)
            throw new ArgumentException("Invalid READ2ME chunk.");
        var packet = new byte[30 + bytes.Length];
        packet[0] = 1; BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(1), id); packet[5] = 12;
        "FIRMWARE.BIN"u8.CopyTo(packet.AsSpan(6));
        // FIRMWARE.BIN is 12 ASCII bytes.
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(18), (uint)total);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(22), (uint)offset);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(26), (ushort)bytes.Length);
        bytes.CopyTo(packet.AsSpan(28));
        // Header = 28 bytes; CRC follows the payload.
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(28 + bytes.Length), Crc(packet.AsSpan(0, 28 + bytes.Length)));
        return Start.Concat(packet.SelectMany(b => new[] { b >> 4, b & 15 })).Concat(Stop).ToArray();
    }

    public static Read2MeStatus Decode(byte[] sector)
    {
        if (sector.Length != 512 || !sector.AsSpan(256, 13).SequenceEqual("<!--READ2ME1:"u8) || !sector.AsSpan(397, 4).SequenceEqual("-->\n"u8))
            throw new InvalidDataException("Invalid READ2ME status envelope.");
        var encoded = System.Text.Encoding.ASCII.GetString(sector, 269, 128);
        if (encoded.Any(c => !"0123456789abcdef".Contains(c))) throw new InvalidDataException("Invalid READ2ME status hex.");
        var data = Convert.FromHexString(encoded);
        uint U(int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
        if (!data.AsSpan(0, 8).SequenceEqual("READ2ME1"u8) || data[8] != 1 || data[9] > 4 || data[10] > 8 || data[11] > 2
            || Crc(data.AsSpan(0, 62)) != BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(62)))
            throw new InvalidDataException("Invalid or torn READ2ME status; firmware may be too old.");
        return new(data[9], data[10], data[11], U(12), U(16), U(20), U(32), U(40), BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(44)), U(50));
    }

    public static async Task Upload(Func<int, byte[]> read, byte[] payload, CancellationToken token = default)
    {
        var before = Decode(read(18));
        if (payload.Length == 0 || payload.Length > before.Capacity || before.State is 1 or 2) throw new IOException("READ2ME receiver is busy or image exceeds capacity.");
        // Verify exact address-symbol delivery before beginning an upload.
        foreach (var symbol in Start.Append(16)) read(symbol);
        var probe = Decode(read(18));
        if (unchecked(probe.Symbols - before.Symbols) != 7 || probe.ReadRequests == before.ReadRequests)
            throw new IOException("Control reads were cached or aggregated. No firmware upload was started.");
        uint id;
        do { id = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4)); } while (id == 0 || id == before.TransferId);
        var final = false;
        try
        {
            Read2MeStatus status = probe;
            for (var offset = 0; offset < payload.Length; offset += 512)
            {
                token.ThrowIfCancellationRequested();
                var length = Math.Min(512, payload.Length - offset);
                final |= offset + length == payload.Length;
                foreach (var symbol in Frame(id, payload.Length, offset, payload.AsSpan(offset, length))) read(symbol);
                var deadline = Stopwatch.StartNew();
                do
                {
                    status = Decode(read(18));
                    if (status.TransferId == id && status.Total == payload.Length && status.Target == 2 && status.Received == offset + length && status.Error == 0) break;
                    if (status.Error != 0 && status.TransferId == id) throw new IOException("READ2ME receiver rejected the firmware chunk.");
                    await Task.Delay(10, token);
                } while (deadline.Elapsed < TimeSpan.FromSeconds(2));
                if (status.TransferId != id || status.Total != payload.Length || status.Target != 2 || status.Received != offset + length)
                    throw new IOException("Firmware acknowledgement lost. Do not replay; reconnect and check the installed version.");
            }
            var completion = Stopwatch.StartNew();
            while (status.State == 2 && completion.Elapsed < TimeSpan.FromSeconds(30))
            { await Task.Delay(20, token); status = Decode(read(18)); }
            if (status.TransferId != id || status.Total != payload.Length || status.Target != 2 || status.Received != payload.Length || status.State != 3 || status.Error != 0 || status.PayloadCrc != Crc(payload))
                throw new IOException("Firmware completion could not be verified. Reconnect and check its version before retrying.");
        }
        finally
        {
            // The final frame can reboot the board even when its acknowledgement is lost.
            if (final) await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }
}

/// <summary>Aligned, uncached Windows sector reads; no writes and no volume driver replacement.</summary>
internal sealed class WindowsRead2Me : IDisposable
{
    private readonly SafeFileHandle handle;
    private readonly IntPtr allocation;
    private readonly IntPtr aligned;
    public WindowsRead2Me(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The read-only firmware channel currently requires Windows. Use a writable mounted drive on other platforms.");
        Firmware.RejectLink(path);
        if (new FileInfo(path).Length != 19 * 512) throw new IOException("setup.html must be exactly 19 sectors.");
        if (!GetDiskFreeSpace(Path.GetPathRoot(Path.GetFullPath(path))!, out _, out var sector, out _, out _) || sector != 512)
            throw new IOException("READ2ME requires a volume with 512-byte sectors; address aggregation would corrupt the transfer.");
        handle = CreateFile(path, 0x80000000, 1 | 2, IntPtr.Zero, 3, 0x20000000 | 0x10000000, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        allocation = Marshal.AllocHGlobal(8192);
        aligned = new IntPtr((allocation.ToInt64() + 4095) & ~4095L);
    }
    public byte[] Read(int symbol)
    {
        if (symbol is < 0 or > 18) throw new ArgumentOutOfRangeException(nameof(symbol));
        if (!SetFilePointerEx(handle, symbol * 512L, out _, 0) || !ReadFile(handle, aligned, 512, out var count, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (count != 512) throw new IOException("Short READ2ME sector read.");
        var result = new byte[512]; Marshal.Copy(aligned, result, 0, 512); return result;
    }
    public void Dispose() { handle.Dispose(); Marshal.FreeHGlobal(allocation); }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle handle, IntPtr buffer, uint count, out uint read, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFilePointerEx(SafeFileHandle handle, long offset, out long position, uint method);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetDiskFreeSpaceW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpace(string root, out uint cluster, out uint sector, out uint free, out uint total);
}
