using SidePulse.Core;

namespace SidePulse.Cli;

public sealed record DeviceAliasStatus(string Alias, string Status, string? Path);

public static class DeviceAliases
{
    private static string DirectoryPath => Path.Combine(Path.GetDirectoryName(LinkStore.DefaultPath)!, "device-aliases");
    private static string AliasFile(string alias) => Path.Combine(DirectoryPath, "alias-" + PhoneTokens.Alias(alias));

    public static bool IsAlias(string? value) => value?.StartsWith('@') == true;

    public static void Set(string alias, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (IsAlias(path)) throw new ArgumentException("Bind an alias to a mounted device path.");
        var file = AliasFile(alias);
        var identity = Identity(DeviceTransport.Resolve(path));
        Directory.CreateDirectory(DirectoryPath);
        UserInstallation.AtomicWrite(file, System.Text.Encoding.UTF8.GetBytes(identity));
    }

    public static void Remove(string alias) => File.Delete(AliasFile(alias));

    public static string? Expand(string? value)
    {
        if (!IsAlias(value)) return value;
        var file = AliasFile(value![1..]);
        if (!File.Exists(file))
            throw new IOException("Device alias not found. Register it with spn target bind.");
        return Match(ReadBinding(file), DeviceTransport.Discover());
    }

    public static IReadOnlyList<DeviceAliasStatus> List()
    {
        var path = DirectoryPath;
        return Directory.Exists(path) ? List(path, DeviceTransport.Discover()) : [];
    }

    public static IReadOnlyList<DeviceAliasStatus> List(string directory, IReadOnlyList<Device> devices)
    {
        if (!Directory.Exists(directory)) return [];
        var mounted = ReadMountedIdentities(devices).ToLookup(device => device.Identity, device => device.Path);
        var result = new List<DeviceAliasStatus>();
        foreach (var file in Directory.EnumerateFiles(directory, "alias-*").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file)[6..];
            try
            {
                if (PhoneTokens.Alias(name) != name) continue;
            }
            catch (ArgumentException) { continue; } // Includes temporary files from concurrent binds.

            string identity;
            try { identity = ReadBinding(file); }
            catch (FileNotFoundException) { continue; } // Alias was removed after enumeration.
            var matches = mounted[identity].Take(2).ToArray();
            result.Add(new(name, matches.Length switch
            {
                0 => "disconnected",
                1 => "connected",
                _ => "ambiguous"
            }, matches.Length == 1 ? matches[0] : null));
        }
        return result;
    }

    private static string ReadBinding(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var bytes = new byte[513];
        var length = stream.ReadAtLeast(bytes, bytes.Length, false);
        if (length == bytes.Length) throw new IOException("Device alias exceeds the size limit.");
        return System.Text.Encoding.UTF8.GetString(bytes, 0, length);
    }

    private static IEnumerable<(string Identity, string Path)> ReadMountedIdentities(IReadOnlyList<Device> devices)
    {
        foreach (var device in devices)
        {
            string identity;
            try { identity = Identity(device.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            yield return (identity, device.Path);
        }
    }

    public static string Match(string identity, IReadOnlyList<Device> devices)
    {
        var matches = ReadMountedIdentities(devices).Where(device => device.Identity == identity)
            .Select(device => device.Path).Take(2).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new IOException("The device registered under this alias is not mounted."),
            _ => throw new IOException("Multiple mounted devices report the alias serial. Select an explicit path.")
        };
    }

    public static string Identity(string path)
    {
        var device = Firmware.ReadDevice(path);
        if (string.IsNullOrWhiteSpace(device.Serial) || device.Serial.Equals("unassigned", StringComparison.OrdinalIgnoreCase)
            || device.Serial.Length > 200 || device.Serial.Any(char.IsControl))
            throw new IOException("The device must report an assigned serial in STATUS.TXT.");
        return device.Product + ":" + device.Serial;
    }
}
