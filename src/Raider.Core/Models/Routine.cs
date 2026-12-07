namespace Raider.Core.Models;

/// <summary>
/// The Chores configured for one Account. They always run in Run order (<see cref="RunOrder"/>): the order is fixed
/// by Raider, never by the order Chores were switched on or saved. Do Daily quests brings its own steps
/// (<see cref="DailyQuestSteps"/>).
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

    /// <summary>The Routine a newly added Account starts with: every Chore the Routine shows, in Run order.</summary>
    public static Routine Default() => new(Groups.SelectMany(g => g.Chores).ToList());

    /// <summary>
    /// Where a Chore type runs in a Run (smaller first): its place in <see cref="Groups"/>, a step just before Do
    /// Daily quests; unknown types after all others.
    /// </summary>
    public static int RunPosition(ChoreType type)
    {
        // A step runs where Do Daily quests does (just before it), in step order
        var step = DailyQuestSteps.Select(c => c.Type).ToList().IndexOf(type);
        if (step >= 0)
        {
            return RunPosition(ChoreType.DoDailyQuests) * 100 - DailyQuestSteps.Count + step;
        }

        var position = 0;
        foreach (var chore in Groups.SelectMany(g => g.Chores))
        {
            if (chore.Type == type)
            {
                return position * 100;
            }

            position++;
        }

        return int.MaxValue;
    }

    /// <summary>
    /// What a Run executes, in Run order whatever order the Routine was saved in: Do Daily quests comes with its
    /// <see cref="DailyQuestSteps"/> right before it, and a step also saved as a Chore of its own (Routines saved
    /// before the steps were folded in) does not run a second time. Without Do Daily quests, a saved step runs on its
    /// own where Do Daily quests would.
    /// </summary>
    public IReadOnlyList<Chore> RunOrder()
    {
        var withDailyQuests = Chores.Any(c => c.Type == ChoreType.DoDailyQuests);
        var steps = DailyQuestSteps.Select(c => c.Type).ToHashSet();
        var ordered = Chores
            .Where(c => !withDailyQuests || !steps.Contains(c.Type))
            .Select((chore, saved) => (chore, saved))
            .OrderBy(c => RunPosition(c.chore.Type))
            .ThenBy(c => c.saved)
            .Select(c => c.chore);
        return ordered
            .SelectMany(c => c.Type == ChoreType.DoDailyQuests ? DailyQuestSteps.Append(c) : new[] { c })
            .ToList();
    }
}

/// <summary>Chores that belong together, as the Routine shows and runs them.</summary>
public sealed record ChoreGroup(string Name, IReadOnlyList<Chore> Chores);
