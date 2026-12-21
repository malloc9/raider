namespace Raider.Plugin.Chores;

/// <summary>
/// The Tag Team Arena team selection screen's two sides, as their team powers (ours, then the opponent's, in team order).
/// The screen fills its teams as it loads: read right after it opens, ours can still show 0 power (seen in Dec 2026
/// on a Run a minute after Raid started, which stopped Tag Team Arena on a weak opponent), so it is read again until
/// <see cref="NotReady"/> says yes or the wait is over.
/// </summary>
internal static class TagTeamTeams
{
    public const int Count = 3;

    /// <summary>Null when both sides show their 3 teams and each of ours has power; else what is not there yet.</summary>
    public static string? NotReady(IReadOnlyList<int> ours, IReadOnlyList<int> theirs)
    {
        if (ours.Count != Count || theirs.Count != Count)
        {
            return $"expected {Count} teams a side, saw {ours.Count} and {theirs.Count}";
        }

        return ours.Any(power => power <= 0)
            ? $"not all {Count} of your teams are filled (team powers {string.Join(", ", ours)}; pick your Tag Team Arena teams in Raid once)"
            : null;
    }

    /// <summary>How many of our teams have more power than the enemy team they face.</summary>
    public static int Stronger(IReadOnlyList<int> ours, IReadOnlyList<int> theirs) =>
        Enumerable.Range(0, Math.Min(ours.Count, theirs.Count)).Count(i => ours[i] > theirs[i]);
}
