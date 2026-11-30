using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SidePulse.Core;

public sealed record InstallationStatus(string State, string Target, string? Backup);
public sealed record HookRepairPreview(AgentProvider Provider, string Target, string State, string? OldExecutable, string NewExecutable, string? Backup, string? Reason = null);
public sealed class HookInstallation(string manifestDirectory)
{
    private static string Hash(byte[]? bytes) => bytes is null ? "absent" : Convert.ToHexString(SHA256.HashData(bytes));
    private string ManifestPath(string target) => Path.Combine(manifestDirectory, Hash(System.Text.Encoding.UTF8.GetBytes(target)) + ".json");
    private static byte[]? Read(string target) => File.Exists(target) ? File.ReadAllBytes(target) : null;
    private static string Target(string path) => Path.GetFullPath(path);
    private HookOwnershipManifest? Load(string target)
    {
        var path = ManifestPath(target);
        if (!File.Exists(path)) return null;
        var record = CoreJson.Read<HookOwnershipManifest>(File.ReadAllBytes(path)) ?? throw new IOException("Installation manifest is unreadable.");
        bool ValidBackup(string? backup, string prefix) => backup is null ||
            Path.IsPathFullyQualified(backup) && Path.GetFullPath(backup) == backup && Path.GetDirectoryName(backup) == Path.GetDirectoryName(target)
            && backup.StartsWith(target + prefix, StringComparison.Ordinal) && backup.EndsWith(".bak", StringComparison.Ordinal);
        if (record.Target != target || !ValidBackup(record.Backup, ".sidepulse-net-") || !ValidBackup(record.RepairBackup, ".sidepulse-net-repair-"))
            throw new IOException("Installation manifest paths do not match this target.");
        return record;
    }
    public InstallationStatus Status(string path)
    {
        var target = Target(path);
        var manifest = Load(target);
        if (manifest is null) return new("not-installed", target, null);
        var hash = Hash(Read(target));
        if (manifest.PreviousInstalledHash is not null)
            return new(hash == manifest.InstalledHash || hash == manifest.PreviousInstalledHash ? "repair-pending" : "modified", target, manifest.RepairBackup);
        return new(hash == manifest.InstalledHash ? "installed" : hash == manifest.BeforeHash ? "pending-or-restored" : "modified", target, manifest.Backup);
    }
    public InstallationStatus Install(string path, AgentProvider provider, JsonObject generated, bool dryRun)
    {
        var target = Target(path);
        var existingManifest = Load(target);
        if (existingManifest is not null)
        {
            var status = Status(target);
            if (status.State == "installed")
            {
                var originalBytes = existingManifest.BeforeHash == "absent" ? null : existingManifest.Backup is { } backupPath ? Read(backupPath) : null;
                if (Hash(originalBytes) != existingManifest.BeforeHash) throw new IOException("The original backup is missing or modified. Review it before reinstalling.");
                var originalSettings = originalBytes is null ? null : provider == AgentProvider.OpenCode ? new JsonObject() : JsonNode.Parse(originalBytes)!.AsObject();
                var requested = HookConfiguration.Merge(provider, originalSettings, generated);
                if (Hash(Serialize(provider, requested)) != existingManifest.InstalledHash)
                    throw new IOException("The requested hooks differ from the installed hooks. Uninstall before reinstalling with a different executable or configuration; no files were changed.");
                return status;
            }
            throw new IOException("An existing installation changed or is pending. Review it and uninstall before reinstalling; no files were overwritten.");
        }
        var before = Read(target);
        JsonObject? original;
        try
        {
            original = before is null ? null : provider == AgentProvider.OpenCode ? new JsonObject() : JsonNode.Parse(before)?.AsObject();
            if (before is not null && original is null) throw new IOException("Existing configuration must be a JSON object.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new IOException("Existing configuration must be valid JSON. No files were changed."); }
        var merged = HookConfiguration.Merge(provider, original, generated);
        var after = Serialize(provider, merged);
        if (dryRun) return new("preview", target, null);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.CreateDirectory(manifestDirectory);
        using var gate = PrivateFile(target + ".sidepulse-net.lock", FileMode.OpenOrCreate);
        if (Hash(Read(target)) != Hash(before) || Load(target) is not null) throw new IOException("Configuration changed while preparing installation. Retry after reviewing it.");
        var backup = before is null ? null : target + ".sidepulse-net-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N") + ".bak";
        if (backup is not null) { using var file = PrivateFile(backup, FileMode.CreateNew); file.Write(before!); file.Flush(true); }
        var record = new HookOwnershipManifest(target, Hash(before), Hash(after), backup);
        // A manifest written before the target makes an interrupted installation detectable and recoverable.
        AtomicWrite(ManifestPath(target), CoreJson.Bytes(record));
        try
        {
            if (Hash(Read(target)) != Hash(before)) throw new IOException("Configuration changed during installation. No provider configuration was replaced.");
            AtomicWrite(target, after);
        }
        catch { File.Delete(ManifestPath(target)); throw; }
        return new("installed", target, backup);
    }
    public InstallationStatus Uninstall(string path, bool dryRun)
    {
        var target = Target(path);
        var manifest = Load(target);
        if (manifest is null) return new("not-installed", target, null);
        if (dryRun)
        {
            var preview = Status(target);
            if (preview.State == "repair-pending") throw new IOException("Recover the interrupted repair before uninstalling.");
            if (preview.State == "modified") throw new IOException("Configuration was edited after installation. Review the backup and merge manually; uninstall will not overwrite those changes.");
            return preview with { State = "preview-remove" };
        }
        using var gate = PrivateFile(target + ".sidepulse-net.lock", FileMode.OpenOrCreate);
        manifest = Load(target);
        if (manifest is null) return new("not-installed", target, null);
        var status = Status(target);
        if (status.State == "repair-pending") throw new IOException("An interrupted repair needs agents repair --recover before uninstalling.");
        if (status.State == "modified") throw new IOException("Configuration was edited after installation. Review the backup and merge manually; uninstall will not overwrite those changes.");
        if (status.State == "installed")
        {
            if (manifest.BeforeHash == "absent") File.Delete(target);
            else
            {
                var original = manifest.Backup is null ? null : Read(manifest.Backup);
                if (Hash(original) != manifest.BeforeHash) throw new IOException("The original backup is missing or modified. No changes were made.");
                AtomicWrite(target, original!);
            }
        }
        File.Delete(ManifestPath(target));
        return status with { State = "removed" };
    }
    public HookRepairPreview PreviewRepair(string path, AgentProvider provider, string executable)
        => PrepareRepair(path, provider, HookConfiguration.Executable(executable)).Preview;

    private (HookRepairPreview Preview, HookOwnershipManifest? Manifest, byte[]? After) PrepareRepair(string path, AgentProvider provider, string executable)
    {
        var target = Target(path);
        void RejectLink(string file)
        {
            if (new FileInfo(file).LinkTarget is not null) throw new IOException("Repair refuses symbolic links and reparse points.");
        }
        RejectLink(target); RejectLink(ManifestPath(target));
        var record = Load(target);
        if (record is null) return (new(provider, target, "not-installed", null, executable, null), null, null);
        if (record.Backup is not null) RejectLink(record.Backup);
        if (record.RepairBackup is not null) RejectLink(record.RepairBackup);
        var state = Status(target).State;
        if (state != "installed") return (new(provider, target, state, null, executable, record.RepairBackup ?? record.Backup,
            state == "repair-pending" ? "Recover the interrupted repair first." : "Manual edits or incomplete ownership prevent automatic repair."), record, null);
        var original = record.BeforeHash == "absent" ? null : record.Backup is null ? null : Read(record.Backup);
        if (Hash(original) != record.BeforeHash) throw new IOException("Original backup is missing or modified; no repair is allowed.");
        JsonObject? baseline = original is null ? null : provider == AgentProvider.OpenCode ? new JsonObject() : JsonNode.Parse(original)!.AsObject();
        var bytes = Read(target)!;
        var matches = new List<(string Executable, bool Windows)>();
        foreach (var candidate in HookExecutableCandidates.Read(provider, bytes))
            foreach (var windows in new[] { false, true })
            {
                var previous = Serialize(provider, HookConfiguration.Merge(provider, baseline, HookConfiguration.Generate(provider, candidate, windows)));
                if (Hash(previous) == record.InstalledHash) matches.Add((candidate, windows));
            }
        if (matches.Select(m => m.Executable).Distinct(StringComparer.Ordinal).Count() != 1)
            return (new(provider, target, "unrecognized", null, executable, record.Backup, "The owned file does not match a supported generated configuration."), record, null);
        var recognized = matches[0];
        var after = Serialize(provider, HookConfiguration.Merge(provider, baseline, HookConfiguration.Generate(provider, executable, recognized.Windows)));
        return (new(provider, target, Hash(after) == record.InstalledHash ? "already-current" : "ready", recognized.Executable, executable, record.Backup), record, after);
    }

    public HookRepairPreview Repair(string path, AgentProvider provider, string executable)
    {
        executable = HookConfiguration.Executable(executable);
        var prepared = PrepareRepair(path, provider, executable);
        if (prepared.Preview.State == "already-current") return prepared.Preview;
        if (prepared.Preview.State != "ready") throw new IOException("Repair refused: " + prepared.Preview.State + ". " + prepared.Preview.Reason);
        var target = prepared.Preview.Target;
        using var gate = PrivateFile(target + ".sidepulse-net.lock", FileMode.OpenOrCreate);
        prepared = PrepareRepair(target, provider, executable);
        if (prepared.Preview.State == "already-current") return prepared.Preview;
        if (prepared.Preview.State != "ready") throw new IOException("Configuration changed while preparing repair; review it again.");
        var record = prepared.Manifest!;
        var before = Read(target)!;
        var backup = target + ".sidepulse-net-repair-" + Guid.NewGuid().ToString("N") + ".bak";
        using (var file = PrivateFile(backup, FileMode.CreateNew)) { file.Write(before); file.Flush(true); }
        var pending = record with { InstalledHash = Hash(prepared.After), PreviousInstalledHash = record.InstalledHash, RepairBackup = backup };
        if (Hash(Read(target)) != record.InstalledHash) throw new IOException("Configuration changed before repair; the exact backup was retained.");
        AtomicWrite(ManifestPath(target), CoreJson.Bytes(pending));
        try
        {
            if (Hash(Read(target)) != record.InstalledHash) throw new IOException("Configuration changed during repair.");
            AtomicWrite(target, prepared.After!, target);
            AtomicWrite(ManifestPath(target), CoreJson.Bytes(pending with { PreviousInstalledHash = null }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException("Repair interrupted. Backups are retained; inspect and use agents repair --recover before retrying.", ex); }
        return prepared.Preview with { State = "repaired", Backup = backup };
    }

    public InstallationStatus RecoverRepair(string path, bool dryRun)
    {
        var target = Target(path);
        InstallationStatus Recover()
        {
            var record = Load(target);
            if (record?.PreviousInstalledHash is null) return Status(target);
            if (record.RepairBackup is null || !File.Exists(record.RepairBackup) || new FileInfo(record.RepairBackup).LinkTarget is not null
                || Hash(Read(record.RepairBackup)) != record.PreviousInstalledHash || new FileInfo(target).LinkTarget is not null)
                throw new IOException("Repair backup is missing or modified. Recovery refused.");
            var hash = Hash(Read(target));
            if (hash != record.InstalledHash && hash != record.PreviousInstalledHash) throw new IOException("Configuration changed during repair. Recovery will not overwrite it.");
            if (!dryRun) AtomicWrite(ManifestPath(target), CoreJson.Bytes(record with { InstalledHash = hash, PreviousInstalledHash = null }));
            return new(dryRun ? "preview-recover" : "recovered", target, record.RepairBackup);
        }
        if (dryRun) return Recover();
        using var gate = PrivateFile(target + ".sidepulse-net.lock", FileMode.OpenOrCreate);
        return Recover();
    }
    private static FileStream PrivateFile(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
    private static byte[] Serialize(AgentProvider provider, JsonObject value) => System.Text.Encoding.UTF8.GetBytes(provider == AgentProvider.OpenCode ? value["plugin"]!.GetValue<string>() : value.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    private static void AtomicWrite(string path, byte[] bytes, string? accessSource = null)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = PrivateFile(temporary, FileMode.CreateNew)) { file.Write(bytes); file.Flush(true); }
            if (accessSource is not null)
            {
                if (OperatingSystem.IsWindows()) FileSystemAclExtensions.SetAccessControl(new FileInfo(temporary), FileSystemAclExtensions.GetAccessControl(new FileInfo(accessSource), System.Security.AccessControl.AccessControlSections.Access));
                else File.SetUnixFileMode(temporary, File.GetUnixFileMode(accessSource));
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
