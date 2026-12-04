using System.Globalization;
using EventTriage.Core.Models;
using EventTriage.Core.Rules;

namespace EventTriage.Core.Analysis;

/// <summary>One faulting module inside an app's crashes, with what kind of code it is.</summary>
public sealed record CrashModule(string Name, int Count, string Kind);

/// <summary>Crashes and hangs of one program in the window, grouped by faulting module.</summary>
public sealed record AppCrashGroup(
    string App,
    int Crashes,
    int Hangs,
    DateTime Last,
    IReadOnlyList<CrashModule> Modules,
    IReadOnlyList<string> Exceptions,
    IReadOnlyList<string> Versions,
    string? Path)
{
    public int Total => Crashes + Hangs;
    public CrashModule? TopModule => Modules.FirstOrDefault();

    /// <summary>"chrome.exe: 5 crashes, 1 hang; nvwgf2umx.dll x4 (NVIDIA graphics driver)".</summary>
    public string Text
    {
        get
        {
            var counts = new List<string>();
            if (Crashes > 0) counts.Add(Crashes == 1 ? "1 crash" : $"{Crashes} crashes");
            if (Hangs > 0) counts.Add(Hangs == 1 ? "1 hang" : $"{Hangs} hangs");
            var modules = Modules.Count == 0 ? "" : "; " + string.Join(", ", Modules.Take(3).Select(m => $"{m.Name} x{m.Count} ({m.Kind})"));
            var ex = Exceptions.Count == 0 ? "" : "; " + string.Join(", ", Exceptions.Take(2));
            return $"{App}: {string.Join(", ", counts)}{modules}{ex}";
        }
    }
}

