namespace Raider.Core.Models;

using System.Text.RegularExpressions;

/// <summary>
/// One error a Run met, kept in the error log so the errors of every Run can be looked at together later: a Chore that
/// failed, a problem inside a Chore that still succeeded (see <see cref="ChoreProblems"/>), or a Run that broke off
/// with an unexpected error. <see cref="Key"/> is the same for the same error met again, so repeats can be grouped.
/// </summary>
public sealed record CollectedError(
    DateTimeOffset At,
    CollectedErrorKind Kind,
    string RunId,
    string AccountId,
    string GameBuild,
    string? ChoreId,
    string? ChoreName,
    string Message,
    string? SnapshotPath = null)
{
    /// <summary>
    /// What makes two errors "the same": the Chore, the kind and the message with its numbers and ids blanked out,
    /// so "3 left for the next Run" and "5 left for the next Run" group together.
    /// </summary>
    public string Key => $"{ChoreId ?? "run"}|{Kind}|{Normalize(Message)}";

    private static string Normalize(string message) =>
        Regex.Replace(message, @"\b[0-9a-fA-F]{8,}\b|\d+(\.\d+)?", "#").Trim();

    /// <summary>Every error of <paramref name="run"/>, in the Run's order; empty when it met none.</summary>
    public static IReadOnlyList<CollectedError> Of(Run run)
    {
        var errors = new List<CollectedError>();
        foreach (var result in run.Results)
        {
            if (result.IsFailure)
            {
                var kind = result.Outcome == ChoreOutcome.BrokenByGameUpdate
                    ? CollectedErrorKind.BrokenByGameUpdate
                    : CollectedErrorKind.Failed;
                errors.Add(ForChore(run, result, kind, result.ErrorMessage ?? "Unknown error", result.SnapshotPath));
                continue;
            }

            errors.AddRange(ChoreProblems.Of(result)
                .Select(problem => ForChore(run, result, CollectedErrorKind.Problem, problem, null)));
        }

        if (run.Status == RunStatus.Aborted)
        {
            // Once, for the whole Run: the Chores it did not get to are not errors of their own
            errors.Add(new CollectedError(run.CompletedAt, CollectedErrorKind.Aborted, run.Id, run.Account.Id,
                run.ActualGameBuild.Version, null, null, run.StatusMessage ?? "The Run broke off"));
        }

        return errors;
    }

    /// <summary>A Run that broke off with an unexpected error, before it could come back with its results.</summary>
    public static CollectedError RunError(string runId, Account account, Exception exception) =>
        new(DateTimeOffset.UtcNow, CollectedErrorKind.RunError, runId, account.Id, Models.GameBuild.Unknown.Version,
            null, null, $"{exception.GetType().Name}: {exception.Message}");

    private static CollectedError ForChore(Run run, ChoreResult result, CollectedErrorKind kind, string message, string? snapshotPath) =>
        new(result.CompletedAt == default ? run.CompletedAt : result.CompletedAt, kind, run.Id, run.Account.Id,
            run.ActualGameBuild.Version, result.Chore.Id, result.Chore.Name, message, snapshotPath);
}

/// <summary>What kind of error a <see cref="CollectedError"/> is.</summary>
public enum CollectedErrorKind
{
    /// <summary>A Chore failed.</summary>
    Failed,

    /// <summary>A Chore failed, and the game build differs from the one targeted.</summary>
    BrokenByGameUpdate,

    /// <summary>A Chore succeeded, but something inside it went wrong (see <see cref="ChoreProblems"/>).</summary>
    Problem,

    /// <summary>The Run itself broke off with an unexpected error.</summary>
    RunError,

    /// <summary>The Run broke off because its Instance closed, froze or could not act (see RunStatus.Aborted).</summary>
    Aborted
}
