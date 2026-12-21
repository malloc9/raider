using BepInEx.Logging;
using static Raider.Plugin.Game.Il2CppReflection;

namespace Raider.Plugin.Game;

/// <summary>
/// Issues Raid's own server commands (the game's <c>*Cmd</c> types), the same ones its UI issues.
/// <para>
/// A command is created and started on the main thread (<c>new XCmd(args).IfOk(..).IfError(..).Execute()</c>);
/// the game sends it to its server and calls back on the main thread when the server answers.
/// </para>
/// </summary>
internal static class GameCommands
{
    /// <summary>The longest one command waits for the game server's answer.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Runs one command and waits for the server's answer, all within <paramref name="timeLimit"/>.
    /// </summary>
    /// <param name="commandTypeName">Full name of the game's command type.</param>
    /// <param name="args">Constructor arguments.</param>
    /// <param name="timeLimit">
    /// The most this call may take, waiting for the main thread and for the answer together. A command that was
    /// started but not answered in time is reported as unconfirmed, not failed: the game may still apply it.
    /// </param>
    /// <param name="precheck">
    /// Runs on the main thread right before the command is created; returning a reason skips the command.
    /// Used to re-check conditions (such as a zero price) against the game's state at that instant.
    /// </param>
    public static async Task<CommandResult> RunAsync(
        string commandTypeName,
        object?[] args,
        TimeSpan timeLimit,
        Func<string?>? precheck = null)
    {
        var log = RaiderPlugin.Log;
        var shortName = commandTypeName[(commandTypeName.LastIndexOf('.') + 1)..];
        var description = $"{shortName}({string.Join(", ", args.Select(LogText.Value))})";
        var answer = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = DateTime.UtcNow;

        CommandResult? notStarted;
        object? sent = null;
        try
        {
            notStarted = await MainThread.RunAsync(() =>
            {
                var skipReason = precheck?.Invoke();
                if (skipReason != null)
                {
                    return CommandResult.Skipped(skipReason);
                }

                var type = GameAccess.FindGameType(commandTypeName)
                    ?? throw new GameMemberMissingException($"command type {commandTypeName}");
                var command = New(type, args);
                Call(command, "IfOk", ToIl2CppAction(() => answer.TrySetResult(CommandResult.Ok())));
                // The callback has no reason; the command's server response is read for it below
                Call(command, "IfError", ToIl2CppAction(() =>
                    answer.TrySetResult(CommandResult.Rejected($"the game server rejected {shortName}"))));
                sent = command;
                Call(command, "IfCancelled", ToIl2CppAction(() =>
                    answer.TrySetResult(CommandResult.Failed($"the game cancelled {shortName}"))));
                Call(command, "Execute");
                return null;
            }, Min(MainThread.DefaultTimeout, timeLimit));
        }
        catch (Exception ex)
        {
            // The game's own validation throws here, e.g. "prize already received". A main-thread timeout lands here
            // too; MainThread guarantees such work never runs, so "did not start" is true.
            log.LogWarning($"{description} did not start: {ex.Message}");
            return CommandResult.Failed($"{shortName} did not start: {ex.Message}");
        }

        if (notStarted != null)
        {
            return notStarted;
        }

        var answerWait = Min(AnswerTimeout, timeLimit - (DateTime.UtcNow - started));
        var finished = await Task.WhenAny(answer.Task, Task.Delay(answerWait > TimeSpan.Zero ? answerWait : TimeSpan.Zero));
        if (finished != answer.Task)
        {
            log.LogWarning($"{description} was sent but got no answer in {answerWait.TotalSeconds:0} s; it may still go through");
            // Log the answer if it comes later, so the plugin log says what really happened
            _ = answer.Task.ContinueWith(late => log.LogInfo(
                $"{description} answered late: {(late.Result.Succeeded ? "ok" : late.Result.Error)}"),
                TaskContinuationOptions.OnlyOnRanToCompletion);
            return CommandResult.Unconfirmed(
                $"{shortName} was sent, but the game server did not answer in time; it may still have gone through");
        }

        var result = await answer.Task;
        if (!result.Succeeded && sent != null)
        {
            // Raid shows the reason in its own message box a moment later, and the response may carry an error code
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            var reason = await MainThread.RunAsync(() => Reason(sent));
            if (reason != null)
            {
                result = result with { Error = $"{result.Error} ({reason})" };
            }
        }

        log.Log(result.Succeeded ? LogLevel.Info : LogLevel.Warning,
            $"{description}: {(result.Succeeded ? "ok" : result.Error)}");
        return result;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>The game's exception, as "Type: message" (its error code is usually in either).</summary>
    /// <summary>
    /// Why the game rejected a command, as far as it says (main thread): error fields of the command's server
    /// response, and the text of the message box Raid shows for it (left open for the player). Null when neither says.
    /// </summary>
    private static string? Reason(object command)
    {
        var parts = new List<string>();
        try
        {
            var real = AsRealType(command);
            if (Get(real, "Response") is { } response)
            {
                foreach (var property in response.GetType().GetProperties())
                {
                    if (property.GetIndexParameters().Length == 0
                        && (property.Name.Contains("Error") || property.Name.Contains("Code") || property.Name.Contains("Message"))
                        && property.GetValue(response) is { } value)
                    {
                        parts.Add($"{property.Name}={value}");
                    }
                }
            }

            if (Get(real, "ErrorSource") is { } source)
            {
                parts.Add($"ErrorSource={source}");
            }
        }
        catch (Exception ex)
        {
            parts.Add($"response unreadable: {ex.GetBaseException().Message}");
        }

        try
        {
            if (Screens.Find(Screens.Active(), Screens.MessageBoxType) is { } box)
            {
                var title = Screens.Value(box, "_titleText")?.ToString();
                var message = Screens.Value(box, "_mainMessage")?.ToString();
                parts.Add($"Raid says: {string.Join(": ", new[] { title, message }.Where(t => !string.IsNullOrWhiteSpace(t)))}");
            }
        }
        catch (Exception ex)
        {
            parts.Add($"message box unreadable: {ex.GetBaseException().Message}");
        }

        return parts.Count == 0 ? null : string.Join("; ", parts);
    }
}

/// <summary>What happened to one game command.</summary>
internal enum CommandStatus
{
    /// <summary>The game server accepted it.</summary>
    Ok,

    /// <summary>It did not run, or the game server refused it.</summary>
    Failed,

    /// <summary>Its precheck said not to run it.</summary>
    Skipped,

    /// <summary>It was sent, but no answer came in time: the game may or may not have applied it.</summary>
    Unconfirmed
}

/// <summary>What happened to one game command, and why when it was not ok.</summary>
/// <param name="ByServer">The game server answered with an error (a <see cref="CommandStatus.Failed"/> command that did
/// reach it), as opposed to a command that never started or that the game cancelled.</param>
internal sealed record CommandResult(CommandStatus Status, string? Error, bool ByServer = false)
{
    public bool Succeeded => Status == CommandStatus.Ok;

    public static CommandResult Ok() => new(CommandStatus.Ok, null);
    public static CommandResult Failed(string error) => new(CommandStatus.Failed, error);
    public static CommandResult Rejected(string error) => new(CommandStatus.Failed, error, ByServer: true);
    public static CommandResult Skipped(string reason) => new(CommandStatus.Skipped, reason);
    public static CommandResult Unconfirmed(string reason) => new(CommandStatus.Unconfirmed, reason);
}
