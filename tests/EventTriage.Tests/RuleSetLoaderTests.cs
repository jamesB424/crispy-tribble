using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Tests;

public class RuleSetLoaderTests
{
    [Fact]
    public void Default_rules_load_and_validate()
    {
        var set = RuleSetLoader.LoadDefault();
        Assert.NotEmpty(set.Rules);
        Assert.Equal(13, set.Categories.Count);
        Assert.Equal("Disk / storage", set.Categories[0]);
    }

    [Fact]
    public void Shipped_rules_json_matches_embedded_defaults()
    {
        // The app copies this file next to the exe; it must stay a valid rule file.
        var path = Path.Combine(AppContext.BaseDirectory, "default-rules.json");
        var set = RuleSetLoader.LoadFile(path);
        Assert.Equal(RuleSetLoader.LoadDefault().Rules.Count, set.Rules.Count);
    }

    [Fact]
    public void Parse_reports_line_number_for_bad_json()
    {
        var json = "{\n  \"rules\": [\n    { \"source\": \"disk\" \"eventIds\": [7] }\n  ]\n}";
        var ex = Assert.Throws<RuleSetException>(() => RuleSetLoader.Parse(json));
        Assert.Contains("line 3", ex.Message);
    }

    [Fact]
    public void Parse_allows_comments_and_trailing_commas()
    {
        var json = """
            {
              // comment
              "rules": [
                { "source": "disk", "eventIds": [7], "category": "Disk", "severity": "high", "explanation": "x", },
              ],
            }
            """;
        var set = RuleSetLoader.Parse(json);
        Assert.Equal(RuleSeverity.High, set.Rules[0].Severity);
    }

    [Theory]
    [InlineData("""{ "rules": [ { "eventIds": [7], "category": "Disk" } ] }""", "source")]
    [InlineData("""{ "rules": [ { "source": "disk", "eventIds": [], "category": "Disk" } ] }""", "eventIds")]
    [InlineData("""{ "rules": [ { "source": "disk", "eventIds": [7] } ] }""", "category")]
    [InlineData("""{ "rules": [ { "source": "disk", "eventIds": [7], "category": "Disk", "escalateAtCount": 0 } ] }""", "escalateAtCount")]
    public void Validation_rejects_incomplete_rules(string json, string expectedField)
    {
        var ex = Assert.Throws<RuleSetException>(() => RuleSetLoader.Parse(json));
        Assert.Contains(expectedField, ex.Message);
    }

    [Fact]
    public void Unknown_severity_is_a_clear_error()
    {
        var json = """{ "rules": [ { "source": "disk", "eventIds": [7], "category": "Disk", "severity": "Severe" } ] }""";
        Assert.Throws<RuleSetException>(() => RuleSetLoader.Parse(json));
    }

    [Fact]
    public void LoadOrDefault_uses_built_in_rules_without_writing_a_file()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "rules.json");
            var set = RuleSetLoader.LoadOrDefault(path, out var warning);
            Assert.Null(warning);
            Assert.False(File.Exists(path));
            Assert.Equal(RuleSetLoader.LoadDefault().Rules.Count, set.Rules.Count);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Starter_file_adds_to_the_built_in_rules()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "rules.json");
            RuleSetLoader.EnsureFile(path);
            var builtIn = RuleSetLoader.LoadDefault();
            var empty = RuleSetLoader.LoadOrDefault(path, out var warning);
            Assert.Null(warning);
            Assert.Equal(builtIn.Rules.Count, empty.Rules.Count);
            Assert.Equal(builtIn.Ignore.Count, empty.Ignore.Count);

            // Hide as harmless on a missing file starts from the starter, not a full copy.
            File.Delete(path);
            RuleFileEditor.AddToFile(path, j => RuleFileEditor.AddIgnore(j, RuleFileEditor.IgnoreFor(TestData.Event("Contoso", 9), "mine")));
            var text = File.ReadAllText(path);
            Assert.Contains("\"addToBuiltIn\": true", text);
            Assert.True(text.Length < 3000);
            var set = RuleSetLoader.LoadOrDefault(path, out warning);
            Assert.Null(warning);
            Assert.Equal(builtIn.Ignore.Count + 1, set.Ignore.Count);
            Assert.Equal("Contoso", set.Ignore[0].Source);
            Assert.Equal(builtIn.Rules.Count, set.Rules.Count);

            // A flagged rule comes first, so it wins over a built-in one for the same event.
            RuleFileEditor.AddToFile(path, j => RuleFileEditor.AddRule(j, RuleFileEditor.RuleFor(TestData.Event("disk", 7), "Mine", RuleSeverity.Low, "My disk rule", null, null)));
            var engine = new RuleEngine(RuleSetLoader.LoadOrDefault(path, out _));
            Assert.Equal("My disk rule", engine.Match(TestData.Event("disk", 7))!.Rule.DisplayTitle);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_full_rules_file_still_replaces_the_built_in_rules()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "rules.json");
            File.WriteAllText(path, """{ "rules": [ { "source": "disk", "eventIds": [7], "category": "Disk", "severity": "High" } ] }""");
            var set = RuleSetLoader.LoadOrDefault(path, out var warning);
            Assert.Null(warning);
            Assert.Single(set.Rules);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void LoadOrDefault_falls_back_with_warning_on_invalid_file()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "rules.json");
            File.WriteAllText(path, "{ not json");
            var set = RuleSetLoader.LoadOrDefault(path, out var warning);
            Assert.NotNull(warning);
            Assert.Contains("built-in rules", warning);
            Assert.Equal(RuleSetLoader.LoadDefault().Rules.Count, set.Rules.Count);
        }
        finally { dir.Delete(true); }
    }
}
