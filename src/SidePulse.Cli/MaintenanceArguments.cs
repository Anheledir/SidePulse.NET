namespace SidePulse.Cli;

/// <summary>Fail closed on misspelled maintenance options before any hardware access.</summary>
public static class MaintenanceArguments
{
    public static void Validate(string[] args)
    {
        if (args.Length >= 2 && args[0] == "agents" && args[1] == "repair")
        {
            ValidateRepair(args);
            return;
        }
        if (args.Length == 0 || args[0] is not "firmware" and not "storage") return;
        if (args.Skip(1).Any(a => a is "--help" or "-h" or "-?")) return;
        if (args.Length < 2 || (args[0] == "firmware" ? args[1] is not "version" and not "upgrade" : args[1] is not "status" and not "on" and not "off"))
            throw new ArgumentException("Use firmware version/upgrade or storage status/on/off.");
        var values = args[0] == "firmware" && args[1] == "upgrade" ? new[] { "--device", "--file", "--release-version" } : new[] { "--device" };
        var flags = args[0] == "storage" ? new[] { "--json", "--reconnect" } : args[1] == "upgrade" ? new[] { "--json", "--all", "--dry-run", "--read-only" } : new[] { "--json" };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 2; i < args.Length; i++)
        {
            var option = args[i].Split('=', 2);
            if (!seen.Add(option[0])) throw new ArgumentException("Repeated maintenance option: " + option[0]);
            if (values.Contains(option[0]))
            {
                if (option.Length == 2 && option[1].Length > 0) continue;
                if (option.Length == 2 || ++i >= args.Length || args[i].StartsWith('-')) throw new ArgumentException("Missing value for " + option[0]);
            }
            else if (!flags.Contains(option[0]) || option.Length != 1) throw new ArgumentException("Unknown maintenance option: " + args[i]);
        }
    }
    private static void ValidateRepair(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var provider = false;
        for (var i = 2; i < args.Length; i++)
        {
            var option = args[i].Split('=', 2);
            if (option[0] is "--help" or "-h" or "-?") return;
            if (!args[i].StartsWith('-'))
            {
                if (provider) throw new ArgumentException("Select only one provider.");
                provider = true; continue;
            }
            if (!seen.Add(option[0])) throw new ArgumentException("Repeated repair option: " + option[0]);
            if (option[0] is "--exe" or "--config")
            {
                if (option.Length == 2 && option[1].Length > 0) continue;
                if (option.Length == 2 || ++i >= args.Length || args[i].StartsWith('-')) throw new ArgumentException("Missing value for " + option[0]);
            }
            else if (option.Length != 1 || option[0] is not "--apply" and not "--dry-run" and not "--recover" and not "--json")
                throw new ArgumentException("Unknown repair option: " + args[i]);
        }
    }
}
