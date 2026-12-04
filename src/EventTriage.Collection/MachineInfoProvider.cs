using System.Diagnostics.Eventing.Reader;
using EventTriage.Core.Models;
using Microsoft.Win32;

namespace EventTriage.Collection;

/// <summary>Computer name, OS build and uptime for the summary.</summary>
public static class MachineInfoProvider
{
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public static MachineInfo GetLocal()
    {
        var (description, build) = ReadOs(Registry.LocalMachine);
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new MachineInfo
        {
            ComputerName = Environment.MachineName,
            OsDescription = description,
            OsBuild = build,
            Uptime = uptime,
            LastBoot = DateTime.Now - uptime,
        };
    }

    /// <summary>
    /// Best effort for a remote machine: OS from the remote registry (needs the RemoteRegistry service),
    /// last boot from the newest Kernel-General 12 ("operating system started") event.
    /// </summary>
    public static MachineInfo GetRemote(string computerName)
    {
        var description = "Unknown";
        var build = "Unknown";
        try
        {
            using var hklm = RegistryKey.OpenRemoteBaseKey(RegistryHive.LocalMachine, computerName);
            (description, build) = ReadOs(hklm);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Remote Registry not running or access denied: leave as Unknown.
        }

        DateTime? lastBoot = null;
        try
        {
            using var session = new EventLogSession(computerName);
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12]]")
            {
                Session = session,
                ReverseDirection = true,
            };
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            lastBoot = record?.TimeCreated;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
        }

        return new MachineInfo
        {
            ComputerName = computerName.ToUpperInvariant(),
            OsDescription = description,
            OsBuild = build,
            LastBoot = lastBoot,
            Uptime = lastBoot is DateTime b ? DateTime.Now - b : null,
            IsRemote = true,
        };
    }

    private static (string, string) ReadOs(RegistryKey hklm)
    {
        try
        {
            using var key = hklm.OpenSubKey(CurrentVersionKey);
            if (key is null) return ("Unknown", "Unknown");
            return OsVersion.Describe(
                key.GetValue("ProductName") as string,
                key.GetValue("DisplayVersion") as string ?? key.GetValue("ReleaseId") as string,
                key.GetValue("CurrentBuildNumber") as string ?? key.GetValue("CurrentBuild") as string,
                key.GetValue("UBR") is int ubr ? ubr : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ("Unknown", "Unknown");
        }
    }
}
