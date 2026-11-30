using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SidePulse.Core;

public sealed record FirmwareDevice(string Root, string Product, string Version, string Serial);
public sealed record FirmwarePackage(string Product, string Version, byte[] Payload);
public sealed record FirmwareTransfer(string Device, string Serial, string Version, string State, bool DryRun);

/// <summary>Official customer OTA ZIP verification and mounted-device firmware transfer.</summary>
public static class Firmware
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    private static readonly string[] Files = ["FIRMWARE.BIN", "README.txt", "RELEASE_NOTES.txt", "SHA256SUMS.txt"];
    private const string DownloadRoot = "https://raw.githubusercontent.com/inteliwear/sidepulse/main/firmware";

    public static string NormalizeVersion(string value)
    {
        var match = Regex.Match(value, @"^v?(\d+)\.(\d+)(?:\.(\d+))?\z", RegexOptions.CultureInvariant);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var major) || !int.TryParse(match.Groups[2].Value, out var minor)
            || !int.TryParse(match.Groups[3].Success ? match.Groups[3].Value : "0", out var patch))
            throw new ArgumentException("Invalid firmware version. Use a version such as 1.1.17.");
        return $"{major}.{minor}.{patch}";
    }

    public static FirmwareDevice ReadDevice(string path)
    {
        if (path.StartsWith("usb:", StringComparison.Ordinal) || path.StartsWith("SPD-", StringComparison.Ordinal))
        {
            using var usb = new DotUsb();
            var matches = usb.Discover().Where(d => d.Serial == path || $"usb:{d.Bus}:{d.Address}" == path).ToArray();
            if (matches.Length != 1) throw new IOException("Select one connected Dot with an unambiguous USB identity.");
            var dotDevice = matches[0];
            return new($"usb:{dotDevice.Bus}:{dotDevice.Address}", "dot", dotDevice.Version, dotDevice.Serial);
        }
        var root = Path.GetFullPath(path);
        if (Path.GetFileName(root).Equals("LEDS.LED", StringComparison.OrdinalIgnoreCase)) root = Path.GetDirectoryName(root)!;
        var status = Path.Combine(root, "STATUS.TXT");
        RejectLink(root); RejectLink(status);
        using var stream = File.OpenRead(status);
        if (stream.Length > 65536) throw new IOException("Device status exceeds the size limit.");
        using var reader = new StreamReader(stream);
        var fields = reader.ReadToEnd().Replace("\0", "").Split('\n').Select(l => l.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        var dot = fields.ContainsKey("app_version") || fields.ContainsKey("app_build") && fields.ContainsKey("fw_state");
        var pro = fields.ContainsKey("release_version") || fields.ContainsKey("firmware_version") && fields.ContainsKey("firmware_slot");
        if (dot == pro) throw new IOException("STATUS.TXT does not identify a SidePulse Dot or Pro.");
        return new(root, dot ? "dot" : "pro", fields.GetValueOrDefault(dot ? "app_version" : "release_version", "unknown"), fields.GetValueOrDefault("serial", "unassigned"));
    }

    public static IReadOnlyList<FirmwareDevice> Discover(string? path = null)
    {
        if (path is not null) return [ReadDevice(path)];
        var result = new List<FirmwareDevice>();
        foreach (var device in DeviceTransport.Discover())
        {
            try { result.Add(ReadDevice(device.Path)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try
        {
            using var usb = new DotUsb();
            foreach (var dot in usb.Discover())
                if (!result.Any(d => d.Serial == dot.Serial && dot.Serial != "unassigned"))
                    result.Add(new($"usb:{dot.Bus}:{dot.Address}", "dot", dot.Version, dot.Serial));
        }
        catch (DllNotFoundException) { }
        catch (PlatformNotSupportedException) { }
        catch (IOException) when (result.Count > 0) { }
        if (result.Count == 0) throw new IOException("No mounted SidePulse found. Select its drive with --device.");
        return result;
    }

    public static Dictionary<string, string> ParseChecksums(byte[] data)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in new UTF8Encoding(false, true).GetString(data).Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(text)) continue;
            var m = Regex.Match(text, @"^([0-9a-fA-F]{64})  ([A-Za-z0-9_.-]+)\z", RegexOptions.CultureInvariant);
            if (!m.Success || !result.TryAdd(m.Groups[2].Value, m.Groups[1].Value)) throw new InvalidDataException("Invalid or duplicate firmware checksum.");
        }
        return result;
    }

    public static FirmwarePackage ReadPackage(byte[] data, string filename)
    {
        var m = Regex.Match(filename, @"^sidepulse-(dot|pro)-(\d+\.\d+\.\d+)-ota\.zip\z", RegexOptions.CultureInvariant);
        if (!m.Success) throw new InvalidDataException("Use a customer OTA ZIP named sidepulse-dot-VERSION-ota.zip or sidepulse-pro-VERSION-ota.zip.");
        if (data.Length > MaximumBytes) throw new InvalidDataException("Firmware package exceeds the size limit.");
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var prefix = zip.Entries.Any(e => e.FullName == "FIRMWARE.BIN") ? "" : filename[..^4] + "/";
        if (zip.Entries.Count != Files.Length || !zip.Entries.Select(e => e.FullName).Order().SequenceEqual(Files.Select(f => prefix + f).Order())
            || zip.Entries.Sum(e => e.Length) > MaximumBytes) throw new InvalidDataException("Unexpected or oversized files in firmware package.");
        var contents = new Dictionary<string, byte[]>();
        foreach (var name in Files)
        {
            using var entry = zip.GetEntry(prefix + name)!.Open();
            using var output = new MemoryStream(); entry.CopyTo(output); contents.Add(name, output.ToArray());
        }
        var checksums = ParseChecksums(contents["SHA256SUMS.txt"]);
        if (!checksums.Keys.Order().SequenceEqual(Files.Where(f => f != "SHA256SUMS.txt").Order())) throw new InvalidDataException("Firmware package checksums are incomplete.");
        foreach (var (name, digest) in checksums) Verify(contents[name], digest);
        var title = $"SidePulse {(m.Groups[1].Value == "dot" ? "Dot" : "Pro")} firmware update - version {m.Groups[2].Value}";
        if (Encoding.UTF8.GetString(contents["README.txt"]).Split('\n')[0].TrimEnd('\r') != title || contents["FIRMWARE.BIN"].Length == 0)
            throw new InvalidDataException("Firmware image is empty or package model/version does not match its filename.");
        return new(m.Groups[1].Value, NormalizeVersion(m.Groups[2].Value), contents["FIRMWARE.BIN"]);
    }

    private static void Verify(byte[] data, string digest)
    {
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(digest, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Firmware checksum mismatch.");
    }

    public static async Task<FirmwarePackage> LoadPackage(HttpClient client, string product, string? version, string? file, CancellationToken token = default)
    {
        if (product is not "dot" and not "pro") throw new ArgumentException("Unknown firmware product.");
        if (file is not null)
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("Firmware package exceeds the size limit.");
            using var output = new MemoryStream(); await stream.CopyToAsync(output, token);
            return ReadPackage(output.ToArray(), Path.GetFileName(file));
        }
        string[] versions;
        if (version is not null) versions = [NormalizeVersion(version)];
        else
        {
            var listing = await Download(client, "https://api.github.com/repos/inteliwear/sidepulse/contents/firmware?ref=main", 1024 * 1024, token);
            using var document = JsonDocument.Parse(listing);
            versions = document.RootElement.EnumerateArray().Where(e => e.GetProperty("type").GetString() == "dir")
                .Select(e => e.GetProperty("name").GetString()!).Where(n => Regex.IsMatch(n, @"^v\d+\.\d+\.\d+\z"))
                .Select(NormalizeVersion).Distinct().OrderByDescending(Version.Parse).ToArray();
        }
        foreach (var release in versions)
        {
            var name = $"sidepulse-{product}-{release}-ota.zip";
            var checksums = ParseChecksums(await Download(client, $"{DownloadRoot}/v{release}/SHA256SUMS.txt", 65536, token));
            if (!checksums.TryGetValue(name, out var digest)) continue;
            var bytes = await Download(client, $"{DownloadRoot}/v{release}/{name}", MaximumBytes, token);
            Verify(bytes, digest); return ReadPackage(bytes, name);
        }
        throw new IOException("No published firmware package found for this model/version.");
    }

    private static async Task<byte[]> Download(HttpClient client, string url, int maximum, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("SidePulse.NET");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[8192]; int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + count > maximum) throw new InvalidDataException("Firmware download exceeds the size limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public static async Task<FirmwareTransfer> Upgrade(FirmwareDevice device, FirmwarePackage package, bool dryRun, bool readOnly = false, CancellationToken token = default)
    {
        if (device.Product != package.Product) throw new InvalidDataException("Firmware model does not match the selected device.");
        var target = Version.Parse(NormalizeVersion(package.Version));
        var current = Version.Parse(NormalizeVersion(device.Version));
        if (target < current) throw new InvalidDataException("Firmware downgrade refused.");
        if (ReadDevice(device.Root) != device) throw new IOException("The selected device changed. Check its version again.");
        if (target == current) return new(device.Root, device.Serial, package.Version, "already-installed", dryRun);
        if (package.Payload.Length is 0 or > MaximumBytes) throw new InvalidDataException("Invalid firmware image size.");
        if (readOnly && device.Product != "pro") throw new InvalidDataException("Read-only firmware transfer is supported only by Pro.");
        if (dryRun) return new(device.Root, device.Serial, package.Version, "verified", true);
        token.ThrowIfCancellationRequested();
        using var lease = DeviceWriteLease.Acquire(device.Root);
        if (ReadDevice(device.Root) != device) throw new IOException("The selected device changed before the transfer.");
        if (device.Root.StartsWith("usb:", StringComparison.Ordinal))
        {
            var mounted = await PrepareDotDrive(device, token);
            return await Upgrade(mounted, package, false, false, token);
        }
        if (readOnly)
        {
            using var channel = new WindowsRead2Me(Path.Combine(device.Root, "setup.html"));
            await Read2Me.Upload(channel.Read, package.Payload, token);
        }
        else
        {
            var path = Path.Combine(device.Root, "FIRMWARE.BIN"); RejectLink(path);
            // No rename or directory fsync: the virtual FAT receiver consumes the existing destination.
            // FileShare.None also excludes other SPN firmware transfers while this handle is open.
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
            try { stream.Write(package.Payload); stream.Flush(true); }
            catch (IOException ex) { throw new IOException("Firmware transfer is uncertain. Keep connected for 10 seconds, reconnect and check the version before retrying.", ex); }
        }
        await Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None);
        // A successful transfer does not prove that the device installed the image.
        return new(device.Root, device.Serial, package.Version, "transferred-reconnect-to-confirm", false);
    }

    private static async Task<FirmwareDevice> PrepareDotDrive(FirmwareDevice device, CancellationToken token)
    {
        if (device.Serial == "unassigned") throw new IOException("A production serial is required to identify the Dot after reconnecting. Select a mounted drive instead.");
        using var usb = new DotUsb();
        var matches = usb.Discover().Where(d => d.Serial == device.Serial).ToArray();
        if (matches.Length != 1 || $"usb:{matches[0].Bus}:{matches[0].Address}" != device.Root || matches[0].Version != device.Version)
            throw new IOException("The selected Dot changed before preparing storage.");
        var status = usb.Status(matches[0]);
        if (status.State != "READY") throw new IOException("Dot storage is busy or failed. Check spn storage status.");
        if (!status.Active)
        {
            try { await UsbStorage.Execute("on", device.Serial, true, token); }
            finally
            {
                // Restore the saved preference before sending any image bytes, including
                // when the enable/reconnect acknowledgement was lost. Keep the drive active.
                if (!status.Saved) await UsbStorage.Execute("off", device.Serial, false, CancellationToken.None);
            }
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var drives = new List<FirmwareDevice>();
            foreach (var mounted in DeviceTransport.Discover())
            {
                try
                {
                    var candidate = ReadDevice(mounted.Path);
                    if (candidate.Serial == device.Serial && candidate.Product == "dot") drives.Add(candidate);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (drives.Count > 0)
            {
                if (drives.Count != 1 || drives[0].Version != device.Version) throw new IOException("Cannot uniquely identify the original Dot drive.");
                return drives[0];
            }
            await Task.Delay(250, token);
        } while (watch.Elapsed < TimeSpan.FromSeconds(10));
        throw new IOException("No mounted drive appeared. Check host storage access; reconnect to apply the saved storage preference.");
    }

    internal static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Device paths must not be symbolic links or reparse points.");
    }
}
