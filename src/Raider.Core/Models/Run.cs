namespace Raider.Core.Models;

/// <summary>
/// One execution of an Account's Routine, from attaching to that Account's Instance to its summary of each Chore's outcome.
/// <paramref name="ResourceChanges"/> is how much of each resource the Run spent (negative) and gained (positive), or
/// null when the plugin could not report the resources at the start or the end (see <see cref="Models.ResourceChanges"/>).
/// </summary>
public sealed record Run(
    string Id,
    Account Account,
    GameBuild TargetedGameBuild,
    GameBuild ActualGameBuild,
    IReadOnlyList<ChoreResult> Results,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    string LogDirectory,
    RunStatus Status = RunStatus.Completed,
    string? StatusMessage = null,
    IReadOnlyDictionary<string, double>? ResourceChanges = null
)
{
    public bool HasFailures => Results.Any(r => r.IsFailure);

    public bool IsGameBuildMismatch => !TargetedGameBuild.Matches(ActualGameBuild);

    public int FailureCount => Results.Count(r => r.IsFailure);

    public int SuccessCount => Results.Count(r => r.Outcome == ChoreOutcome.Success);

    public int BrokenByGameUpdateCount => Results.Count(r => r.Outcome == ChoreOutcome.BrokenByGameUpdate);

    public TimeSpan Duration => CompletedAt - StartedAt;
}

/// <summary>
/// How far a Run got.
/// </summary>
public enum RunStatus
{
    /// <summary>Every Chore in the Routine was attempted.</summary>
    Completed,

    /// <summary>
    /// Stopped on request before every Chore was attempted: the Chores that finished keep their results, the one
    /// running when the Run was stopped is not recorded, and the rest never ran.
    /// </summary>
    Stopped,

    /// <summary>
    /// Broken off because the Instance could not go on: it closed or crashed, its game froze, nobody was logged in, or
    /// its plugin cannot act in the game. <see cref="Run.StatusMessage"/> says which. The Chores that finished keep
    /// their results; the rest never ran (they are not recorded as failed, as nothing was wrong with them).
    /// </summary>
    Aborted
}

/// <summary>
/// Where a Run is: the Chore that has just started and its place in the Run's order (<paramref name="Number"/> of
/// <paramref name="Count"/>, counting from 1). With <paramref name="WaitingUntil"/>, the Run has nothing else to do and
/// waits until then to run <paramref name="Chore"/> again (see <see cref="Raider.Core.Ports.ChoreExecutionResult.ComeBackIn"/>);
/// <paramref name="Number"/> is then the last Chore that ran.
/// </summary>
public sealed record RunProgress(Chore Chore, int Number, int Count, DateTimeOffset? WaitingUntil = null);
