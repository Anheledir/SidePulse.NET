using System.ComponentModel;
using SidePulse.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace SidePulse.Cli;

public class FirmwareVersionSettings : CommandSettings
{
    [CommandOption("--device <PATH>")] [Description("Mounted SidePulse drive or LEDS.LED path.")]
    public string? Device { get; init; }
    [CommandOption("--json")] public bool Json { get; init; }
}
public sealed class FirmwareVersionCommand : Command<FirmwareVersionSettings>
{
    public override int Execute(CommandContext context, FirmwareVersionSettings settings, CancellationToken cancellationToken)
    {
        var devices = Firmware.Discover(settings.Device);
        if (settings.Json) Output.Print(devices);
        else foreach (var device in devices) Console.WriteLine($"SidePulse {device.Product}: {device.Version} ({device.Serial}, {device.Root})");
        return 0;
    }
}
public sealed class FirmwareUpgradeSettings : FirmwareVersionSettings
{
    [CommandOption("--all")] public bool All { get; init; }
    [CommandOption("--file <ZIP>")] public string? File { get; init; }
    [CommandOption("--release-version <VERSION>")] [Description("Firmware release; distinct from the SPN --version option.")]
    public string? ReleaseVersion { get; init; }
    [CommandOption("--dry-run")] public bool DryRun { get; init; }
    [CommandOption("--read-only")] [Description("Use the uncached Windows READ2ME channel for Pro.")]
    public bool ReadOnly { get; init; }
    public override ValidationResult Validate() => Device is not null && All ? ValidationResult.Error("Choose --device or --all.")
        : File is not null && ReleaseVersion is not null ? ValidationResult.Error("Choose --file or --release-version.") : ValidationResult.Success();
}
public sealed class FirmwareUpgradeCommand : AsyncCommand<FirmwareUpgradeSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, FirmwareUpgradeSettings settings, CancellationToken cancellationToken)
    {
        var devices = Firmware.Discover(settings.Device);
        if (devices.Count > 1 && !settings.All) throw new ArgumentException("Multiple devices found. Select --device or explicitly use --all.");
        if (!settings.DryRun && (await HostControl.Request("status", cancellationToken, waitForConnection: false)).Running)
            throw new IOException("Stop the SPN host before updating firmware: spn host stop.");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // Verify every selected package/model before starting the first transfer.
        var plans = new List<(FirmwareDevice Device, FirmwarePackage Package)>();
        var packages = new Dictionary<string, FirmwarePackage>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            if (!packages.TryGetValue(device.Product, out var package))
            {
                package = await Firmware.LoadPackage(client, device.Product, settings.ReleaseVersion, settings.File, cancellationToken);
                packages.Add(device.Product, package);
            }
            await Firmware.Upgrade(device, package, true, settings.ReadOnly, cancellationToken);
            plans.Add((device, package));
        }
        var results = new List<FirmwareTransfer>();
        foreach (var (device, package) in plans) results.Add(await Firmware.Upgrade(device, package, settings.DryRun, settings.ReadOnly, cancellationToken));
        if (settings.Json) Output.Print(results);
        else foreach (var result in results) Console.WriteLine(result.DryRun ? $"Verified firmware {result.Version} for {result.Serial}; no device writes."
            : result.State == "already-installed" ? $"{result.Serial} is already on {result.Version}."
            : $"Firmware {result.Version} transferred to {result.Serial}. Keep connected for at least 10 seconds, then reconnect and run spn firmware version to confirm installation.");
        return 0;
    }
}
public sealed class StorageSettings : CommandSettings
{
    [CommandArgument(0, "<ACTION>")] public string Action { get; init; } = "status";
    [CommandOption("--device <SELECTOR>")] [Description("SPD serial or usb:BUS:ADDRESS. Required when changing one of multiple Dots.")]
    public string? Device { get; init; }
    [CommandOption("--reconnect")] [Description("Apply immediately only when storage is currently off. Active storage must be safely ejected manually.")]
    public bool Reconnect { get; init; }
    [CommandOption("--json")] public bool Json { get; init; }
    public override ValidationResult Validate() => Action is not "status" and not "on" and not "off" ? ValidationResult.Error("Use storage status, on or off.")
        : Reconnect && Action == "status" ? ValidationResult.Error("--reconnect requires on or off.") : ValidationResult.Success();
}
public sealed class StorageCommand : AsyncCommand<StorageSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, StorageSettings settings, CancellationToken cancellationToken)
    {
        var results = await UsbStorage.Execute(settings.Action, settings.Device, settings.Reconnect, cancellationToken);
        if (settings.Json) Output.Print(results);
        else foreach (var result in results) Console.WriteLine($"{result.Serial}: storage {(result.Active ? "on" : "off")} (saved: {(result.Saved ? "on" : "off")}, {result.State})."
            + (result.Active != result.Saved ? " Safely eject any mounted Dot drive, then unplug and reconnect to apply." : ""));
        return 0;
    }
}
