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

    /// <summary>✓ done, – nothing to do (with the plugin's reason), or ✗ failed.</summary>
    public static string Describe(ChoreResult result)
    {
        if (result.IsFailure)
            return $"✗ {result.Chore.Name}: {result.ErrorMessage}";

        var outcome = ReadString(result.Data, "outcome");
        var reason = ReadString(result.Data, "reason");
        return outcome == "NothingToDo"
            ? $"– {result.Chore.Name}: nothing to do{(reason != null ? $" ({reason})" : "")}"
            : $"✓ {result.Chore.Name}: done";
    }

    private static string? ReadString(object? data, string name) =>
        data is JsonElement { ValueKind: JsonValueKind.Object } json
        && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
