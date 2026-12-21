namespace Raider.Plugin.Chores;

/// <summary>
/// A Tag Team Arena fight's result per round. Read from two places, as either may not be there to read: the summary
/// after the fight (every round, but the rewards dialog can cover it and close it with itself), and the screen
/// between rounds during the fight (every round but the last; none in a quick battle).
/// </summary>
internal static class TagTeamRounds
{
    /// <summary>A round's result as the game numbers it (<c>BattleResultType</c>).</summary>
    public static string ResultName(int battleResultType) => battleResultType switch
    {
        1 => "Victory",
        2 => "Defeat",
        3 => "Draw",
        var other => $"Unknown({other})"
    };

    /// <summary>
    /// The rounds in order: the summary's when it showed any (it has them all), else those seen between rounds. Rounds
    /// are keyed by the game's own round number, in whatever base it counts from.
    /// </summary>
    public static List<string> Combine(IReadOnlyDictionary<int, string> fromSummary, IReadOnlyDictionary<int, string> betweenRounds) =>
        (fromSummary.Count > 0 ? fromSummary : betweenRounds)
            .OrderBy(round => round.Key)
            .Select(round => round.Value)
            .ToList();
}
