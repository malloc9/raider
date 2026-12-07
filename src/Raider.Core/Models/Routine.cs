namespace Raider.Core.Models;

/// <summary>
/// The Chores configured for one Account. They always run in Run order (<see cref="RunOrder"/>): the order is fixed
/// by Raider, never by the order Chores were switched on or saved. Do Daily quests and Do Missions bring their own
/// steps (<see cref="DailyQuestSteps"/>, <see cref="MissionSteps"/>).
/// </summary>
public sealed record Routine(
    IReadOnlyList<Chore> Chores
)
{
    /// <summary>
    /// Every Chore the Routine shows, grouped and in Run order. The doing comes first; the Rewards group comes last, so Daily quests and
    /// quest rewards are claimed once everything that makes progress on them has run.
    /// </summary>
    public static IReadOnlyList<ChoreGroup> Groups { get; } = new[]
    {
        new ChoreGroup("Collect", new[]
        {
            new Chore("claim-playtime-rewards", "Claim playtime rewards", ChoreType.ClaimPlaytimeRewards),
            new Chore("claim-login-rewards", "Claim login rewards", ChoreType.ClaimLoginRewards),
            new Chore("claim-free-shop-offers", "Claim free Shop offers", ChoreType.ClaimFreeShopOffers),
            new Chore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine),
            new Chore("level-up-guardian-ring", "Level up Guardian Ring champions", ChoreType.LevelUpGuardianRing),
            new Chore("clan-check-in", "Clan check-in", ChoreType.ClanCheckIn),
            new Chore("collect-clan-boss-rewards", "Collect Clan boss rewards", ChoreType.CollectClanBossRewards),
        }),
        new ChoreGroup("Market and summons", new[]
        {
            new Chore("buy-market-shards", "Buy Market shards", ChoreType.BuyMarketShards),
            new Chore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons),
        }),
        // They take minutes and keep Raid busy on the battle screens
        new ChoreGroup("Battles", new[]
        {
            new Chore("play-classic-arena", "Play Classic Arena", ChoreType.PlayClassicArena),
            new Chore("play-tag-team-arena", "Play Tag Team Arena", ChoreType.PlayTagTeamArena),
            new Chore("fight-clan-boss", "Fight Clan Boss", ChoreType.FightClanBoss),
        }),
        // Spend the daily keys before they go to waste; battles too, but each on its own keys
        new ChoreGroup("Keys", new[]
        {
            new Chore("play-faction-wars", "Play Faction Wars", ChoreType.PlayFactionWars),
            new Chore("play-iron-twins-fortress", "Play Iron Twins Fortress", ChoreType.PlayIronTwinsFortress),
            new Chore("play-doom-tower", "Play Doom Tower", ChoreType.PlayDoomTower),
        }),
        // Last: everything above has made its progress on today's quests by now
        new ChoreGroup("Rewards", new[]
        {
            // After the battles and keys, whose progress these rewards count (Clan quests, competitions)
            new Chore("claim-arena-rewards", "Claim Arena rewards", ChoreType.ClaimArenaRewards),
            new Chore("claim-clan-rewards", "Claim Clan rewards", ChoreType.ClaimClanRewards),
            // Runs its DailyQuestSteps first, then claims today's Daily quests
            new Chore("do-daily-quests", "Do Daily quests", ChoreType.DoDailyQuests),
            // After Do Daily quests, whose steps spend energy on today's quests first; runs its MissionSteps first
            new Chore("do-missions", "Do Missions", ChoreType.DoMissions),
            new Chore("claim-quests", "Claim quests", ChoreType.ClaimQuests),
        }),
    };

    /// <summary>
    /// The steps of Do Daily quests: Chores that only work on today's Daily quests, each doing nothing when no open
    /// quest needs it. They are not switched on one by one; they run, in this order, right before Do Daily quests
    /// claims the quests, whenever Do Daily quests is in the Routine.
    /// </summary>
    public static IReadOnlyList<Chore> DailyQuestSteps { get; } = new[]
    {
        new Chore("buy-for-market-quest", "Buy for the Market quest", ChoreType.BuyForMarketQuest),
        new Chore("open-mystery-shards", "Open Mystery shards", ChoreType.OpenMysteryShards),
        new Chore("level-up-champions", "Level up champions", ChoreType.LevelUpChampions),
        new Chore("upgrade-artifacts", "Upgrade artifacts", ChoreType.UpgradeArtifacts),
        // Before Play Campaign: Dungeon battles spend energy too, so they count for the energy quest first
        new Chore("play-dungeons", "Play Dungeons", ChoreType.PlayDungeons),
        new Chore("play-campaign", "Play Campaign", ChoreType.PlayCampaign),
    };

    /// <summary>
    /// The steps of Do Missions: they play the stage the next open Mission asks for, each doing nothing when no open
    /// Mission needs it. Like <see cref="DailyQuestSteps"/>, they are not switched on one by one; they run, in this
    /// order, right before Do Missions claims the Missions, whenever Do Missions is in the Routine.
    /// </summary>
    public static IReadOnlyList<Chore> MissionSteps { get; } = new[]
    {
        new Chore("play-mission-dungeons", "Play Mission Dungeon stages", ChoreType.PlayMissionDungeons),
        new Chore("play-mission-campaign", "Play Mission Campaign stages", ChoreType.PlayMissionCampaign),
    };

    /// <summary>Each Chore that brings steps, with its steps.</summary>
    private static readonly (ChoreType Parent, IReadOnlyList<Chore> Steps)[] StepsByParent =
    {
        (ChoreType.DoDailyQuests, DailyQuestSteps),
        (ChoreType.DoMissions, MissionSteps),
    };

    /// <summary>The Routine a newly added Account starts with: every Chore the Routine shows, in Run order.</summary>
    public static Routine Default() => new(Groups.SelectMany(g => g.Chores).ToList());

    /// <summary>
    /// Where a Chore type runs in a Run (smaller first): its place in <see cref="Groups"/>, a step just before Do
    /// Daily quests; unknown types after all others.
    /// </summary>
    public static int RunPosition(ChoreType type)
    {
        // A step runs where the Chore it belongs to does (just before it), in step order
        foreach (var (parent, steps) in StepsByParent)
        {
            var step = steps.Select(c => c.Type).ToList().IndexOf(type);
            if (step >= 0)
            {
                return RunPosition(parent) - steps.Count + step;
            }
        }

        var position = 0;
        foreach (var chore in Groups.SelectMany(g => g.Chores))
        {
            if (chore.Type == type)
            {
                return position * 1000;
            }

            position++;
        }

        return int.MaxValue;
    }

    /// <summary>
    /// What a Run executes, in Run order whatever order the Routine was saved in: Do Daily quests and Do Missions come
    /// with their steps (<see cref="DailyQuestSteps"/>, <see cref="MissionSteps"/>) right before them, and a step also
    /// saved as a Chore of its own (Routines saved before the steps were folded in) does not run a second time. Without
    /// the Chore it belongs to, a saved step runs on its own where that Chore would.
    /// </summary>
    public IReadOnlyList<Chore> RunOrder()
    {
        // Steps of a Chore in the Routine come with it; one also saved on its own does not run a second time
        var folded = StepsByParent
            .Where(p => Chores.Any(c => c.Type == p.Parent))
            .SelectMany(p => p.Steps.Select(s => s.Type))
            .ToHashSet();
        var ordered = Chores
            .Where(c => !folded.Contains(c.Type))
            .Select((chore, saved) => (chore, saved))
            .OrderBy(c => RunPosition(c.chore.Type))
            .ThenBy(c => c.saved)
            .Select(c => c.chore);
        return ordered
            .SelectMany(c => StepsByParent.FirstOrDefault(p => p.Parent == c.Type).Steps is { } steps ? steps.Append(c) : new[] { c })
            .ToList();
    }
}

/// <summary>Chores that belong together, as the Routine shows and runs them.</summary>
public sealed record ChoreGroup(string Name, IReadOnlyList<Chore> Chores);
