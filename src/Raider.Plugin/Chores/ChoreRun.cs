namespace Raider.Plugin.Chores;

using System.Text.Json;
using BepInEx.Logging;
using Raider.Plugin;
using Raider.Plugin.Game;

/// <summary>
/// One game command a Chore plans to issue, with what it is for (reported back to Raider).
/// <see cref="KnownRejection"/>, when set, says the game server is known to refuse this command at times though the
/// game shows it ready: a refusal is then reported as a problem (<c>refused</c>) and does not fail the Chore.
/// </summary>
internal sealed record PlannedCommand(
    string CommandType,
    object?[] Args,
    object Item,
    Func<string?>? Precheck = null,
    int Gems = 0,
    string? KnownRejection = null);

/// <summary>
/// The shared shape of every Chore: read the player's state on the main thread, plan the game's own commands, then
/// issue them one at a time and report what happened.
/// <para>
/// Outcome contract (read by Raider's PluginGamePort): <c>Success</c> true with data.outcome "Success" or
/// "NothingToDo"; <c>Success</c> false with an error message when nothing planned could be done, or when nothing
/// was confirmed done (commands the server did not answer in time are listed as <c>unconfirmed</c>: the game may
/// still have applied them).
/// Passing <c>{"dryRun": true}</c> as a parameter returns the plan without issuing any command.
/// </para>
/// </summary>
internal static class ChoreRun
{
    /// <summary>
    /// The whole Chore, planning included, ends within this, so Raider's 60 s request timeout (PluginGamePort) is
    /// not hit; the rest is left for answering the request.
    /// </summary>
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(55);

