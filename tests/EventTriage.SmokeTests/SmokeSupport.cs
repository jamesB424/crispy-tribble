using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EventTriage.App.Services;

namespace EventTriage.SmokeTests;

/// <summary>Runs only when EVENTTRIAGE_SMOKE=1, because the tests write to the real event logs.</summary>
public sealed class SmokeFactAttribute : FactAttribute
{
    public SmokeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("EVENTTRIAGE_SMOKE") != "1")
            Skip = "Set EVENTTRIAGE_SMOKE=1 to run Windows smoke tests (they write test events to the local logs).";
    }
}

internal static class Artifacts
{
    public static string Dir
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("EVENTTRIAGE_ARTIFACTS") ?? Path.Combine(AppContext.BaseDirectory, "artifacts");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string PathFor(string name) => Path.Combine(Dir, name);
}

/// <summary>Puts a few known-culprit events in the local logs so there is something to find.</summary>
internal static class SyntheticEvents
{
    private static readonly object Gate = new();
    private static bool _written;

    public static void EnsureWritten()
    {
        lock (Gate)
        {
            if (_written) return;
            // These sources already exist in the Application log on every Windows install.
            EventLog.WriteEntry("Application Error",
                "Faulting application name: EventTriageSmoke.exe (synthetic test event)", EventLogEntryType.Error, 1000);
            EventLog.WriteEntry("Application Hang",
                "The program EventTriageSmoke.exe stopped interacting with Windows (synthetic test event)", EventLogEntryType.Error, 1002);
            TryBadLogon();
            Thread.Sleep(1500); // let the log service flush
            _written = true;
        }
    }

    /// <summary>A network logon with a made-up account; produces Security 4625 if failure auditing is on.</summary>
    private static void TryBadLogon()
    {
        if (LogonUser("eventtriage-smoke-nobody", ".", "not-the-password", 3 /* NETWORK */, 0, out var token))
            CloseHandle(token);
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LogonUser(string user, string domain, string password, int logonType, int provider, out IntPtr token);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>Records what the app would show/copy/save instead of opening dialogs.</summary>
internal sealed class FakeUi : IUiServices
{
    public List<string> Errors { get; } = [];
    public string? Clipboard { get; private set; }
    public Queue<string> SavePaths { get; } = new();
    public List<string> Opened { get; } = [];

    public void ShowError(string title, string message) => Errors.Add($"{title}: {message}");
    public void Shutdown() { }
    public void OpenWithShell(string path) => Opened.Add(path);
    public bool SetClipboardText(string text) { Clipboard = text; return true; }
    public string? PickSaveFile(string title, string filter, string defaultFileName) => SavePaths.Count > 0 ? SavePaths.Dequeue() : null;
    public void ApplyTheme(bool dark) => ThemeManager.Apply(dark);
    public List<EventTriage.App.ViewModels.FleetViewModel> Fleets { get; } = [];
    public void ShowFleet(EventTriage.App.ViewModels.FleetViewModel viewModel) => Fleets.Add(viewModel);
}
