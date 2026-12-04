using EventTriage.Core.Health;
using EventTriage.Core.Models;

namespace EventTriage.Core.Crashes;

/// <summary>Turns crash dumps and the stability index into health checks.</summary>
public static class CrashEvaluator
{
    public static IReadOnlyList<HealthCheck> Checks(CrashInsight insight)
    {
        var list = new List<HealthCheck> { BlueScreens(insight) };
        if (insight.StabilityChecked || insight.StabilityIndex is not null) list.Add(Stability(insight.StabilityIndex));
        return list;
    }

    public static HealthCheck BlueScreens(CrashInsight insight)
    {
        const string name = "Blue screens";
        if (!insight.DumpsChecked)
            return HealthCheck.Unknown(name, insight.Notes.FirstOrDefault(n => n.Contains("dump", StringComparison.OrdinalIgnoreCase)) ?? "Crash dump folder could not be read.");

        var dumps = insight.Dumps.OrderByDescending(d => d.Time).ToList();
        if (dumps.Count == 0)
            return new HealthCheck(name, StatusColor.Green, "None in window",
                insight.OlderDumpCount > 0 ? $"{insight.OlderDumpCount} older crash dump(s) on disk." : null);

        var codes = dumps.GroupBy(d => d.BugcheckCode).OrderByDescending(g => g.Count())
            .Select(g => g.First().Stop.Name + (g.Count() > 1 ? $" x{g.Count()}" : "")).ToList();
        var last = dumps[0];
        var repeated = dumps.GroupBy(d => d.BugcheckCode).Any(g => g.Count() > 1);
        return new HealthCheck(name, StatusColor.Red,
            $"{dumps.Count} in window, last {last.Time:yyyy-MM-dd HH:mm} ({last.Stop.Name})",
            $"{string.Join(", ", codes)}. {last.Stop.Meaning}" + (repeated ? " The same stop code repeats, so it's one underlying cause." : ""),
            last.Stop.Fix);
    }

    /// <summary>Reliability Monitor index: 10 is perfect; it drops with each crash, hang and failed update.</summary>
    public static HealthCheck Stability(double? index)
    {
        const string name = "Stability index";
        if (index is not double v) return HealthCheck.Unknown(name, "Reliability Monitor has no data (the RacTask scheduled task may be disabled).");
        var value = $"{v:0.0} of 10";
        return v switch
        {
            < 3 => new HealthCheck(name, StatusColor.Red, value, "Reliability Monitor shows frequent crashes or failures.",
                "Open Reliability Monitor (perfmon /rel) to see what failed each day, and check the changes listed alongside."),
            < 6 => new HealthCheck(name, StatusColor.Amber, value, "Reliability Monitor shows recent crashes or failures.",
                "Open Reliability Monitor (perfmon /rel) to see what failed each day."),
            _ => new HealthCheck(name, StatusColor.Green, value),
        };
    }
}
