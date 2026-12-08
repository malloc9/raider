namespace Raider.Core.Models;

using System.Text.Json;

/// <summary>
/// How much of each resource (energy, silver, gems, keys ...) a Run spent and gained: the difference between the
/// amounts the plugin reports in its game state at the Run's start and at its end. Pure, so it is unit-tested.
/// </summary>
public static class ResourceChanges
{
    /// <summary>
    /// The resources in a game-state JSON (its <c>resources</c> object: resource name → amount), or null when it has
    /// none or can't be read.
    /// </summary>
    public static IReadOnlyDictionary<string, double>? Read(string? gameStateJson)
    {
        if (string.IsNullOrWhiteSpace(gameStateJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(gameStateJson);
            if (!document.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Object)
                return null;

            var amounts = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var resource in resources.EnumerateObject())
            {
                if (resource.Value.ValueKind == JsonValueKind.Number)
                    amounts[resource.Name] = resource.Value.GetDouble();
            }

            return amounts;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Each resource whose amount changed, by how much (negative: spent; positive: gained), or null when either side
    /// is unknown. A resource missing on one side counts as 0 there.
    /// </summary>
    public static IReadOnlyDictionary<string, double>? Between(
        IReadOnlyDictionary<string, double>? before, IReadOnlyDictionary<string, double>? after)
    {
        if (before == null || after == null)
            return null;

        var changes = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var name in before.Keys.Union(after.Keys))
        {
            var change = after.GetValueOrDefault(name) - before.GetValueOrDefault(name);
            // Amounts are doubles in the game; ignore rounding noise
            if (Math.Abs(change) >= 0.5)
                changes[name] = Math.Round(change);
        }

        return changes;
    }
}