    /// <summary>No command is started with less time than this left before the deadline.</summary>
    private static readonly TimeSpan MinimumCommandTime = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs a Chore: <paramref name="plan"/> runs on the main thread against the player's UserWrapper and returns
    /// the commands to issue, or a reason there is nothing to do.
    /// </summary>
    public static async Task<ChoreHandlerResult> ExecuteAsync(
        string choreName,
        Dictionary<string, object>? parameters,
        Func<object, ChorePlan> plan)
    {
        var log = RaiderPlugin.Log;
        var deadline = DateTime.UtcNow + Deadline;
        try
        {
            log.LogInfo($"{choreName}: starting");
            if (!GameAccess.IsInGame())
            {
                return Fail(log, choreName, "No player is logged in to the game yet");
            }

            var chorePlan = await MainThread.RunAsync(() =>
            {
                var userWrapper = GameAccess.GetUserWrapper()
                    ?? throw new GameStateException("the game has no logged-in player state (AppModel._userWrapper)");
                return plan(userWrapper);
            });

            if (chorePlan.Error != null)
            {
                return Fail(log, choreName, chorePlan.Error, new { outcome = "Failed", details = chorePlan.Details });
            }

            if (chorePlan.Commands.Count == 0)
            {
                log.LogInfo($"{choreName}: nothing to do ({chorePlan.NothingToDoReason})");
                return new ChoreHandlerResult(true, null, new
                {
                    outcome = "NothingToDo",
                    reason = chorePlan.NothingToDoReason,
                    gemsCollected = 0,
                    details = chorePlan.Details
                });
            }

            if (IsDryRun(parameters))
            {
                log.LogInfo($"{choreName}: dry run, {chorePlan.Commands.Count} command(s) planned");
                return new ChoreHandlerResult(true, null, new
                {
                    outcome = "DryRun",
                    planned = chorePlan.Commands.Select(c => new { command = ShortName(c.CommandType), args = c.Args, item = c.Item }),
                    gemsCollected = 0,
                    details = chorePlan.Details
                });
            }

            var done = new List<PlannedCommand>();
            var failed = new List<Unfinished>();
            var skipped = new List<Unfinished>();
            var unconfirmed = new List<Unfinished>();
            var refused = new List<Unfinished>();
            var notAttempted = 0;
            foreach (var command in chorePlan.Commands)
            {
                var timeLeft = deadline - DateTime.UtcNow;
                if (timeLeft < MinimumCommandTime)
                {
                    notAttempted++;
                    continue;
                }

                var result = await GameCommands.RunAsync(command.CommandType, command.Args, timeLeft, command.Precheck);
                switch (result.Status)
                {
                    case CommandStatus.Ok:
                        done.Add(command);
                        break;
                    case CommandStatus.Skipped:
                        skipped.Add(new Unfinished(command.Item, result.Error));
                        break;
                    case CommandStatus.Unconfirmed:
                        unconfirmed.Add(new Unfinished(command.Item, result.Error));
                        break;
                    case CommandStatus.Failed when result.ByServer && command.KnownRejection != null:
                        refused.Add(new Unfinished(command.Item, $"{result.Error}; {command.KnownRejection}"));
                        break;
                    default:
                        failed.Add(new Unfinished(command.Item, result.Error));
                        break;
                }
            }

            log.LogInfo($"{choreName}: {done.Count} done, {failed.Count} failed, {unconfirmed.Count} unconfirmed, " +
                        $"{skipped.Count} skipped, {refused.Count} refused as known, {notAttempted} left for next time");

            if (done.Count == 0 && failed.Count > 0)
            {
                return Fail(log, choreName, $"Nothing could be done: {failed[0].Reason}", new { failed, unconfirmed, skipped });
            }

            if (done.Count == 0 && unconfirmed.Count > 0)
            {
                return Fail(log, choreName,
                    $"Nothing was confirmed done, but {unconfirmed.Count} command(s) may have gone through: {unconfirmed[0].Reason}",
                    new { unconfirmed, skipped });
            }

            if (done.Count == 0 && notAttempted > 0)
            {
                return Fail(log, choreName, $"Ran out of time before starting any of {notAttempted} command(s)");
            }

            if (done.Count == 0 && refused.Count > 0)
            {
                // Only commands the server is known to refuse: worth seeing, but not a failure every Run
                return new ChoreHandlerResult(true, null, new
                {
                    outcome = "Refused",
                    refused,
                    skipped,
                    gemsCollected = 0,
                    details = chorePlan.Details
                });
            }

            if (done.Count == 0)
            {
                return new ChoreHandlerResult(true, null, new
                {
                    outcome = "NothingToDo",
                    reason = "AllSkipped",
                    gemsCollected = 0,
                    skipped
                });
            }

            return new ChoreHandlerResult(true, null, new
            {
                outcome = "Success",
                done = done.Select(c => c.Item),
                failed,
                unconfirmed,
                skipped,
                refused,
                notAttempted,
                gemsCollected = done.Sum(c => c.Gems),
                // What the plan saw, such as a Claim Chore's unreadable sources, is kept when something was done too
                details = chorePlan.Details
            });
        }
        catch (Exception ex)
        {
            log.LogError($"{choreName} failed: {ex}");
            return new ChoreHandlerResult(false, $"{choreName} failed: {ex.GetBaseException().Message}");
        }
    }

    private static ChoreHandlerResult Fail(ManualLogSource log, string choreName, string error, object? data = null)
    {
        log.LogWarning($"{choreName}: {error}");
        return new ChoreHandlerResult(false, error, data);
    }

    private static bool IsDryRun(Dictionary<string, object>? parameters) =>
        parameters != null
        && parameters.TryGetValue("dryRun", out var value)
        && value switch
        {
            bool b => b,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            _ => false
        };

    private static string ShortName(string typeName) => typeName[(typeName.LastIndexOf('.') + 1)..];
}

/// <summary>A planned command that failed or was skipped, and why.</summary>
internal sealed record Unfinished(object Item, string? Reason);

/// <summary>
/// What a Chore found it should do. <see cref="Error"/> is set when the Chore found something wrong while planning
/// (reported as a failure, with <see cref="Details"/>, and no command is issued).
/// </summary>
internal sealed record ChorePlan(
    IReadOnlyList<PlannedCommand> Commands,
    string NothingToDoReason,
    object? Details = null,
    string? Error = null)
{
    public static ChorePlan Nothing(string reason, object? details = null) => new(Array.Empty<PlannedCommand>(), reason, details);

    public static ChorePlan Failed(string error, object? details = null) =>
        new(Array.Empty<PlannedCommand>(), "", details, error);
}
