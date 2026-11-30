using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SidePulse.Core;

// Candidate extraction is not ownership proof: callers must regenerate the entire
// configuration from the exact original backup and compare the recorded hash.
internal static class HookExecutableCandidates
{
    public static IEnumerable<string> Read(AgentProvider provider, byte[] bytes)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        void Command(string text)
        {
            var end = text.LastIndexOf("' hook ", StringComparison.Ordinal);
            if (end > 0)
            {
                if (text.StartsWith('\'')) candidates.Add(text[1..end].Replace("'\"'\"'", "'"));
                const string prefix = "$ErrorActionPreference = 'SilentlyContinue'; try { $input | & '";
                if (text.StartsWith(prefix, StringComparison.Ordinal)) candidates.Add(text[prefix.Length..end].Replace("''", "'"));
            }
            const string encoded = "pwsh -NoLogo -NoProfile -NonInteractive -EncodedCommand ";
            if (text.StartsWith(encoded, StringComparison.Ordinal))
            {
                try { Command(Encoding.Unicode.GetString(Convert.FromBase64String(text[encoded.Length..]))); }
                catch (FormatException) { }
            }
        }
        void Visit(JsonNode? node)
        {
            if (node is JsonObject obj) foreach (var value in obj.Select(p => p.Value)) Visit(value);
            else if (node is JsonArray array) foreach (var value in array) Visit(value);
            else if (node is JsonValue value && value.TryGetValue<string>(out var text)) Command(text);
        }
        if (provider == AgentProvider.OpenCode)
        {
            var match = Regex.Match(Encoding.UTF8.GetString(bytes), "(?m)^const executable =\\s*(\"(?:[^\"\\\\]|\\\\.)*\");", RegexOptions.CultureInvariant);
            if (match.Success) candidates.Add(JsonNode.Parse(match.Groups[1].Value)!.GetValue<string>());
        }
        else Visit(JsonNode.Parse(bytes));
        return candidates;
    }
}
