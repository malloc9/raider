# Daily quests: what Raider does

Raid hands out a few Daily quests each day, picked from a fixed set of kinds (the game's
`SharedModel.Meta.PeriodicQuests.Data.PeriodicQuestPrototypeId`, 19 kinds on build 11.95). Which kinds come up
changes from day to day, but the set of kinds does not, so Raider matches a quest by its kind.

The **Do Daily quests** Chore runs after the other Chores (only Claim quests comes later). By then the other
Chores have done what they can for today's quests. It then:

- runs its steps, each only when an open quest needs it: Buy for the Market quest, Open Mystery shards,
  Level up champions, Upgrade artifacts, Play Dungeons, Play Campaign (they are not switched on one by one in the Routine),
- reads today's Daily quests,
- claims every completed one,
- lists every one still open, along with the Chores that work on it, or says Raider can't do it yet.

A kind that a newer game build adds is reported as an unknown kind, so it can be added here.

The list grows with Raider. When a Chore learns a new kind of Daily quest, update both this table and
`src/Raider.Plugin/Chores/DailyQuestCatalog.cs` (the code's copy of this list).

| Kind | Quest | Done by |
|---|---|---|
| SummonHero | Summon champions | Open Mystery shards, Use free summons |
| FightInArenaBattles | Fight Classic Arena battles | Play Classic Arena |
| WinArenaBattles | Win Classic Arena battles | Play Classic Arena (wins aren't guaranteed) |
| PurchaseItemInMagicShop | Buy items in the Market | Buy Market shards, then Buy for the Market quest (a shard, or else the cheapest item; silver only) |
| CompleteQuests | Complete other quests | Claim quests, Do Daily quests |
| CollectFreeShard | Collect a free shard | Claim free Shop offers (the Shop's free Mystery and Ancient shards; one comes back only once its cooldown is over) |
| PerformPack | Complete the other Daily quests (needs as many as there are other Daily quests) | Do Daily quests, once the others are done |
| UseEnergy | Spend energy | Play Campaign |
| ClearScenario | Beat Campaign stages | Play Campaign |
| DefeatStoryBoss | Defeat Campaign bosses | Play Campaign |
| DefeatDungeonBoss | Defeat Dungeon bosses | Play Dungeons (the lowest Dungeon stage beaten; energy) |
| UpgradeArtifacts | Upgrade artifacts | Upgrade artifacts (an unworn artifact, cheapest first; silver; at most 10 a Run) |
| UpgradeArtifactsToSpecificLevel | Upgrade an artifact to a level | Upgrade artifacts (an unworn artifact below the quest's level, the cheapest and closest to it first, upgraded until it reaches that level; silver; at most 20 upgrades a Run) |
| LevelUpHero | Level up champions | Level up champions (feeds 1★ Common food champions only; with no food, summons Mystery shards for some, at most 10 a Run) |
| RankUpHero | Rank up a champion | not yet |
| AscendHero | Ascend a champion | not yet |
| AscendHeroToSpecificGrade | Ascend a champion to a grade | not yet |
| SkillUpHero | Upgrade a champion's skill | not yet |
| SummonThreeStarHero | Summon a 3-star champion | not yet (would need an Ancient shard) |

## Advanced quests

The quest window's Advanced tab has its own daily set of quests. Do Daily quests reports each one: what it counts
(the game's `QuestState.Completions`, read in `src/Raider.Plugin/Chores/AdvancedQuests.cs`) and how far it is.
Claim quests claims the completed ones. Kinds seen so far (build 11.95):

| Counts | Example | Done by |
|---|---|---|
| ByResourceSpent `AllianceBossKey` | Use 2 Demon Lord Keys | Fight Clan Boss |
| ByBattle `AllianceBoss`, debuffs | Place 50 debuffs on the Demon Lord | Fight Clan Boss |
| ByResourceSpent `Arena3x3Token` | Fight in 5 Tag Team Arena Series | Play Tag Team Arena |
| ByResourceSpent `FractionWarKey` | Use 12 Crypt Keys in Faction Wars | Play Faction Wars |
| ByResourceSpent `DoomTowerSilverKey` | Use 5 Silver Keys in the Doom Tower | Play Doom Tower |
| ByLoot `Dungeon` | Win 3 Artifacts/Accessories from clearing the Dungeons | Play Dungeons |
| ByAction `UpgradeAccessory` | Make 4 Accessory upgrade attempts | Upgrade artifacts (an unworn accessory, cheapest first; silver) |
| ByBattle in a Dungeon region from a stage number | Clear Stage 15 or higher of the Sand Devil's Necropolis 3 times | Play Dungeons (the lowest stage beaten at or above that number; none when none is beaten that high) |
| ByAction `UseAnyPowerUpItem` | Use 3 Glyphs | not done: glyphs are applied for good |
| ByForge | Craft 1 Epic or higher Artifact at the Forge | not done: spends Forge materials |
| (no goal part the game shows) | Complete all available Advanced Quests | follows from the others |
