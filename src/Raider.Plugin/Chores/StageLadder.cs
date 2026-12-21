namespace Raider.Plugin.Chores;

/// <summary>
/// The stages a key-spending Chore climbs down when it loses: each place's (such as each Crypt's) best beaten stage
/// first, then the next lower beaten stages of the same place, at most <c>maxDrops</c> of them. Losing on a stage that
/// has a lower one moves the Chore down instead of spending more keys on a fight it may keep losing.
/// </summary>
internal static class StageLadder
{
    /// <summary>
    /// The top stage of each place, highest rank first; each linked (by <paramref name="withEasier"/>) to the next
    /// lower beaten stage of its place, down to <paramref name="maxDrops"/> stages below the top.
    /// </summary>
    public static List<T> Build<T>(
        IEnumerable<T> beaten, Func<T, int> place, Func<T, int> rank, Func<T, T?, T> withEasier, int maxDrops)
        where T : class
    {
        return beaten
            .GroupBy(place)
            .Select(group =>
            {
                var ladder = group.OrderByDescending(rank).Take(maxDrops + 1).ToList();
                T? easier = null;
                for (var i = ladder.Count - 1; i >= 0; i--)
                {
                    easier = withEasier(ladder[i], easier);
                }

                return easier!;
            })
            .OrderByDescending(rank)
            .ToList();
    }

    /// <summary>
    /// How many lost fights end a stage: one when there is an easier stage to drop to, else <paramref name="maxDefeats"/>.
    /// </summary>
    public static int DefeatsAllowed(bool hasEasier, int maxDefeats) => hasEasier ? 1 : maxDefeats;
}
