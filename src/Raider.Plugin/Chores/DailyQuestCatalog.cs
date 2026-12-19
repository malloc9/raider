namespace Raider.Plugin.Chores;

/// <summary>
/// Every kind of Daily quest Raid hands out, and what Raider does about it. Raid picks each day's Daily quests from a
/// fixed set of kinds (<c>SharedModel.Meta.PeriodicQuests.Data.PeriodicQuestPrototypeId</c>), so a Daily quest is
/// matched by its kind, not by its text.
/// <para>
/// This list grows with Raider: when a Chore learns to do one more kind, its entry here says so. A kind the game
/// adds in a later build is not in this list; the Do Daily quests Chore reports it as unknown, so it can be added.
/// The same list, for people, is docs/daily-quests.md.
/// </para>
/// </summary>
internal static class DailyQuestCatalog
{
    /// <summary>What Raider does about one kind of Daily quest.</summary>
    /// <param name="Kind">The game's PeriodicQuestPrototypeId name.</param>
    /// <param name="Description">The quest, as the player reads it.</param>
    /// <param name="DoneBy">The Chores that make progress on it; empty when Raider cannot do it yet.</param>
    public sealed record Entry(string Kind, string Description, string[] DoneBy)
    {
        public bool Solved => DoneBy.Length > 0;
    }

    /// <summary>The kind of "Upgrade an artifact to a level"; the level is in the quest's filter.</summary>
    public const string UpgradeArtifactToLevel = "UpgradeArtifactsToSpecificLevel";

    private static readonly string[] NotYet = Array.Empty<string>();
    private static readonly string[] PlayCampaign = { "Play Campaign" };

    public static readonly IReadOnlyList<Entry> Entries = new Entry[]
    {
        new("SummonHero", "Summon champions", new[] { "Open Mystery shards", "Use free summons" }),
        new("FightInArenaBattles", "Fight Classic Arena battles", new[] { "Play Classic Arena" }),
        new("WinArenaBattles", "Win Classic Arena battles", new[] { "Play Classic Arena" }),
        new("PurchaseItemInMagicShop", "Buy items in the Market", new[] { "Buy Market shards", "Buy for the Market quest" }),
        new("CompleteQuests", "Complete other quests", new[] { "Claim quests", "Do Daily quests" }),
        new("CollectFreeShard", "Collect a free shard", new[] { "Claim free Shop offers" }),
        new("PerformPack", "Complete the other Daily quests", new[] { "Do Daily quests" }),
        new("UseEnergy", "Spend energy", PlayCampaign),
        new("ClearScenario", "Beat Campaign stages", PlayCampaign),
        new("DefeatStoryBoss", "Defeat Campaign bosses", PlayCampaign),
        new("DefeatDungeonBoss", "Defeat Dungeon bosses", new[] { "Play Dungeons" }),
        new("UpgradeArtifacts", "Upgrade artifacts", new[] { "Upgrade artifacts" }),
        new(UpgradeArtifactToLevel, "Upgrade an artifact to a level", new[] { "Upgrade artifacts" }),
        new("LevelUpHero", "Level up champions", new[] { "Level up champions" }),
        new("RankUpHero", "Rank up a champion", NotYet),
        new("AscendHero", "Ascend a champion", NotYet),
        new("AscendHeroToSpecificGrade", "Ascend a champion to a grade", NotYet),
        new("SkillUpHero", "Upgrade a champion's skill", NotYet),
        new("SummonThreeStarHero", "Summon a 3-star champion", NotYet),
    };

    /// <summary>The entry for a kind, or null when the game hands out a kind Raider has never seen.</summary>
    public static Entry? For(string kind) => Entries.FirstOrDefault(e => e.Kind == kind);
}
