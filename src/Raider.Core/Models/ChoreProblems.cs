namespace Raider.Core.Models;

using System.Text.Json;

/// <summary>
/// What went wrong inside a Chore that still succeeded: some of its commands failed or were not confirmed by the game
/// server, some were left for the next Run, or a reward source could not be read. Read from the plugin's result data
/// (<c>failed</c>, <c>unconfirmed</c>, <c>refused</c>, <c>notAttempted</c>, <c>details.sources</c> with status "unreadable").
/// A skipped command (its reward was gone by the time it was rechecked) is no problem and is not listed.
/// </summary>
public static class ChoreProblems
{
    /// <summary>One line per problem, most serious first; empty when the Chore had none (or failed outright).</summary>
    public static IReadOnlyList<string> Of(ChoreResult result)
    {
        if (result.IsFailure || ToJson(result.Data) is not { ValueKind: JsonValueKind.Object } data)
        {
            return Array.Empty<string>();
        }

        var problems = new List<string>();
        problems.AddRange(Items(data, "failed").Select(item => $"failed: {Reason(item)}"));
        problems.AddRange(Items(data, "unconfirmed").Select(item => $"not confirmed: {Reason(item)}"));
        problems.AddRange(Items(data, "refused").Select(item => $"refused by the game server: {Reason(item)}"));

        if (data.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            problems.AddRange(Items(details, "sources")
                .Where(source => Text(source, "status") == "unreadable")
                .Select(source => $"could not read {Text(source, "source") ?? "a source"}: {Text(source, "reason") ?? "unknown reason"}"));
        }

        if (data.TryGetProperty("notAttempted", out var notAttempted)
            && notAttempted.ValueKind == JsonValueKind.Number
            && notAttempted.GetInt32() is var left and > 0)
        {
            problems.Add($"{left} left for the next Run (out of time)");
        }

        return problems;
    }

    private static JsonElement? ToJson(object? data) => data switch
    {
        null => null,
        JsonElement json => json,
        _ => JsonSerializer.SerializeToElement(data)
    };

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static string Reason(JsonElement item) => Text(item, "reason") ?? "no reason given";

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