/// <summary>
/// Groups Application Error 1000, Application Hang 1002 and .NET Runtime 1026 by program and faulting module, and
/// says what the module is: the app itself, Windows, a graphics driver, a runtime, or a third-party DLL injected into it.
/// </summary>
public static class AppCrashAnalyzer
{
    public static IReadOnlyList<AppCrashGroup> Build(IEnumerable<TriageEvent> events)
    {
        var rows = new List<(string App, bool Hang, string? Module, string? Exception, string? Version, string? Path, DateTime Time)>();
        foreach (var e in events)
        {
            var source = SourceName.Normalize(e.DisplaySource);
            if (e.EventId == 1000 && source == SourceName.Normalize("Application Error"))
            {
                var d = EventDataParser.Parse(e.Xml).Ordered;
                var app = At(d, 0);
                if (app is null) continue;
                rows.Add((app, false, At(d, 3), At(d, 6), At(d, 1), At(d, 10), e.TimeCreated));
            }
            else if (e.EventId == 1002 && source == SourceName.Normalize("Application Hang"))
            {
                var d = EventDataParser.Parse(e.Xml).Ordered;
                var app = At(d, 0);
                if (app is null) continue;
                rows.Add((app, true, null, null, At(d, 1), At(d, 5), e.TimeCreated));
            }
            else if (e.EventId == 1026 && source == SourceName.Normalize(".NET Runtime"))
            {
                var app = DetailTemplate.MessageValue(e.Message, "Application");
                if (app is null) continue;
                var ex = DetailTemplate.MessageValue(e.Message, "Exception Info");
                rows.Add((app, false, "(.NET exception)", ex, null, null, e.TimeCreated));
            }
        }

        return rows
            .GroupBy(r => FileName(r.App), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var app = g.First().App is var a && a.Contains('\\') ? FileName(a) : g.First().App;
                var modules = g.Where(r => !r.Hang && r.Module is not null)
                    .GroupBy(r => r.Module!, StringComparer.OrdinalIgnoreCase)
                    .Select(m => new CrashModule(m.First().Module!, m.Count(), ModuleKind(m.First().Module!, app)))
                    .OrderByDescending(m => m.Count).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var exceptions = g.Where(r => !string.IsNullOrWhiteSpace(r.Exception))
                    .GroupBy(r => ExceptionText(r.Exception!), StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(x => x.Count()).Select(x => x.Key).ToList();
                var versions = g.Select(r => r.Version).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return new AppCrashGroup(app, g.Count(r => !r.Hang), g.Count(r => r.Hang), g.Max(r => r.Time), modules, exceptions, versions,
                    g.Select(r => r.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)));
            })
            .OrderByDescending(g => g.Total).ThenByDescending(g => g.Last)
            .ToList();
    }

    /// <summary>Findings for programs that crash or hang repeatedly (3+ times), worst first.</summary>
    public static IEnumerable<Finding> Findings(IReadOnlyList<AppCrashGroup> groups, int max = 3) =>
        groups.Where(g => g.Total >= 3).Take(max).Select(g =>
        {
            var top = g.TopModule;
            var counts = g.Crashes > 0 && g.Hangs > 0 ? $"{N(g.Crashes, "crash", "crashes")} and {N(g.Hangs, "hang", "hangs")}"
                : g.Crashes > 0 ? $"crashed {g.Crashes} times" : $"hung {g.Hangs} times";
            var title = top is null ? $"{g.App} {counts}" : $"{g.App} {counts}, {(top.Count == g.Crashes ? "all" : $"{top.Count}")} in {top.Name}";
            var detail = new List<string> { g.Text + "." };
            if (g.Versions.Count > 1) detail.Add($"Versions seen: {string.Join(", ", g.Versions.Take(3))}.");
            if (g.Path is not null) detail.Add($"Path: {g.Path}.");
            var severity = g.Total >= 10 ? StatusColor.Red : StatusColor.Amber;
            return new Finding(severity, title, string.Join(" ", detail), Fix(g), g.Last);
        });

    public static string Fix(AppCrashGroup g)
    {
        var top = g.TopModule;
        if (top is null)
            return "Hangs, not crashes: look for slow network drives or mapped shares, add-ins, low memory or a failing disk, and update the app.";
        if (top.Kind.Contains("graphics driver", StringComparison.Ordinal))
            return "The crash is inside the graphics driver, not the app: clean-install the GPU driver (or roll back a recent one), remove GPU overclocks, and turn off hardware acceleration in the app if it has the option.";
        if (top.Kind.StartsWith("third-party", StringComparison.Ordinal) || top.Kind.StartsWith("overlay", StringComparison.Ordinal) || top.Kind.StartsWith("security", StringComparison.Ordinal))
            return $"{top.Name} isn't part of {g.App}: it was loaded into it. Find what installed it (search for the file), then update, disable or uninstall that add-in, overlay or agent and see if the crashes stop.";
        if (top.Kind.StartsWith(".NET", StringComparison.Ordinal))
            return "An unhandled .NET exception: update or repair the app and the .NET runtime it uses. The exception name usually says what it couldn't find or open.";
        if (top.Kind.StartsWith("the app", StringComparison.Ordinal))
            return $"The crash is in {g.App}'s own code: update or reinstall it, reset its settings/profile, and report it to the vendor with the exception code.";
        if (top.Kind.StartsWith("Visual C++", StringComparison.Ordinal))
            return "Repair or reinstall the Microsoft Visual C++ Redistributables (x64 and x86), then update or reinstall the app.";
        return $"The crash is reported in Windows code ({top.Name}), which usually means the app passed it something bad: update or reinstall {g.App}, check its add-ins, and run 'sfc /scannow' and 'DISM /Online /Cleanup-Image /RestoreHealth' if several apps crash the same way.";
    }

    /// <summary>What kind of code a faulting module is.</summary>
    public static string ModuleKind(string module, string app)
    {
        var m = FileName(module).ToLowerInvariant();
        if (m == "(.net exception)") return ".NET exception";
        if (string.Equals(m, FileName(app), StringComparison.OrdinalIgnoreCase) || m == "unknown") return m == "unknown" ? "unknown module" : "the app itself";
        if (m.StartsWith("nvwgf2um") || m.StartsWith("nvoglv") || m.StartsWith("nvd3dum") || m.StartsWith("nvldumd") || m.StartsWith("nvcuda") || m.StartsWith("nvapi"))
            return "NVIDIA graphics driver";
        if (m.StartsWith("atidxx") || m.StartsWith("amdxx") || m.StartsWith("atio6axx") || m.StartsWith("aticfx") || m.StartsWith("amdxc") || m.StartsWith("amdvlk") || m.StartsWith("atiumd") || m.StartsWith("amdihk"))
            return "AMD graphics driver";
        if (m.StartsWith("igd") || m.StartsWith("igc") || m.StartsWith("igxel") || m.StartsWith("ig9icd") || m.StartsWith("ig7icd") || m.StartsWith("igvk"))
            return "Intel graphics driver";
        if (m is "d3d11.dll" or "d3d12.dll" or "d3d12core.dll" or "dxgi.dll" or "d3d9.dll" or "dxcore.dll")
            return "DirectX (Windows graphics)";
        if (m is "clr.dll" or "coreclr.dll" or "mscorwks.dll" or "clrjit.dll" or "mscorlib.ni.dll" or "system.private.corelib.dll")
            return ".NET runtime";
        if (m.StartsWith("vcruntime") || m.StartsWith("msvcp") || m.StartsWith("msvcr") || m is "ucrtbase.dll" or "concrt140.dll")
            return m == "ucrtbase.dll" ? "Windows C runtime" : "Visual C++ runtime";
        if (m is "ntdll.dll" or "kernelbase.dll" or "kernel32.dll" or "user32.dll" or "win32u.dll" or "combase.dll" or "ole32.dll" or "rpcrt4.dll" or "shell32.dll"
            or "windows.storage.dll" or "explorerframe.dll" or "twinui.dll" or "msvcrt.dll" or "gdi32full.dll" or "sechost.dll" or "ws2_32.dll" or "comctl32.dll"
            or "mrmcorer.dll" or "windows.ui.xaml.dll" or "microsoft.ui.xaml.dll" or "edgehtml.dll" or "mshtml.dll" or "wininet.dll" or "winhttp.dll" or "bcrypt.dll")
            return "Windows component";
        if (m.StartsWith("rtsshooks") || m.StartsWith("discordhook") || m.StartsWith("gameoverlayrenderer") || m.StartsWith("igo") && m.EndsWith("64.dll") || m.StartsWith("nvspcap")
            || m.StartsWith("obs-") || m.StartsWith("graphics-hook") || m.StartsWith("reshade") || m.StartsWith("overlay"))
            return "overlay or capture tool hook";
        if (m.StartsWith("umppc") || m.StartsWith("cyinjct") || m.StartsWith("cyvrtrap") || m.StartsWith("aswhook") || m.StartsWith("sophos") || m.StartsWith("hmpalert")
            || m.StartsWith("sentinel") || m.StartsWith("inprocessclient") || m.StartsWith("bdhkm") || m.StartsWith("atcuf") || m.StartsWith("klhk") || m.StartsWith("mfe") || m.StartsWith("epmntdrv")
            || m.StartsWith("ctiuser") || m.StartsWith("tmumh") || m.StartsWith("edrsvc") || m.StartsWith("avghook") || m.StartsWith("esetsys") || m.StartsWith("ebehmoni"))
            return "security product hook";
        return "third-party DLL loaded into the app";
    }

    private static readonly Dictionary<uint, string> ExceptionNames = new()
    {
        [0xC0000005] = "access violation",
        [0xC0000409] = "stack buffer overrun / fail-fast",
        [0xC0000374] = "heap corruption",
        [0xE0434352] = ".NET exception",
        [0xE06D7363] = "C++ exception",
        [0x80000003] = "breakpoint",
        [0xC000041D] = "unhandled exception in a callback",
        [0xC0000135] = "DLL not found",
        [0xC06D007E] = "DLL not found (delay load)",
        [0xC06D007F] = "function not found (delay load)",
        [0xC00000FD] = "stack overflow",
        [0xC0000096] = "privileged instruction",
        [0xC000001D] = "illegal instruction",
        [0xC0000094] = "divide by zero",
        [0xC0000602] = "fail-fast",
        [0xC000027B] = "app model error (Store/WinUI app)",
        [0xC0000417] = "invalid parameter (C runtime)",
        [0x40000015] = "abort",
        [0xCFFFFFFF] = "app hang/terminated",
    };

    /// <summary>"0xc0000005" becomes "0xC0000005 (access violation)"; other text is kept.</summary>
    public static string ExceptionText(string raw)
    {
        var v = raw.Trim();
        var digits = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? v[2..] : v;
        if (digits.Length is >= 6 and <= 8 && uint.TryParse(digits, NumberStyles.HexNumber, null, out var code))
            return ExceptionNames.TryGetValue(code, out var name) ? $"0x{code:X8} ({name})" : $"0x{code:X8}";
        return v;
    }

    private static string N(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    private static string? At(IReadOnlyList<string> d, int i) => i < d.Count && !string.IsNullOrWhiteSpace(d[i]) ? d[i].Trim() : null;

    private static string FileName(string path)
    {
        var i = path.LastIndexOfAny(['\\', '/']);
        return i >= 0 ? path[(i + 1)..] : path;
    }
}
