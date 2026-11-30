using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SidePulse.Core;
using Xunit;

namespace SidePulse.Tests;

public sealed class HookRepairTests
{
    [Theory]
    [InlineData(AgentProvider.Copilot, false)] [InlineData(AgentProvider.Copilot, true)]
    [InlineData(AgentProvider.Codex, false)] [InlineData(AgentProvider.Codex, true)]
    [InlineData(AgentProvider.Claude, false)] [InlineData(AgentProvider.Claude, true)]
    [InlineData(AgentProvider.Kiro, false)] [InlineData(AgentProvider.Kiro, true)]
    [InlineData(AgentProvider.OpenCode, false)] [InlineData(AgentProvider.OpenCode, true)]
    public void RepairRecognizesAllProvidersAndRestoresTheExactOriginalOnUninstall(AgentProvider provider, bool windows)
    {
        using var fixture = new Fixture(provider, windows);
        var before = File.ReadAllBytes(fixture.Target);
        var manifest = Directory.GetFiles(fixture.Manifests, "*.json").Single();
        // Existing beta ownership records have only these four fields.
        var legacy = JsonNode.Parse(File.ReadAllBytes(manifest))!.AsObject();
        legacy.Remove("PreviousInstalledHash"); legacy.Remove("RepairBackup"); File.WriteAllText(manifest, legacy.ToJsonString());
        var filesBefore = Directory.GetFiles(fixture.Root).Order().ToArray();
        File.Delete(fixture.OldExecutable); // Downloads was removed; recognition must not require the old binary.
        var preview = fixture.Installation.PreviewRepair(fixture.Target, provider, fixture.NewExecutable);
        Assert.Equal("ready", preview.State);
        Assert.Equal(fixture.OldExecutable, preview.OldExecutable);
        Assert.Equal(before, File.ReadAllBytes(fixture.Target));
        Assert.Equal(filesBefore.Where(p => p != fixture.OldExecutable), Directory.GetFiles(fixture.Root).Order());
        var repaired = fixture.Installation.Repair(fixture.Target, provider, fixture.NewExecutable);
        Assert.Equal("repaired", repaired.State);
        Assert.Equal(before, File.ReadAllBytes(repaired.Backup!));
        Assert.Equal("installed", fixture.Installation.Status(fixture.Target).State);
        var after = File.ReadAllBytes(fixture.Target);
        if (fixture.Original is not null)
        {
            var configuration = JsonNode.Parse(after)!;
            Assert.Equal("Read", configuration["permissions"]!["allow"]![0]!.GetValue<string>());
            Assert.Equal("keep exactly", configuration["trust"]!.GetValue<string>());
        }
        Assert.Equal("already-current", fixture.Installation.Repair(fixture.Target, provider, fixture.NewExecutable).State);
        Assert.Equal(after, File.ReadAllBytes(fixture.Target));
        fixture.Installation.Uninstall(fixture.Target, false);
        if (fixture.Original is null) Assert.False(File.Exists(fixture.Target));
        else Assert.Equal(fixture.Original, File.ReadAllBytes(fixture.Target));
        Assert.True(File.Exists(repaired.Backup));
    }

