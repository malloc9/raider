namespace Raider.Plugin.Chores;

using static Raider.Plugin.Chores.ClaimChore;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Claim Arena rewards: takes the rewards Classic Arena and Live Arena keep waiting for the player: the weekly Classic
/// Arena league reward, and Live Arena's daily quest, regular quest, daily wins, milestone, season milestone and
/// season top rewards. No battle is fought: Live Arena is real-time and is left to the player.
/// <para>
/// Game side:
/// <list type="bullet">
/// <item>Classic Arena: <c>UserWrapper.Arena</c>; <c>IsWeeklyRewardAvailable()</c>, and the rewards waiting per league
/// in <c>ArenaData.WeeklyRewardsByLeagueId</c>; <c>ClaimLastLeagueRewardCmd(leagueId)</c> takes the last one waiting
/// for a league, so each league is claimed once per reward waiting (see <see cref="LeagueRewardPlan"/>).</item>
/// <item>Live Arena: <c>UserWrapper.LiveArena</c>, only when <c>Enabled</c>. <c>DailyRewardIsAvailable()</c> →
/// <c>CollectLiveArenaDailyQuestRewardCmd()</c>; <c>RegularRewardAvailable()</c> →
/// <c>CollectLiveArenaRegularQuestRewardCmd()</c>; each <c>DailyWinsRewards</c> win count the game's own
/// <c>AssertDailyWinsRewardAvailable(winCount)</c> allows → <c>CollectLiveArenaDailyWinsRewardCmd(winCount)</c>;
/// each step of <c>CurrentGeneralMilestoneRewards()</c> with <c>MilestoneGeneralRewardAvailable(step)</c> →
/// <c>CollectLiveArenaMilestoneRewardCmd(step)</c>; each step of <c>CurrentSeasonsMilestoneRewards()</c> with
/// <c>MilestoneSeasonRewardAvailable(step)</c> → <c>CollectLiveArenaSeasonMilestoneRewardCmd(step)</c>;
/// <c>SeasonTopRewardAvailable()</c> → <c>CollectLiveArenaSeasonTopRewardCmd()</c>.</item>
/// </list>
/// Each kind is its own source, so one the game changed does not keep the others from being claimed.
/// </para>
/// </summary>
internal sealed class ClaimArenaRewardsChoreHandler : IChoreHandler
{
    private const string LeagueCommand = "Client.Model.Gameplay.Arena.Commands.ClaimLastLeagueRewardCmd";
    private const string LiveArenaCommands = "Client.Model.Gameplay.LiveArena.Commands.";

    private static readonly ClaimSource[] Sources =
    {
        new("Classic Arena league", ClassicArenaLeague),
        new("Live Arena daily quest", LiveArena(user => Single(user, "DailyRewardIsAvailable", "CollectLiveArenaDailyQuestRewardCmd", "daily quest"))),
        new("Live Arena regular quest", LiveArena(user => Single(user, "RegularRewardAvailable", "CollectLiveArenaRegularQuestRewardCmd", "regular quest"))),
        new("Live Arena daily wins", LiveArena(DailyWins)),
        new("Live Arena milestones", LiveArena(user => Milestones(user, la => Call(la, "CurrentGeneralMilestoneRewards"), "MilestoneGeneralRewardAvailable", "CollectLiveArenaMilestoneRewardCmd"))),
        new("Live Arena season milestones", LiveArena(SeasonMilestones)),
        new("Live Arena season top", LiveArena(user => Single(user, "SeasonTopRewardAvailable", "CollectLiveArenaSeasonTopRewardCmd", "season top reward"))),
    };

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ClaimChore.ExecuteAsync("Claim Arena rewards", parameters, Sources);

    private static SourceFinding ClassicArenaLeague(object user)
    {
        if (!LeagueRewardReady(user))
        {
            return SourceFinding.Nothing("NoLeagueReward");
        }

        var leagues = WaitingByLeague(user)
            .Select(l => (League: l.League, Waiting: l.Waiting, Rank: Convert.ToInt32(l.League)));
        var claims = LeagueRewardPlan.Claims(leagues);
        if (claims.Count == 0)
        {
            // The game shows a reward, but no league holds one to take: claiming would only be refused
            return SourceFinding.Nothing("NoLeagueRewardWaiting");
        }

        return SourceFinding.Ready(claims.Select(c => new Claim(LeagueCommand, new[] { c.League },
            new { league = c.League.ToString(), reward = c.Nth },
            Recheck(u => Waiting(u, c.League) > 0, $"no {c.League} league reward is waiting any more"),
            LeagueRejection)));
    }

