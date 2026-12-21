namespace Raider.Plugin.Chores;

/// <summary>
/// The Classic Arena weekly league rewards to claim. The game keeps them per league
/// (<c>UserArenaData.WeeklyRewardsByLeagueId</c>), and <c>ClaimLastLeagueRewardCmd(id)</c> takes the last one waiting
/// for one league. <c>IsWeeklyRewardAvailable()</c> says yes when any league has one, so claiming for
/// <c>LastWeeklyRewardLeagueId</c> alone was refused by the server whenever that league had none left (seen every day
/// on 12.0). Each league is claimed as many times as the game counts rewards for it (<c>RewardsCount(id)</c>).
/// </summary>
internal static class LeagueRewardPlan
{
    /// <summary>
    /// One claim per waiting reward, as (league, which of its rewards, counted from 1): the highest league first, a
    /// league's rewards one after another. Leagues with none waiting are left out.
    /// </summary>
    public static List<(T League, int Nth)> Claims<T>(IEnumerable<(T League, int Waiting, int Rank)> leagues) =>
        leagues
            .Where(l => l.Waiting > 0)
            .OrderByDescending(l => l.Rank)
            .SelectMany(l => Enumerable.Range(1, l.Waiting).Select(n => (l.League, n)))
            .ToList();
}
