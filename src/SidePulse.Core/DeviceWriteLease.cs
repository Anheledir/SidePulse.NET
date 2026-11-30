using System.Security.Cryptography;
using System.Text;

namespace SidePulse.Core;

internal static class DeviceWriteLease
{
    public static FileStream Acquire(string root, string? directory = null)
    {
        var key = root.StartsWith("usb:", StringComparison.Ordinal) ? root : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        directory ??= Path.Combine(Path.GetDirectoryName(LinkStore.DefaultPath)!, "device-locks");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".lock");
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException("The device is busy with another SPN write or firmware update."); }
    }
}
