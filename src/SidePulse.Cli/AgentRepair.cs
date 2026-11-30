using System.ComponentModel;
using SidePulse.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace SidePulse.Cli;

public sealed class AgentRepairSettings : CommandSettings
{
    [CommandArgument(0, "[AGENT]")] public AgentProvider? Agent { get; init; }
    [CommandOption("--exe <PATH>")] public string Executable { get; init; } = Installation.PreferredExecutable;
    [CommandOption("--config <PATH>")] public string? Config { get; init; }
    [CommandOption("--apply")] [Description("Apply only after reviewing the default preview; stop the host first.")]
    public bool Apply { get; init; }
    [CommandOption("--dry-run")] public bool DryRun { get; init; }
    [CommandOption("--recover")] [Description("Reconcile an interrupted repair journal without rewriting provider settings.")]
    public bool Recover { get; init; }
    [CommandOption("--json")] public bool Json { get; init; }
    public override ValidationResult Validate() => Agent is { } provider && !Enum.IsDefined(provider) ? ValidationResult.Error("Unknown provider.")
        : Config is not null && Agent is null ? ValidationResult.Error("--config requires a selected provider.")
        : Apply && (DryRun || Recover) ? ValidationResult.Error("Choose --apply, --dry-run or --recover.") : ValidationResult.Success();
}
public sealed record AgentRepairReply(bool dryRun, bool hostRunning, IReadOnlyList<HookRepairPreview> providers);
public sealed class AgentRepairCommand : AsyncCommand<AgentRepairSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, AgentRepairSettings settings, CancellationToken token)
    {
        var executable = HookConfiguration.Executable(settings.Executable);
        var host = await HostControl.Request("status", token, waitForConnection: false);
        if ((settings.Apply || settings.Recover && !settings.DryRun) && host.Running)
            throw new IOException("Stop the host before repairing paths: spn host stop. Restart it afterwards with its previous target/profile options.");
        var providers = settings.Agent is { } selected ? new[] { selected } : Enum.GetValues<AgentProvider>();
        var plans = new List<(AgentSettings Settings, HookRepairPreview Preview)>();
        foreach (var provider in providers)
        {
            var agent = new AgentSettings { Agent = provider, Config = settings.Config };
            HookRepairPreview preview;
            try { preview = agent.Installation.PreviewRepair(agent.Target, provider, executable); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { preview = new(provider, agent.Target, "unavailable", null, executable, null, ex.Message); }
            plans.Add((agent, preview));
        }
        // Refuse a batch with an edited, unavailable or interrupted provider before repairing any.
        if (settings.Apply && plans.Any(p => p.Preview.State is not "ready" and not "already-current" and not "not-installed"))
            throw new IOException("Repair batch contains conflicts. Preview and resolve them, or select one provider; no provider was changed.");
        var results = new List<HookRepairPreview>();
        foreach (var (agent, preview) in plans)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (settings.Recover && preview.State == "repair-pending")
                {
                    var status = agent.Installation.RecoverRepair(agent.Target, settings.DryRun);
                    results.Add(preview with { State = status.State, Backup = status.Backup, Reason = null });
                }
                else results.Add(settings.Apply && preview.State == "ready" ? agent.Installation.Repair(agent.Target, agent.Agent, executable) : preview);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (results.Count > 0) throw new IOException($"Repair stopped at {agent.Agent}. Earlier completed providers remain repaired; their backups are retained. Preview again before retrying. {ex.Message}", ex);
                throw;
            }
        }
        if (settings.Json) Output.Print(new AgentRepairReply(!settings.Apply && (!settings.Recover || settings.DryRun), host.Running, results));
        else
        {
            foreach (var result in results)
                Console.WriteLine($"{result.Provider}: {result.State}\n  {result.Target}\n  {result.OldExecutable ?? "unknown"} -> {result.NewExecutable}"
                    + (result.Backup is null ? "" : $"\n  Backup: {result.Backup}") + (result.Reason is null ? "" : $"\n  {result.Reason}"));
            Console.WriteLine(settings.Apply ? "Restart the host with its previous options, then review provider hook trust prompts. No trust or permission settings were changed."
                : settings.Recover && !settings.DryRun ? "Recovery inspection complete. Review per-provider states; provider configuration bytes were preserved."
                : "Preview only. Stop the host and use --apply to change managed executable paths.");
        }
        return settings.Recover && results.Any(r => r.State is "modified" or "unavailable" or "unrecognized" or "repair-pending") ? 1 : 0;
    }
}
