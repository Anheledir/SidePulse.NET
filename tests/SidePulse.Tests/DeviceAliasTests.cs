using SidePulse.Cli;
using SidePulse.Core;
using Xunit;

namespace SidePulse.Tests;

public sealed class DeviceAliasTests
{
    [Fact]
    public void IdentityFollowsMountChangesAndRefusesDuplicateOrMissingDevices()
    {
        var root = Directory.CreateTempSubdirectory("alias-test-").FullName;
        try
        {
            Device Create(string mount, string serial)
            {
                var directory = Directory.CreateDirectory(Path.Combine(root, mount)).FullName;
                File.WriteAllText(Path.Combine(directory, "STATUS.TXT"), $"app_version 1.1.17\nserial {serial}\n");
                var file = Path.Combine(directory, "LEDS.LED");
                File.WriteAllText(file, "off");
                return new Device(file, mount);
            }
            var original = Create("original", "SPD-000123");
            var moved = Create("moved", "SPD-000123");
            var different = Create("different", "SPD-000456");
            var identity = DeviceAliases.Identity(original.Path);
            Assert.Equal(moved.Path, DeviceAliases.Match(identity, [moved, different]));
            Assert.Throws<IOException>(() => DeviceAliases.Match(identity, [original, moved]));
            Assert.Throws<IOException>(() => DeviceAliases.Match(identity, [different]));
            Assert.Throws<IOException>(() => DeviceAliases.Identity(Create("missing", "unassigned").Path));

            var bindings = Directory.CreateDirectory(Path.Combine(root, "bindings")).FullName;
            File.WriteAllText(Path.Combine(bindings, "alias-desk"), identity);
            File.WriteAllText(Path.Combine(bindings, "alias-away"), "dot:SPD-999999");
            File.WriteAllText(Path.Combine(bindings, "alias-duplicate"), DeviceAliases.Identity(different.Path));
            File.WriteAllText(Path.Combine(bindings, "alias-temp.tmp"), identity);
            var duplicate = Create("duplicate", "SPD-000456");
            Assert.Equal(new[]
            {
                new DeviceAliasStatus("away", "disconnected", null),
                new DeviceAliasStatus("desk", "connected", moved.Path),
                new DeviceAliasStatus("duplicate", "ambiguous", null)
            }, DeviceAliases.List(bindings, [moved, different, duplicate]));
        }
        finally { Directory.Delete(root, true); }
    }
}
