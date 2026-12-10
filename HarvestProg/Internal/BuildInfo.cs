using System.Linq;
using System.Reflection;

namespace HarvestProg.Internal;

/// <summary>
/// What build of the plugin is running: the latest git commit and the build time, stamped into the dll by the
/// "StampBuildInfo" target in HarvestProg.csproj. Shown in the config window, to check the game has loaded
/// the build you expect.
/// </summary>
internal static class BuildInfo
{
    /// <summary>Short hash and message of the latest commit, e.g. "c49bf5a Scan crops: rebuild ...".</summary>
    public static string Commit { get; } = Metadata("GitCommit") is { Length: > 0 } commit ? commit : "unknown";

    /// <summary>True if the project folder had changes that weren't committed yet when it was built.</summary>
    public static bool Uncommitted { get; } = Metadata("GitUncommitted") is { } length && length != "0";

    /// <summary>Local time the dll was built, "yyyy-MM-dd HH:mm:ss".</summary>
    public static string BuildTime { get; } = Metadata("BuildTime") ?? "unknown";

    public static string Version { get; } = typeof(BuildInfo).Assembly.GetName().Version?.ToString() ?? "unknown";

    private static string? Metadata(string key)
        => typeof(BuildInfo).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value;
}
