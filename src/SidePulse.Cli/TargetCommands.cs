using SidePulse.Core;
using Spectre.Console.Cli;

namespace SidePulse.Cli;

public sealed record TargetInspection(string Transport, string Target, string Source);

public sealed class TargetInspectCommand : Command<TargetSettings>
{
    public override int Execute(CommandContext context, TargetSettings settings, CancellationToken token)
    {
        var preferences = PreferenceStore.Default.Read();
        var target = Delivery.Resolve(settings, preferences, inspect: true);
        var source = settings.Device is not null || settings.Phone is not null || settings.TokenEnvironment is not null
            ? "explicit" : preferences.Device is not null || preferences.Phone is not null ? "preferred" : "automatic";
        var value = target.Value;
        if (target.Transport == OutputTransport.Device) value = DeviceTransport.Resolve(value);
        else if (target.Transport == OutputTransport.Phone)
        {
            var links = File.Exists(LinkStore.DefaultPath) ? PhoneStores.Open().Inspect() : [];
            var selected = value.Equals("default", StringComparison.OrdinalIgnoreCase)
                ? links.SingleOrDefault(phone => phone.IsDefault)
                : links.SingleOrDefault(phone => phone.Alias.Equals(value, StringComparison.OrdinalIgnoreCase));
            value = selected?.Alias ?? throw new IOException("The selected phone link was not found.");
        }
        else
        {
            var candidate = Environment.GetEnvironmentVariable(value);
            if (string.IsNullOrWhiteSpace(candidate)) throw new ArgumentException("The selected token environment variable is empty.");
            _ = PhoneTokens.Normalize(candidate);
        }
        var result = new TargetInspection(target.Transport.ToString(), value, source);
        if (settings.Json) Output.Print(result);
        else Console.WriteLine($"{result.Transport}: {result.Target} ({result.Source})");
        return 0;
    }
}

public sealed class BindDeviceSettings : AliasSettings
{
    [CommandArgument(1, "<PATH>")]
    public string Path { get; init; } = "";
}

public sealed class BindDeviceCommand : Command<BindDeviceSettings>
{
    public override int Execute(CommandContext context, BindDeviceSettings settings, CancellationToken token)
    {
        DeviceAliases.Set(settings.Alias, settings.Path);
        Console.WriteLine($"Saved device alias @{PhoneTokens.Alias(settings.Alias)}.");
        return 0;
    }
}

public sealed class RemoveDeviceAliasCommand : Command<AliasSettings>
{
    public override int Execute(CommandContext context, AliasSettings settings, CancellationToken token)
    {
        DeviceAliases.Remove(settings.Alias);
        Console.WriteLine($"Removed device alias @{PhoneTokens.Alias(settings.Alias)}.");
        return 0;
    }
}


public sealed class ListDeviceAliasesCommand : Command<DevicesSettings>
{
    public override int Execute(CommandContext context, DevicesSettings settings, CancellationToken token)
    {
        var aliases = DeviceAliases.List();
        if (settings.Json) Output.Print(aliases);
        else if (aliases.Count == 0) Console.WriteLine("No device aliases. Use spn target bind <alias> <path>.");
        else foreach (var alias in aliases)
            Console.WriteLine($"@{alias.Alias}: {alias.Status}" + (alias.Path is null ? "" : $" · {alias.Path}"));
        return 0;
    }
}
