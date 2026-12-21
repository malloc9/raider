namespace Raider.Core.Services;

using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Raider.Core.Models;
using Raider.Core.Ports;

/// <summary>
/// Detects running Raid: Shadow Legends instances by finding Raid.exe processes, and asks each one's plugin who is
/// logged in so the Instance can be matched to its Account.
/// </summary>
public sealed class InstanceDetectionService : IInstanceDetectionService
{
    private const string RaidProcessName = "Raid";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly PluginConnection _connection;
    private readonly HttpMessageHandler? _innerHandler;
    private readonly Func<string?> _bundledPluginBuild;

    /// <param name="bundledPluginBuild">The plugin build Raider ships; defaults to <see cref="PluginBuildId.Bundled"/>.</param>
    public InstanceDetectionService(
        PluginConnection connection,
        HttpMessageHandler? innerHandler = null,
        Func<string?>? bundledPluginBuild = null)
    {
        _connection = connection;
        _innerHandler = innerHandler;
        _bundledPluginBuild = bundledPluginBuild ?? (() => PluginBuildId.Bundled);
    }

    public async Task<IReadOnlyList<Instance>> DetectInstancesAsync(IReadOnlyList<Account> accounts, CancellationToken cancellationToken = default)
    {
        var instances = new List<Instance>();

        // A crashed or killed game leaves its registration behind; clear those before reading the live ones
        try
        {
            _connection.DeleteDeadRegistrations();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        foreach (var process in Process.GetProcessesByName(RaidProcessName))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // No main window yet means the game is still starting (or is a helper process)
            if (process.MainWindowHandle == IntPtr.Zero)
                continue;

            var health = await ReadHealthAsync(process.Id, cancellationToken);
            var player = PlayerFrom(health);
            var account = player == null
                ? null
                : accounts.FirstOrDefault(a => a.GameUserId == player.UserId);

            instances.Add(new Instance(
                Id: process.Id.ToString(),
                ProcessId: process.Id,
                GamePath: TryGetPath(process),
                AccountId: account?.Id,
                State: InstanceState.Idle,
                LastRunStartedAt: null,
                LastRunCompletedAt: null,
                LastRunStatus: null,
                LastRunMessage: null,
                GameUserId: player?.UserId,
                PlayerName: player?.PlayerName,
                RunsOutdatedPlugin: health != null && PluginBuildId.IsOutdated(health.PluginBuild, _bundledPluginBuild())));
        }

        return instances;
    }

    /// <summary>
    /// Asks the plugin in process <paramref name="pid"/> who is logged in; null when the plugin isn't loaded there,
    /// can't be reached, or nobody is logged in yet.
    /// </summary>
    public async Task<LoggedInPlayer?> IdentifyPlayerAsync(int pid, CancellationToken cancellationToken = default) =>
        PlayerFrom(await ReadHealthAsync(pid, cancellationToken));

    private static LoggedInPlayer? PlayerFrom(HealthResponse? health) =>
        health is { IsInGame: true, UserId: { Length: > 0 } userId }
            ? new LoggedInPlayer(userId, health.PlayerName)
            : null;

    /// <summary>The health check of the plugin in process <paramref name="pid"/>; null when it doesn't answer.</summary>
    private async Task<HealthResponse?> ReadHealthAsync(int pid, CancellationToken cancellationToken)
    {
        if (_connection.InstanceFor(pid) == null)
            return null;

        // Keep a handler the caller passed in (tests) alive across calls
        using var client = new HttpClient(_connection.CreateHandlerFor(pid, _innerHandler), disposeHandler: _innerHandler == null)
        {
            BaseAddress = PluginConnection.PlaceholderBaseUrl,
            Timeout = TimeSpan.FromSeconds(5)
        };

        try
        {
            return await client.GetFromJsonAsync<HealthResponse>("health", JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    private static string TryGetPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName ?? string.Empty;
        }
        catch
        {
            // An elevated game hides its path; the Instance is still usable through its plugin
            return string.Empty;
        }
    }

    private sealed class HealthResponse
    {
        public bool IsInGame { get; set; }
        public string? UserId { get; set; }
        public string? PlayerName { get; set; }
        public string? PluginBuild { get; set; }
    }
}

/// <summary>The player logged in to an Instance, as its plugin reports them.</summary>
public sealed record LoggedInPlayer(string UserId, string? PlayerName);
