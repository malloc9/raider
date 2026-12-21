namespace Raider.Core.Models;

/// <summary>
/// Represents a detected running game instance with its associated Account.
/// </summary>
/// <param name="GameUserId">Raid's user id of the player logged in to this Instance; null when nobody is logged in
/// or the plugin can't be reached.</param>
/// <param name="PlayerName">That player's in-game name, when the plugin could read it.</param>
/// <param name="RunsOutdatedPlugin">The game answered with an older plugin build than the one Raider ships, so it runs
/// without Raider's latest fixes until it is restarted.</param>
public sealed record Instance(
    string Id,
    int ProcessId,
    string GamePath,
    string? AccountId,
    InstanceState State,
    DateTimeOffset? LastRunStartedAt,
    DateTimeOffset? LastRunCompletedAt,
    RunStatus? LastRunStatus,
    string? LastRunMessage,
    string? GameUserId = null,
    string? PlayerName = null,
    bool RunsOutdatedPlugin = false);

/// <summary>
/// Current state of an Instance.
/// </summary>
public enum InstanceState
{
    /// <summary>Instance is idle, not running any routine.</summary>
    Idle,

    /// <summary>Instance is busy (running a routine).</summary>
    Busy,

    /// <summary>Instance is currently executing chores.</summary>
    Running,

    /// <summary>Instance completed its routine successfully today.</summary>
    DoneToday,

    /// <summary>Instance's last run failed.</summary>
    Failed,

    /// <summary>Another instance is already running this Account (duplicate).</summary>
    Duplicate
}