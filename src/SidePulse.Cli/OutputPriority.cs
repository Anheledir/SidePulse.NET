using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SidePulse.Core;

namespace SidePulse.Cli;

internal static class OutputPriority
{
    internal static readonly TimeSpan ManualHold = TimeSpan.FromSeconds(5);

    internal static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    internal static async Task<bool> Send(string key, bool host, Func<CancellationToken, Task> send, CancellationToken token)
    {
        var directory = Path.Combine(Path.GetDirectoryName(LinkStore.DefaultPath)!, "output-priority");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(directory, key + ".lock");
        var wait = Stopwatch.StartNew();
        FileStream gate;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                gate = new FileStream(path, options);
                break;
            }
            catch (IOException)
            {
                if (host) return false;
                if (wait.Elapsed >= TimeSpan.FromSeconds(11)) throw new IOException("The output is busy. Retry the manual send.");
                await Task.Delay(50, token);
            }
        }

        using (gate)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var bytes = new byte[sizeof(long)];
            if (host && gate.Length == bytes.Length)
            {
                gate.ReadExactly(bytes);
                var until = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes);
                if (until > now && until <= now + ManualHold.TotalMilliseconds) return false;
            }
            await send(token);
            if (!host)
            {
                var until = DateTimeOffset.UtcNow.Add(ManualHold).ToUnixTimeMilliseconds();
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes, until);
                gate.Position = 0;
                gate.Write(bytes);
                gate.SetLength(bytes.Length);
                gate.Flush();
            }
            return true;
        }
    }
}