    /// <summary>The rewards waiting per league (<c>ArenaData.WeeklyRewardsByLeagueId</c>), copied out first.</summary>
    private static List<(object League, int Waiting)> WaitingByLeague(object user) =>
        Items(Get(GetRequired(GetRequired(user, "Arena"), "ArenaData"), "WeeklyRewardsByLeagueId"))
            .Select(entry => (League: Get(entry, "Key"), Waiting: Items(Get(entry, "Value")).Count()))
            .Where(l => l.League != null)
            .Select(l => (l.League!, l.Waiting))
            .ToList();

    private static int Waiting(object user, object league) =>
        WaitingByLeague(user).Where(l => Equals(l.League, league)).Sum(l => l.Waiting);

    /// <summary>
    /// A refusal is reported but does not fail the Chore. Claiming for <c>LastWeeklyRewardLeagueId</c> alone was refused
    /// every day on 12.0 (Dec 2026); claims now go to the leagues that hold a reward, so a refusal is unexpected.
    /// </summary>
    private const string LeagueRejection =
        "the server refused a league reward the game shows as waiting (claim it in Raid to check)";

    private static bool LeagueRewardReady(object user) => Ask(GetRequired(user, "Arena"), "IsWeeklyRewardAvailable");

    /// <summary>A Live Arena source: nothing while Live Arena is locked or off for the player.</summary>
    private static Func<object, SourceFinding> LiveArena(Func<object, SourceFinding> find) => user =>
        Flag(GetRequired(user, "LiveArena"), "Enabled") ? find(user) : SourceFinding.Nothing("LiveArenaLocked");

    /// <summary>A reward Live Arena has one of: ready when <paramref name="isReady"/> says so.</summary>
    private static SourceFinding Single(object user, string isReady, string command, string what)
    {
        bool Ready(object u) => Ask(GetRequired(u, "LiveArena"), isReady);
        return Ready(user)
            ? SourceFinding.Ready(new[]
            {
                new Claim(LiveArenaCommands + command, Array.Empty<object?>(), new { reward = what },
                    Recheck(Ready, $"the Live Arena {what} is no longer waiting"))
            })
            : SourceFinding.Nothing("NotReady");
    }

    private static SourceFinding DailyWins(object user)
    {
        var liveArena = GetRequired(user, "LiveArena");
        if (!Ask(liveArena, "DailyWinsRewardAvailable"))
        {
            return SourceFinding.Nothing("NotReady");
        }

        bool Ready(object u, int wins) =>
            GameAllows(() => Call(GetRequired(u, "LiveArena"), "AssertDailyWinsRewardAvailable", wins));

        var claims = Keys(Get(liveArena, "DailyWinsRewards"))
            .Select(Convert.ToInt32)
            .Distinct()
            .OrderBy(wins => wins)
            .Where(wins => Ready(user, wins))
            .Select(wins => new Claim(LiveArenaCommands + "CollectLiveArenaDailyWinsRewardCmd", new object?[] { wins },
                new { reward = "daily wins", wins },
                Recheck(u => Ready(u, wins), $"the {wins}-win reward is no longer waiting")));
        return SourceFinding.Ready(claims);
    }

    /// <summary>Milestone rewards: every step of <paramref name="steps"/> that <paramref name="isReady"/> allows.</summary>
    /// <summary>
    /// The season milestones the player has earned, from the plain season data: the game's own
    /// CurrentSeasonsMilestoneRewards() throws "Collection was modified" when walked from outside its UI (seen live
    /// on 11.95).
    /// </summary>
    private static SourceFinding SeasonMilestones(object user) =>
        // No season data at all: the player has not taken part in a Live Arena season (seen live on 11.95)
        Get(GetRequired(user, "LiveArena"), "SeasonsRewardData") is null
            ? SourceFinding.Nothing("NoSeasonRewards")
            : Milestones(user, liveArena => Get(GetRequired(liveArena, "SeasonsRewardData"), "EarnedMilestoneRewards"),
                "MilestoneSeasonRewardAvailable", "CollectLiveArenaSeasonMilestoneRewardCmd");

    private static SourceFinding Milestones(object user, Func<object, object?> steps, string isReady, string command)
    {
        bool Ready(object u, int step) => Ask(GetRequired(u, "LiveArena"), isReady, step);

        var claims = Keys(steps(GetRequired(user, "LiveArena")))
            .Select(Convert.ToInt32)
            .Distinct()
            .OrderBy(step => step)
            .Where(step => Ready(user, step))
            .Select(step => new Claim(LiveArenaCommands + command, new object?[] { step }, new { reward = "milestone", step },
                Recheck(u => Ready(u, step), $"milestone {step} is no longer waiting")));
        return SourceFinding.Ready(claims);
    }
}
