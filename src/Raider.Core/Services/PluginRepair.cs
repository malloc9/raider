namespace Raider.Core.Services;

using Raider.Core.Models;

/// <summary>
/// Puts BepInEx and the plugin back in the game folder when they are missing. A Plarium Play update of Raid deletes
/// every file it doesn't ship, BepInEx, the plugin and its token included (leaving empty folders), so after an update
/// no Instance loads the plugin and Raider sees only bare processes (see ADR 0001).
/// Also puts in the plugin build that comes with this Raider when the installed one differs, so a rebuilt Raider (such as
/// one built once Raid has regenerated its interop assemblies after an update) reaches the game.
/// A repaired plugin only loads when Raid next starts: Instances running already stay without it until restarted.
/// </summary>
public sealed class PluginRepair
{
    /// <summary>How long a failed repair waits before it is tried again on its own.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    private readonly IGameDetectionService _gameDetection;
    private readonly IPluginInstallerService _installer;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private DateTimeOffset? _failedAt;

    public PluginRepair(IGameDetectionService gameDetection, IPluginInstallerService installer, Func<DateTimeOffset>? now = null)
    {
        _gameDetection = gameDetection;
        _installer = installer;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Reinstalls BepInEx and the plugin when any of their files is missing. Cheap when nothing is: only checks files.
    /// After a failed repair, it waits <see cref="RetryAfterFailure"/> before trying again, unless
    /// <paramref name="retryNow"/> (the player asked). Never throws.
    /// </summary>
    public async Task<PluginRepairResult> EnsureInstalledAsync(
        IProgress<string>? progress = null, bool retryNow = false, CancellationToken cancellationToken = default)
    {
        if (!await _oneAtATime.WaitAsync(0, cancellationToken))
        {
            return new PluginRepairResult(PluginRepairOutcome.Busy);
        }

        try
        {
            var game = await _gameDetection.FindGameInstallationAsync(cancellationToken);
            if (game == null)
            {
                return new PluginRepairResult(PluginRepairOutcome.NoGame, "Raid was not found");
            }

            if (await _installer.GetInstallStateAsync(game, cancellationToken) != PluginInstallState.NotInstalled)
            {
                _failedAt = null;
                if (_installer.IsPluginCurrent(game))
                {
                    return new PluginRepairResult(PluginRepairOutcome.AlreadyInstalled, Game: game);
                }

                // Raider was rebuilt since the plugin was installed (or the installed one was built without Raid's
                // interop, before Raid regenerated it): put this build in, BepInEx stays
                progress?.Report("Updating the plugin in the game folder to this Raider's build...");
                _installer.UpdatePlugin(game);
                return new PluginRepairResult(PluginRepairOutcome.PluginUpdated, Game: game);
            }

            if (!retryNow && _failedAt is { } failedAt && _now() - failedAt < RetryAfterFailure)
            {
                return new PluginRepairResult(PluginRepairOutcome.WaitingToRetry, Game: game);
            }

            var token = await _installer.GetOrCreateTokenAsync(game, cancellationToken);
            var result = await _installer.InstallAsync(game, token, progress, cancellationToken);
            if (!result.Success)
            {
                _failedAt = _now();
                return new PluginRepairResult(PluginRepairOutcome.Failed, result.ErrorMessage ?? "unknown error", game);
            }

            _failedAt = null;
            return new PluginRepairResult(PluginRepairOutcome.Reinstalled, Game: game, Token: token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _failedAt = _now();
            return new PluginRepairResult(PluginRepairOutcome.Failed, ex.Message);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }
}

/// <summary>What <see cref="PluginRepair.EnsureInstalledAsync"/> did. <paramref name="Token"/> is set when it reinstalled.</summary>
public sealed record PluginRepairResult(
    PluginRepairOutcome Outcome,
    string? Message = null,
    GameInstallation? Game = null,
    string? Token = null);

public enum PluginRepairOutcome
{
    /// <summary>Every file was there; nothing was done.</summary>
    AlreadyInstalled,

    /// <summary>Files were missing and BepInEx and the plugin were put back; running Instances need a restart.</summary>
    Reinstalled,

    /// <summary>BepInEx was there, but the plugin differed from this Raider's build and was replaced; running Instances need a restart.</summary>
    PluginUpdated,

    /// <summary>Files were missing and putting them back failed.</summary>
    Failed,

    /// <summary>Files are missing, but the last repair failed a short while ago; not tried again yet.</summary>
    WaitingToRetry,

    /// <summary>Raid's game folder was not found.</summary>
    NoGame,

    /// <summary>Another repair is under way.</summary>
    Busy
}
