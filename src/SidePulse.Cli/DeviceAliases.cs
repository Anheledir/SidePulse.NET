using SidePulse.Core;

namespace SidePulse.Cli;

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
        if (!File.Exists(file) || new FileInfo(file).Length > 512)
            throw new IOException("Device alias not found. Register it with spn target bind.");
        return Match(File.ReadAllText(file), DeviceTransport.Discover());
    }

    public static string Match(string identity, IReadOnlyList<Device> devices)
    {
        var matches = new List<string>();
        foreach (var device in devices)
        {
            try { if (Identity(device.Path) == identity) matches.Add(device.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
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
