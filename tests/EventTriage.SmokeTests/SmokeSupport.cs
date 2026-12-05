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

/// <summary>Saves a live log to an .evtx file with wevtutil, as a customer would send one.</summary>
internal static class SavedLogs
{
    public static string Export(string log)
    {
        var path = Artifacts.PathFor($"{log}-saved.evtx");
        if (File.Exists(path)) File.Delete(path);
        // Last 2 days only, to keep the file small.
        var psi = new ProcessStartInfo("wevtutil.exe", $"epl {log} \"{path}\" \"/q:*[System[TimeCreated[timediff(@SystemTime) <= 172800000]]]\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || !File.Exists(path)) throw new Exception($"wevtutil epl {log} failed ({p.ExitCode}): {err}");
        return path;
    }
}

/// <summary>Pretends GitHub has a newer release, so the update link can be checked without the network.</summary>
internal sealed class FakeUpdates : EventTriage.App.Services.IUpdateChecker
{
    public Version CurrentVersion { get; } = new(1, 6, 0);
    public Task<EventTriage.Core.Updates.ReleaseInfo?> GetLatestAsync(CancellationToken ct) =>
        Task.FromResult<EventTriage.Core.Updates.ReleaseInfo?>(new(new Version(1, 7, 0), "v1.7.0", "https://github.com/jamesB424/crispy-tribble/releases/tag/v1.7.0"));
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
    public void ApplyTheme(bool dark, bool highContrast = false) => ThemeManager.Apply(dark, highContrast);

    /// <summary>The flag dialog's answer: edit the proposal, or null to cancel.</summary>
    public Func<EventTriage.App.ViewModels.FlagRuleViewModel, EventTriage.App.ViewModels.FlagRuleViewModel?> FlagAnswer { get; set; } = p => p;
    public EventTriage.App.ViewModels.FlagRuleViewModel? AskFlagRule(EventTriage.App.ViewModels.FlagRuleViewModel proposal) => FlagAnswer(proposal);

    /// <summary>The settings dialog: change the view model, then return true to save.</summary>
    public Func<EventTriage.App.ViewModels.SettingsViewModel, bool> SettingsAnswer { get; set; } = _ => false;
    public bool ShowSettings(EventTriage.App.ViewModels.SettingsViewModel viewModel) => SettingsAnswer(viewModel);

    public Queue<string> OpenFilePaths { get; } = new();
    public string? PickOpenFile(string title, string filter) => OpenFilePaths.Count > 0 ? OpenFilePaths.Dequeue() : null;
    public List<EventTriage.App.ViewModels.FleetViewModel> Fleets { get; } = [];
    public void ShowFleet(EventTriage.App.ViewModels.FleetViewModel viewModel) => Fleets.Add(viewModel);
    public List<EventTriage.App.ViewModels.CompareViewModel> Compares { get; } = [];
    public void ShowCompare(EventTriage.App.ViewModels.CompareViewModel viewModel) => Compares.Add(viewModel);
    public Queue<IReadOnlyList<string>> OpenPaths { get; } = new();
    public IReadOnlyList<string>? PickOpenFiles(string title, string filter) => OpenPaths.Count > 0 ? OpenPaths.Dequeue() : null;
    public bool ConfirmAnswer { get; set; }
    public bool Confirm(string title, string message) => ConfirmAnswer;
    public List<string> Launched { get; } = [];
    public string? Launch(string file, string? arguments, bool elevate) { Launched.Add($"{file} {arguments}".Trim()); return null; }
}
