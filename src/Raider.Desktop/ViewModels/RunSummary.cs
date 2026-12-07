namespace Raider.Desktop.ViewModels;

using System.Text.Json;
using Raider.Core.Models;

/// <summary>Turns a Run into lines a player can read: one per Chore.</summary>
internal static class RunSummary
{
    public static string Describe(Run run) =>
        string.Join(Environment.NewLine, run.Status == RunStatus.Stopped
            ? run.Results.Select(Describe).Append($"■ {run.StatusMessage ?? "Stopped"} (stopped by you)")
            : run.Results.Select(Describe));

    /// <summary>The Chore a Run is on, while it runs: "▶ Play Faction Wars (12 of 18)".</summary>
    public static string Running(RunProgress progress) =>
        $"▶ {progress.Chore.Name} ({progress.Number} of {progress.Count})";

    /// <summary>Problems listed on a Chore's line before the rest are counted.</summary>
    private const int MaxProblemsShown = 3;

    /// <summary>✓ done, ⚠ done with problems (some claims failed, a source unreadable), – nothing to do (with the
    /// plugin's reason), or ✗ failed.</summary>
    public static string Describe(ChoreResult result)
    {
        if (result.IsFailure)
            return $"✗ {result.Chore.Name}: {result.ErrorMessage}";

        var outcome = ReadString(result.Data, "outcome");
        var reason = ReadString(result.Data, "reason");
        if (outcome == "NothingToDo")
            return $"– {result.Chore.Name}: nothing to do{(reason != null ? $" ({reason})" : "")}";

        var problems = ChoreProblems.Of(result);
        if (problems.Count == 0)
            return $"✓ {result.Chore.Name}: done";

        // Part of it went wrong: shown, not hidden behind "done"; the plugin log has the rest
        var shown = string.Join("; ", problems.Take(MaxProblemsShown));
        var more = problems.Count > MaxProblemsShown ? $"; and {problems.Count - MaxProblemsShown} more" : "";
        return $"⚠ {result.Chore.Name}: done, with {problems.Count} problem{(problems.Count == 1 ? "" : "s")}: {shown}{more}";
    }

    private static string? ReadString(object? data, string name) =>
        data is JsonElement { ValueKind: JsonValueKind.Object } json
        && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
