namespace Raider.Core.Models;

/// <summary>
/// The ordered list of Chores configured for one Account.
/// </summary>
public sealed record Routine(
    IReadOnlyList<Chore> Chores
)
{
    /// <summary>
    /// The Routine a newly added Account starts with: every Chore, in glossary order.
    /// </summary>
    public static Routine Default() => new(new[]
    {
        new Chore("claim-playtime-rewards", "Claim playtime rewards", ChoreType.ClaimPlaytimeRewards),
        new Chore("claim-quests", "Claim quests", ChoreType.ClaimQuests),
        new Chore("collect-inbox", "Collect inbox", ChoreType.CollectInbox),
        new Chore("claim-free-shop-offers", "Claim free Shop offers", ChoreType.ClaimFreeShopOffers),
        new Chore("buy-market-shards", "Buy Market shards", ChoreType.BuyMarketShards),
        // Only when the Market Daily quest is still open after Buy Market shards
        new Chore("buy-for-market-quest", "Buy for the Market quest", ChoreType.BuyForMarketQuest),
        // After the shard Chores, so shards taken or bought this Run can be opened
        new Chore("open-mystery-shards", "Open Mystery shards", ChoreType.OpenMysteryShards),
        new Chore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine),
        new Chore("clan-check-in", "Clan check-in", ChoreType.ClanCheckIn),
        new Chore("collect-clan-boss-rewards", "Collect Clan boss rewards", ChoreType.CollectClanBossRewards),
        new Chore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons),
        // Last: they take minutes and keep Raid busy on the arena screens
        new Chore("play-classic-arena", "Play Classic Arena", ChoreType.PlayClassicArena),
        new Chore("play-tag-team-arena", "Play Tag Team Arena", ChoreType.PlayTagTeamArena),
        new Chore("fight-clan-boss", "Fight Clan Boss", ChoreType.FightClanBoss),
        // Only when a Daily quest asks for champion level-ups; feeds 1-star Common food champions
        new Chore("level-up-champions", "Level up champions", ChoreType.LevelUpChampions),
        // Only when a Daily quest asks for Campaign battles or energy; before Do Daily quests so they can be claimed
        new Chore("play-campaign", "Play Campaign", ChoreType.PlayCampaign),
        // After every Chore that makes progress on a Daily quest, so it can claim them and list what is left
        new Chore("do-daily-quests", "Do Daily quests", ChoreType.DoDailyQuests),
    });
}
