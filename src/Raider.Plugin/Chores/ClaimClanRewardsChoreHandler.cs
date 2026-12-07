namespace Raider.Plugin.Chores;

using static Raider.Plugin.Chores.ClaimChore;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Claim Clan rewards: takes what the Clan keeps waiting for the player besides its bosses' chests (Collect Clan boss
/// rewards takes those): the Clan activity reward, the player's completed Clan quests, and the Hydra and Chimera
/// competition milestone rewards.
/// <para>
/// Game side (the game calls a Clan an Alliance), all under <c>UserWrapper.Alliance</c>, only when
/// <c>HasAlliance</c>:
/// <list type="bullet">
/// <item>Activity: <c>Activity.RewardAvailable</c> → <c>CollectAllianceActivityRewardCmd(Activity.Alliance.Id,
/// Alliance.Revision)</c>.</item>
/// <item>Clan quests: each of <c>Quests.Quests</c> (by <c>PrototypeId</c>) that <c>Quests.IsQuestOwnedByUser(id)</c>
/// and that the game's own <c>Quests.AssertCompleted(id)</c> allows, unless its <c>UserQuestState(id)</c> says the
/// prize was given → <c>CompleteAllianceQuestCmd(id)</c>.</item>
/// <item>Hydra / Chimera competition: <c>Hydras.Competition</c> / <c>Chimeras.Competition</c>, when
/// <c>CompetitionEnabled()</c>; each milestone of <c>StaticData.MilestoneRewardByPoints</c> (by points) not yet taken
/// (<c>IsHydraCompetitionRewardTaken(points)</c> / <c>IsChimeraCompetitionRewardTaken(points)</c>) that the game's
/// <c>AssertMilestoneRewardAvailable(points)</c> allows → <c>TakeHydraCompetitionMilestoneRewardCmd(points)</c> /
/// <c>TakeChimeraCompetitionMilestoneRewardCmd(points)</c>.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class ClaimClanRewardsChoreHandler : IChoreHandler
{
    private const string Commands = "Client.Model.Gameplay.Alliance.Commands.";

    private static readonly ClaimSource[] Sources =
    {
        new("Clan activity", InClan(Activity)),
        new("Clan quests", InClan(ClanQuests)),
        new("Hydra competition", InClan(user => Competition(user, "Hydras", "IsHydraCompetitionRewardTaken",
            Commands + "HydraCompetition.TakeHydraCompetitionMilestoneRewardCmd", "Hydra"))),
        new("Chimera competition", InClan(user => Competition(user, "Chimeras", "IsChimeraCompetitionRewardTaken",
            Commands + "ChimeraCompetition.TakeChimeraCompetitionMilestoneRewardCmd", "Chimera"))),
    };

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ClaimChore.ExecuteAsync("Claim Clan rewards", parameters, Sources);

    private static Func<object, SourceFinding> InClan(Func<object, SourceFinding> find) => user =>
        Flag(GetRequired(user, "Alliance"), "HasAlliance") ? find(user) : SourceFinding.Nothing("NotInClan");

    private static SourceFinding Activity(object user)
    {
        if (!ActivityReady(user))
        {
            return SourceFinding.Nothing("NotReady");
        }

        var alliance = GetRequired(user, "Alliance");
        var allianceId = Convert.ToInt64(Get(GetRequired(GetRequired(alliance, "Activity"), "Alliance"), "Id"));
        var revision = Convert.ToInt64(Get(alliance, "Revision"));
        return SourceFinding.Ready(new[]
        {
            new Claim(Commands + "CollectAllianceActivityRewardCmd", new object?[] { allianceId, revision },
                new { reward = "activity" },
                Recheck(ActivityReady, "the Clan activity reward is no longer waiting"))
        });
    }

    private static bool ActivityReady(object user) =>
        Flag(GetRequired(GetRequired(user, "Alliance"), "Activity"), "RewardAvailable");

    private static SourceFinding ClanQuests(object user)
    {
        var quests = GetRequired(GetRequired(user, "Alliance"), "Quests");
        var claims = Items(Get(quests, "Quests"))
            .Select(quest => Convert.ToInt32(Get(quest, "PrototypeId")))
            .ToList()
            .Distinct()
            .Where(id => QuestReady(user, id))
            .Select(id => new Claim(Commands + "CompleteAllianceQuestCmd", new object?[] { id }, new { reward = "quest", questId = id },
                Recheck(u => QuestReady(u, id), $"Clan quest {id} is no longer waiting")));
        return SourceFinding.Ready(claims);
    }

    private static bool QuestReady(object user, int id)
    {
        var quests = GetRequired(GetRequired(user, "Alliance"), "Quests");
        if (!Ask(quests, "IsQuestOwnedByUser", id) || !GameAllows(() => Call(quests, "AssertCompleted", id)))
        {
            return false;
        }

        return Call(quests, "UserQuestState", id) is not { } state || !Flag(state, "PrizeGiven");
    }

    private static SourceFinding Competition(object user, string enemy, string isTaken, string command, string name)
    {
        var competition = CompetitionOf(user, enemy);
        if (!Ask(competition, "CompetitionEnabled"))
        {
            return SourceFinding.Nothing($"No{name}Competition");
        }

        var staticData = StaticGet(competition, "StaticData")
            ?? throw new GameStateException($"{name} competition has no StaticData");
        var claims = Keys(Get(staticData, "MilestoneRewardByPoints"))
            .Select(Convert.ToInt64)
            .Distinct()
            .OrderBy(points => points)
            .Where(points => MilestoneReady(user, enemy, isTaken, points))
            .Select(points => new Claim(command, new object?[] { points }, new { reward = $"{name} milestone", points },
                Recheck(u => MilestoneReady(u, enemy, isTaken, points), $"the {name} {points}-point milestone is no longer waiting")));
        return SourceFinding.Ready(claims);
    }

    private static object CompetitionOf(object user, string enemy) =>
        GetRequired(GetRequired(GetRequired(user, "Alliance"), enemy), "Competition");

    private static bool MilestoneReady(object user, string enemy, string isTaken, long points)
    {
        var competition = CompetitionOf(user, enemy);
        return !Ask(competition, isTaken, points)
               && GameAllows(() => Call(competition, "AssertMilestoneRewardAvailable", points));
    }
}
