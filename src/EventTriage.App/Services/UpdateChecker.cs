using System.Net.Http;
using System.Reflection;
using EventTriage.Core.Updates;

namespace EventTriage.App.Services;

/// <summary>Asks GitHub for the newest release. Only called when the user clicks "Check for updates".</summary>
public interface IUpdateChecker
{
    Version CurrentVersion { get; }

    /// <summary>Null if GitHub couldn't be reached or the answer couldn't be read.</summary>
    Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct);
}

public sealed class GitHubUpdateChecker : IUpdateChecker
{
    public Version CurrentVersion { get; } = ReadVersion();

    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("EventTriage-update-check");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var json = await http.GetStringAsync(UpdateCheck.LatestReleaseApi, ct);
            return UpdateCheck.ParseLatest(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private static Version ReadVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(GitHubUpdateChecker).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return UpdateCheck.ParseVersion(info) ?? asm.GetName().Version ?? new Version(1, 0, 0);
    }
}
