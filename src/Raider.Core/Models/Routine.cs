namespace Raider.Core.Models;

/// <summary>
/// The Chores configured for one Account. They always run in Run order (<see cref="RunOrder"/>): the order is fixed
/// by Raider, never by the order Chores were switched on or saved.
/// </summary>
public sealed record Routine(
    IReadOnlyList<Chore> Chores
)
{
    /// <summary>
    /// Every Chore, grouped and in Run order. The doing comes first; the Rewards group comes last, so Daily quests and
    /// quest rewards are claimed once everything that makes progress on them has run.
    /// </summary>
    public static IReadOnlyList<ChoreGroup> Groups { get; } = new[]
    {
        new ChoreGroup("Collect", new[]
        {
            new Chore("claim-playtime-rewards", "Claim playtime rewards", ChoreType.ClaimPlaytimeRewards),
            // Before the shard Chores: the inbox may hold shards
            new Chore("collect-inbox", "Collect inbox", ChoreType.CollectInbox),
            new Chore("claim-free-shop-offers", "Claim free Shop offers", ChoreType.ClaimFreeShopOffers),
            new Chore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine),
            new Chore("clan-check-in", "Clan check-in", ChoreType.ClanCheckIn),
            new Chore("collect-clan-boss-rewards", "Collect Clan boss rewards", ChoreType.CollectClanBossRewards),
        }),
        new ChoreGroup("Market and summons", new[]
        {
            new Chore("buy-market-shards", "Buy Market shards", ChoreType.BuyMarketShards),
            // Only when the Market Daily quest is still open after Buy Market shards
            new Chore("buy-for-market-quest", "Buy for the Market quest", ChoreType.BuyForMarketQuest),
            // After the shard Chores, so shards taken or bought this Run can be opened
            new Chore("open-mystery-shards", "Open Mystery shards", ChoreType.OpenMysteryShards),
            new Chore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons),
        }),
        new ChoreGroup("Champions", new[]
        {
            // Only when a Daily quest asks for champion level-ups; feeds 1-star Common food champions
            new Chore("level-up-champions", "Level up champions", ChoreType.LevelUpChampions),
        }),
        // They take minutes and keep Raid busy on the battle screens
        new ChoreGroup("Battles", new[]
        {
            new Chore("play-classic-arena", "Play Classic Arena", ChoreType.PlayClassicArena),
            new Chore("play-tag-team-arena", "Play Tag Team Arena", ChoreType.PlayTagTeamArena),
            new Chore("fight-clan-boss", "Fight Clan Boss", ChoreType.FightClanBoss),
            // Only when a Daily quest asks for Campaign battles or energy
            new Chore("play-campaign", "Play Campaign", ChoreType.PlayCampaign),
        }),
        // Last: everything above has made its progress on today's quests by now
        new ChoreGroup("Rewards", new[]
        {
            new Chore("do-daily-quests", "Do Daily quests", ChoreType.DoDailyQuests),
            new Chore("claim-quests", "Claim quests", ChoreType.ClaimQuests),
        }),
    };

    /// <summary>The Routine a newly added Account starts with: every Chore, in Run order.</summary>
    public static Routine Default() => new(Groups.SelectMany(g => g.Chores).ToList());

    /// <summary>Where a Chore type runs in a Run: its place in <see cref="Groups"/>; unknown types after all others.</summary>
    public static int RunPosition(ChoreType type)
    {
        var position = 0;
        foreach (var chore in Groups.SelectMany(g => g.Chores))
        {
            if (chore.Type == type)
            {
                return position;
            }

            position++;
        }

        return int.MaxValue;
    }

    /// <summary>This Routine's Chores in Run order, whatever order they were saved in.</summary>
    public IReadOnlyList<Chore> RunOrder() =>
        Chores.Select((chore, saved) => (chore, saved))
            .OrderBy(c => RunPosition(c.chore.Type))
            .ThenBy(c => c.saved)
            .Select(c => c.chore)
            .ToList();
}

/// <summary>Chores that belong together, as the Routine shows and runs them.</summary>
public sealed record ChoreGroup(string Name, IReadOnlyList<Chore> Chores);
