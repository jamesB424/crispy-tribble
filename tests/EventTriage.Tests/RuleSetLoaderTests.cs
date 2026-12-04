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
    public void LoadOrDefault_creates_missing_file()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "rules.json");
            var set = RuleSetLoader.LoadOrDefault(path, out var warning);
            Assert.Null(warning);
            Assert.True(File.Exists(path));
            Assert.NotEmpty(set.Rules);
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
