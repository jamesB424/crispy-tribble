using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EventTriage.Core.Models;

namespace EventTriage.Core.Rules;

/// <summary>
/// Adds an ignore entry or a rule to rules.json from the app, by inserting text at the top of the right array so
/// the file's comments and layout survive. The result is parsed before it is returned, so a bad edit never lands.
/// </summary>
public static class RuleFileEditor
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>An ignore entry for exactly this source and event ID (and log).</summary>
    public static IgnoreRule IgnoreFor(TriageEvent e, string reason) => new()
    {
        Source = e.ProviderName,
        EventIds = [e.EventId],
        Log = e.LogName,
        Reason = string.IsNullOrWhiteSpace(reason) ? "Marked harmless in EventTriage." : reason.Trim(),
    };

    /// <summary>A known-culprit rule for this source and event ID, limited to warnings and worse.</summary>
    public static TriageRule RuleFor(TriageEvent e, string category, RuleSeverity severity, string? title, string? explanation, string? fix) => new()
    {
        Source = e.ProviderName,
        EventIds = [e.EventId],
        Log = e.LogName,
        Category = string.IsNullOrWhiteSpace(category) ? "Other" : category.Trim(),
        Severity = severity,
        Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
        Explanation = string.IsNullOrWhiteSpace(explanation) ? "Flagged in EventTriage." : explanation.Trim(),
        Fix = string.IsNullOrWhiteSpace(fix) ? null : fix.Trim(),
    };

    public static string AddIgnore(string json, IgnoreRule entry) => Insert(json, "ignore", Serialize(entry));

    public static string AddRule(string json, TriageRule rule) => Insert(json, "rules", Serialize(rule));

    /// <summary>Reads the file, adds the entry, validates and writes it back (keeping a .bak of the old file).</summary>
    public static void AddToFile(string path, Func<string, string> edit)
    {
        var before = File.Exists(path) ? File.ReadAllText(path) : RuleSetLoader.LoadDefaultJson();
        var after = edit(before);
        if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        else Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, after);
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    private static string Insert(string json, string arrayName, string entry)
    {
        var match = Regex.Match(json, "\"" + arrayName + "\"\\s*:\\s*\\[");
        string result;
        if (match.Success)
        {
            var at = match.Index + match.Length;
            var rest = json[at..];
            var empty = Regex.IsMatch(rest, @"^\s*\]");
            // Indent to the array's own indent plus two.
            var lineStart = json.LastIndexOf('\n', match.Index) + 1;
            var indent = new string(' ', match.Index - lineStart) + "  ";
            var body = Indent(entry, indent);
            result = json[..at] + "\n" + body + (empty ? "\n" + indent[..^2] + rest.TrimStart() : "," + rest);
        }
        else
        {
            var close = json.LastIndexOf('}');
            if (close < 0) throw new RuleSetException("rules.json has no closing brace.");
            var before = json[..close].TrimEnd();
            var comma = before.EndsWith('{') ? "" : ",";
            result = before + comma + "\n  \"" + arrayName + "\": [\n" + Indent(entry, "    ") + "\n  ]\n" + json[close..];
        }

        RuleSetLoader.Parse(result); // throws RuleSetException if the edit broke anything
        return result;
    }

    private static string Indent(string text, string indent) =>
        string.Join("\n", text.Replace("\r\n", "\n").Split('\n').Select(l => indent + l));
}
