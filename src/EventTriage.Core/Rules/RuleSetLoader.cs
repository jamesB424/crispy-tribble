using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using EventTriage.Core.Models;

namespace EventTriage.Core.Rules;

/// <summary>Thrown when rules.json can't be parsed or fails validation.</summary>
public sealed class RuleSetException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Loads and validates rules.json.</summary>
public static class RuleSetLoader
{
    public const string DefaultFileName = "rules.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static RuleSet Parse(string json)
    {
        RuleSet? set;
        try
        {
            set = JsonSerializer.Deserialize<RuleSet>(json, Options);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is long line ? $" (line {line + 1}, position {ex.BytePositionInLine + 1})" : "";
            throw new RuleSetException($"rules.json is not valid JSON{where}: {ex.Message}", ex);
        }

        if (set is null)
            throw new RuleSetException("rules.json is empty.");

        Validate(set);
        return set;
    }

    /// <summary>
    /// A new rules.json: empty lists on top of the built-in rules. The app writes it the first time you hide or
    /// flag an event or open Edit rules, so the exe runs on its own without any file next to it.
    /// </summary>
    public const string StarterJson = """
        // Your own EventTriage rules, on top of the ones built into EventTriage.exe.
        // Entries here come first, so they win over the built-in ones. Hide as harmless and Flag this add to it.
        // rules: source or sources, eventIds, optional log / levels / messageContains / data / notData, category,
        //        severity (Low/Medium/High/Critical), title, explanation, optional details template, fix, escalateAtCount.
        // ignore: known-harmless events to hide (same matching fields, plus a reason).
        // To replace the built-in rules completely, set "addToBuiltIn" to false and list every rule here.
        // See docs/guide.md for the full reference.
        {
          "addToBuiltIn": true,
          "rules": [
          ],
          "ignore": [
          ]
        }
        """;

    /// <summary>Your entries first (first match wins), then the built-in ones.</summary>
    public static RuleSet Merge(RuleSet mine, RuleSet builtIn) => new()
    {
        AddToBuiltIn = true,
        Rules = [.. mine.Rules, .. builtIn.Rules],
        Ignore = [.. mine.Ignore ?? [], .. builtIn.Ignore ?? []],
        CategoryOrder = [.. mine.CategoryOrder ?? [], .. builtIn.CategoryOrder ?? []],
    };

    /// <summary>Creates <paramref name="path"/> from <see cref="StarterJson"/> if it doesn't exist yet.</summary>
    public static void EnsureFile(string path)
    {
        if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, StarterJson);
    }

    /// <summary>Reads a rules file; one marked "addToBuiltIn" is merged with the built-in rules.</summary>
    public static RuleSet LoadFile(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RuleSetException($"Could not read {path}: {ex.Message}", ex);
        }
        var set = Parse(json);
        return set.AddToBuiltIn ? Merge(set, LoadDefault()) : set;
    }

    /// <summary>The rules compiled into the app, used as a fallback.</summary>
    public static string LoadDefaultJson()
    {
        var asm = typeof(RuleSetLoader).Assembly;
        using var stream = asm.GetManifestResourceStream("EventTriage.Core.default-rules.json")
            ?? throw new InvalidOperationException("Embedded default rules are missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static RuleSet LoadDefault() => Parse(LoadDefaultJson());

    /// <summary>
    /// Loads rules from <paramref name="path"/>. Without the file, the rules built into the exe are used (nothing is
    /// written); if it is invalid the built-in rules are used and <paramref name="warning"/> explains why.
    /// </summary>
    public static RuleSet LoadOrDefault(string path, out string? warning)
    {
        warning = null;
        if (!File.Exists(path)) return LoadDefault();

        try
        {
            return LoadFile(path);
        }
        catch (RuleSetException ex)
        {
            warning = $"{ex.Message} Using built-in rules instead.";
            return LoadDefault();
        }
    }

    private static void CheckPatterns(EventMatcher m, string label, List<string> problems)
    {
        foreach (var (field, dict) in new[] { ("data", m.Data), ("notData", m.NotData) })
        foreach (var (key, pattern) in dict ?? [])
        {
            try
            {
                _ = new System.Text.RegularExpressions.Regex(pattern);
            }
            catch (ArgumentException ex)
            {
                problems.Add($"{label}: \"{field}\" pattern for {key} is not a valid regular expression ({ex.Message}).");
            }
        }
    }

    public static void Validate(RuleSet set)
    {
        var problems = new List<string>();
        for (var i = 0; i < set.Rules.Count; i++)
        {
            var r = set.Rules[i];
            var label = $"Rule #{i + 1}" + (string.IsNullOrWhiteSpace(r.Title) ? "" : $" ({r.Title})");
            if (!r.AllSources.Any()) problems.Add($"{label}: needs \"source\" or \"sources\".");
            if (!r.AnyEventId && (r.EventIds is null || r.EventIds.Count == 0)) problems.Add($"{label}: needs at least one entry in \"eventIds\" (or \"anyEventId\": true).");
            if (string.IsNullOrWhiteSpace(r.Category)) problems.Add($"{label}: needs a \"category\".");
            if (!Enum.IsDefined(r.Severity)) problems.Add($"{label}: \"severity\" must be Low, Medium, High or Critical.");
            if (r.EscalateAtCount is <= 0) problems.Add($"{label}: \"escalateAtCount\" must be greater than 0.");
            CheckPatterns(r, label, problems);
        }

        for (var i = 0; i < (set.Ignore ?? []).Count; i++)
        {
            var r = set.Ignore![i];
            var label = $"Ignore entry #{i + 1}";
            if (!r.AllSources.Any()) problems.Add($"{label}: needs \"source\" or \"sources\".");
            if (!r.AnyEventId && (r.EventIds is null || r.EventIds.Count == 0)) problems.Add($"{label}: needs at least one entry in \"eventIds\" (or \"anyEventId\": true).");
            CheckPatterns(r, label, problems);
        }
        set.Ignore ??= [];

        if (problems.Count > 0)
            throw new RuleSetException("rules.json has problems: " + string.Join(" ", problems));
    }

    public static string Serialize(RuleSet set) => JsonSerializer.Serialize(set, Options);
}
