namespace Raider.Core.Ports;

using Raider.Core.Models;

/// <summary>
/// Port for interacting with the game process.
/// </summary>
public interface IGamePort
{
    /// <summary>
    /// Gets the current game build version.
    /// </summary>
    Task<GameBuild> GetGameBuildAsync(CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Executes a chore.
    /// </summary>
    Task<ChoreExecutionResult> ExecuteChoreAsync(Chore chore, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Gets the current game state as JSON.
    /// </summary>
    Task<string> GetGameStateJsonAsync(CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Gets recent plugin log excerpt.
    /// </summary>
    Task<string> GetPluginLogExcerptAsync(int maxLines, CancellationToken cancellationToken = default);

    /// <summary>
    /// How the Instance is doing right now, from the plugin's health check; null when the plugin does not answer (the
    /// game closed or crashed). Never waits on the game's main thread for long, so a frozen game still answers.
    /// </summary>
    Task<InstanceStatus?> GetInstanceStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// What the plugin's health check says about its Instance.
/// </summary>
/// <param name="IsInGame">A player is logged in.</param>
/// <param name="CannotActReason">Why the plugin cannot act in the game at all (such as a build without Raid's
/// interop assemblies); null when it can.</param>
/// <param name="SinceLastFrame">How long since the game last ran a frame; null when the plugin does not say (an
/// older plugin) or no frame has run yet.</param>
/// <param name="InBattle">A battle or its result screen holds the game; null when it could not be told.</param>
public sealed record InstanceStatus(
    bool IsInGame,
    string? CannotActReason = null,
    TimeSpan? SinceLastFrame = null,
    bool? InBattle = null);

/// <summary>
/// Result of executing a chore through the game port.
/// </summary>
/// <param name="ComeBackIn">The Chore has more to do after this long (such as Tag Team Arena's next free refresh): the
/// Run does its other Chores meanwhile, then runs it again.</param>
public sealed record ChoreExecutionResult(
    bool Success,
    string? ErrorMessage = null,
    int GemsCollected = 0,
    object? Data = null,
    TimeSpan? ComeBackIn = null
);