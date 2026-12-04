using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace EventTriage.Collection;

/// <summary>Detects elevation and relaunches the app elevated on request.</summary>
public static class ElevationService
{
    private const int ErrorCancelled = 1223; // user clicked "No" on the UAC prompt

    public static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts a new elevated copy of the app. Returns true if it started (the caller should then exit).
    /// <paramref name="error"/> is null when the user just declined the UAC prompt.
    /// </summary>
    public static bool TryRestartElevated(IEnumerable<string> args, out string? error)
    {
        error = null;
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            error = "Could not determine the application path.";
            return false;
        }

        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        foreach (var a in args) psi.ArgumentList.Add(a);

        try
        {
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
        catch (Win32Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
