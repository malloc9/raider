namespace Raider.Core.Services;

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

/// <summary>
/// Tells plugin builds apart by their module version id (MVID): a fresh id for every build whose code changed, the same
/// one for an unchanged rebuild. The plugin reports its own in its health check (<c>pluginBuild</c>), so Raider can see
/// an Instance still running an older build than the one it ships.
/// </summary>
public static class PluginBuildId
{
    private static readonly Lazy<string?> BundledBuild = new(() =>
        Of(Path.Combine(AppContext.BaseDirectory, "plugin", "Raider.Plugin.dll")));

    /// <summary>The build of the plugin shipped next to this app; null when it is missing or unreadable.</summary>
    public static string? Bundled => BundledBuild.Value;

    /// <summary>The build id of the assembly at <paramref name="dllPath"/>; null when it is missing or unreadable.</summary>
    public static string? Of(string dllPath)
    {
        try
        {
            if (!File.Exists(dllPath))
                return null;

            using var stream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(stream);
            var metadata = pe.GetMetadataReader();
            return metadata.GetGuid(metadata.GetModuleDefinition().Mvid).ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a plugin that answered its health check with <paramref name="reportedBuild"/> is older than
    /// <paramref name="bundledBuild"/>. A plugin that reports no build predates build ids, so it is older too.
    /// Unknown when the bundled build itself is unknown: then nothing is called outdated.
    /// </summary>
    public static bool IsOutdated(string? reportedBuild, string? bundledBuild) =>
        bundledBuild != null && !string.Equals(reportedBuild, bundledBuild, StringComparison.OrdinalIgnoreCase);
}