    [Fact]
    public void ModifiedProviderFileAndCorruptOriginalBackupAreNeverOverwritten()
    {
        using var fixture = new Fixture(AgentProvider.Claude, false);
        var installed = File.ReadAllBytes(fixture.Target);
        File.AppendAllText(fixture.Target, " ");
        var changed = File.ReadAllBytes(fixture.Target);
        Assert.Equal("modified", fixture.Installation.PreviewRepair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable).State);
        Assert.Throws<IOException>(() => fixture.Installation.Repair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable));
        Assert.Equal(changed, File.ReadAllBytes(fixture.Target));
        File.WriteAllBytes(fixture.Target, installed);
        File.WriteAllText(fixture.Installation.Status(fixture.Target).Backup!, "corrupted backup");
        Assert.Throws<IOException>(() => fixture.Installation.PreviewRepair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable));
        Assert.Equal(installed, File.ReadAllBytes(fixture.Target));
    }

    [Fact]
    public void AnExistingProviderFileWithoutOwnershipIsOnlyReported()
    {
        using var fixture = new Fixture(AgentProvider.Claude, false);
        Directory.Delete(fixture.Manifests, true);
        var before = File.ReadAllBytes(fixture.Target);
        Assert.Equal("not-installed", fixture.Installation.PreviewRepair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable).State);
        Assert.False(Directory.Exists(fixture.Manifests));
        Assert.Equal(before, File.ReadAllBytes(fixture.Target));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void InterruptedRepairCanReconcileEitherAtomicWriteBoundary(bool targetWasReplaced)
    {
        using var fixture = new Fixture(AgentProvider.Claude, false);
        var before = File.ReadAllBytes(fixture.Target);
        var completed = fixture.Installation.Repair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable);
        var manifest = Directory.GetFiles(fixture.Manifests, "*.json").Single();
        var journal = JsonNode.Parse(File.ReadAllBytes(manifest))!.AsObject();
        journal["PreviousInstalledHash"] = Convert.ToHexString(SHA256.HashData(before));
        File.WriteAllText(manifest, journal.ToJsonString());
        if (!targetWasReplaced) File.WriteAllBytes(fixture.Target, before);
        var providerBytes = File.ReadAllBytes(fixture.Target);
        Assert.Equal("repair-pending", fixture.Installation.Status(fixture.Target).State);
        Assert.Throws<IOException>(() => fixture.Installation.Uninstall(fixture.Target, true));
        Assert.Throws<IOException>(() => fixture.Installation.Uninstall(fixture.Target, false));
        Assert.Equal("preview-recover", fixture.Installation.RecoverRepair(fixture.Target, true).State);
        Assert.Equal("repair-pending", fixture.Installation.Status(fixture.Target).State);
        Assert.Equal("recovered", fixture.Installation.RecoverRepair(fixture.Target, false).State);
        Assert.Equal("installed", fixture.Installation.Status(fixture.Target).State);
        Assert.Equal(providerBytes, File.ReadAllBytes(fixture.Target));
        Assert.True(File.Exists(completed.Backup));
        fixture.Installation.Uninstall(fixture.Target, false);
        Assert.Equal(fixture.Original, File.ReadAllBytes(fixture.Target));
    }

    [Theory]
    [InlineData("provider")] [InlineData("backup")] [InlineData("missing-backup")]
    public void RecoveryNeverOverwritesManualEditsOrTrustsAModifiedRepairBackup(string changed)
    {
        using var fixture = new Fixture(AgentProvider.Claude, false);
        var before = File.ReadAllBytes(fixture.Target);
        var repair = fixture.Installation.Repair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable);
        var manifest = Directory.GetFiles(fixture.Manifests, "*.json").Single();
        var journal = JsonNode.Parse(File.ReadAllBytes(manifest))!.AsObject();
        journal["PreviousInstalledHash"] = Convert.ToHexString(SHA256.HashData(before));
        if (changed == "missing-backup")
        {
            journal["PreviousInstalledHash"] = "absent"; // Corrupt metadata must not make a missing backup look valid.
            File.Delete(repair.Backup!);
        }
        else File.AppendAllText(changed == "backup" ? repair.Backup! : fixture.Target, " manual change");
        File.WriteAllText(manifest, journal.ToJsonString());
        var current = File.ReadAllBytes(fixture.Target);
        Assert.Throws<IOException>(() => fixture.Installation.RecoverRepair(fixture.Target, false));
        Assert.Equal(current, File.ReadAllBytes(fixture.Target));
    }

    [Fact]
    public void RepairPreservesUnixAccessMode()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture(AgentProvider.Claude, false);
        File.SetUnixFileMode(fixture.Target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        fixture.Installation.Repair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(fixture.Target));
    }

    [Fact]
    public void RefusesAProviderSymlink()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture(AgentProvider.Claude, false);
        var real = fixture.Target + ".real"; File.Move(fixture.Target, real); File.CreateSymbolicLink(fixture.Target, real);
        Assert.Throws<IOException>(() => fixture.Installation.PreviewRepair(fixture.Target, AgentProvider.Claude, fixture.NewExecutable));
    }

    [Fact]
    public void RepairOptionsFailClosedOnMisspellings()
    {
        Assert.Throws<ArgumentException>(() => SidePulse.Cli.MaintenanceArguments.Validate(["agents", "repair", "--apply", "--dryrun"]));
        Assert.Throws<ArgumentException>(() => SidePulse.Cli.MaintenanceArguments.Validate(["agents", "repair", "--exe="]));
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "SidePulse repair ' ü " + Guid.NewGuid());
        public string Target { get; }
        public string Manifests { get; }
        public string OldExecutable { get; }
        public string NewExecutable { get; }
        public HookInstallation Installation { get; }
        public byte[]? Original { get; }
        public Fixture(AgentProvider provider, bool windows)
        {
            Directory.CreateDirectory(Root);
            Target = Path.Combine(Root, provider == AgentProvider.OpenCode ? "plugin.js" : "settings.json");
            Manifests = Path.Combine(Root, "manifests");
            OldExecutable = Path.Combine(Root, "old ' ü", OperatingSystem.IsWindows() ? "spn.exe" : "spn");
            NewExecutable = Path.Combine(Root, "new ' ü", OperatingSystem.IsWindows() ? "spn.exe" : "spn");
            foreach (var path in new[] { OldExecutable, NewExecutable }) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "fixture"); }
            if (provider is AgentProvider.Claude or AgentProvider.Codex)
            {
                Original = System.Text.Encoding.UTF8.GetBytes("{\n \"permissions\":{\"allow\":[\"Read\"]},\"trust\":\"keep exactly\",\"hooks\":{\"Stop\":[{\"hooks\":[{\"command\":\"unrelated\"}]}]}\n}");
                File.WriteAllBytes(Target, Original);
            }
            Installation = new HookInstallation(Manifests);
            Installation.Install(Target, provider, HookConfiguration.Generate(provider, OldExecutable, windows), false);
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
}
