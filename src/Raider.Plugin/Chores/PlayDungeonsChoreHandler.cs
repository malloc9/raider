namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Dungeons, a step of Do Daily quests: when today's Daily quests ask for Dungeon bosses (DefeatDungeonBoss),
/// replays the lowest Dungeon stage the player has already beaten, on Auto with the last team, until the quest is
/// completed (see <see cref="ReplayStageChoreHandler"/>). Every Dungeon stage ends in a boss; the lowest one beaten is
/// the surest win and costs the least energy.
/// <para>
/// It also works on an open Advanced quest that asks for battles on a stage or higher of one Dungeon, such as
/// "Clear Stage 15 or higher of the Sand Devil's Necropolis 3 times" (<see cref="AdvancedQuests.DungeonStageQuests"/>):
/// it replays the lowest stage already beaten at or above that number in that Dungeon. Such a battle also beats a
/// Dungeon boss, so it comes first. An Advanced quest with no stage beaten that high is left alone.
/// </para>
/// <para>
/// Dungeon stages: AreaTypeId.Dungeon, regions DragonsLair, IceGolemCave, FireGolemCave, SpiderCave, MinotaurCave and
/// the Keeps (VoidKeep, SpiritKeep, MagicKeep, ForceKeep, ArcaneKeep), stages from 1. Their normal stages have
/// DifficultyId.None (id 2 + region + 9 + number, such as 2069001 for Dragon's Lair 1); Hard ones exist for some. Team selection
/// is ViewKey.HeroesSelectionDialogToDungeons, the result BattleFinishDungeonDialogContext.
/// </para>
/// </summary>
internal sealed class PlayDungeonsChoreHandler : ReplayStageChoreHandler
{
    private const int MaxStagesPerDungeon = 25;

    /// <summary>The Dungeons, in the order they are tried when the lowest beaten stages tie.</summary>
    private static readonly (string Region, string Name)[] Dungeons =
    {
        ("DragonsLair", "Dragon's Lair"),
        ("IceGolemCave", "Ice Golem's Peak"),
        ("FireGolemCave", "Fire Knight's Castle"),
        ("SpiderCave", "Spider's Den"),
        ("MinotaurCave", "Minotaur's Labyrinth"),
        ("VoidKeep", "Void Keep"),
        ("SpiritKeep", "Spirit Keep"),
        ("MagicKeep", "Magic Keep"),
        ("ForceKeep", "Force Keep"),
        ("ArcaneKeep", "Arcane Keep"),
    };

    protected override string ChoreName => "Play Dungeons";
    protected override string[] QuestKinds { get; } = { "DefeatDungeonBoss" };
    protected override string TeamViewKey => "HeroesSelectionDialogToDungeons";
    protected override string ResultDialogType => "Client.ViewModel.Contextes.BattleFinishDialog.BattleFinishDungeonDialogContext";
    protected override string NoQuestReason => "NoDungeonQuest";
    protected override string NoStageReason => "NoDungeonStageBeaten";

    /// <summary>Region names for the Dungeons an Advanced quest can name, beyond <see cref="Dungeons"/>.</summary>
    private static readonly Dictionary<string, string> OtherDungeonNames = new()
    {
        { "ArtifactAscendDungeon", "Sand Devil's Necropolis" },
        { "AccessoryAscendDungeon", "Phantom Shogun's Grove" },
    };

    /// <summary>The Daily Dungeon boss quest, plus the open Advanced Dungeon stage quests that have a stage to play.</summary>
    protected override List<string> OpenQuests(object userWrapper)
    {
        var open = base.OpenQuests(userWrapper);
        var errors = new List<string>();
        open.AddRange(AdvancedQuests.DungeonStageQuests(userWrapper)
            .Where(q => AdvancedStage(q, errors) != null)
            .Select(q => $"{q.Quest} (Advanced quest: stage {q.MinStage}+ of {NameOf(q.Region)})"));
        return open;
    }

    /// <summary>
    /// The stage for an open Advanced Dungeon stage quest, when there is one; otherwise the lowest Dungeon stage
    /// beaten (normal stages, not Hard), in <see cref="Dungeons"/> order when they tie.
    /// </summary>
    protected override StageInfo? BestStage(object userWrapper, List<string> errors)
    {
        foreach (var quest in AdvancedQuests.DungeonStageQuests(userWrapper))
        {
            if (AdvancedStage(quest, errors) is { } stage)
            {
                return stage;
            }
        }

        return LowestBeaten(userWrapper, errors);
    }

    /// <summary>The lowest stage beaten at or above the quest's stage number in its Dungeon, the easiest first.</summary>
    private static StageInfo? AdvancedStage(AdvancedQuests.DungeonStageQuest quest, List<string> errors)
    {
        int regionId;
        try
        {
            regionId = Convert.ToInt32(GameEnum(RegionTypeIdName, quest.Region));
        }
        catch (Exception ex)
        {
            if (errors.Count < 5)
            {
                errors.Add($"region {quest.Region}: {ex.GetBaseException().Message.Split('\n')[0]}");
            }

            return null;
        }

        var best = PassedStagesInArea(GameEnum(AreaTypeIdName, "Dungeon"), errors)
            .Where(s => s.Region == regionId && s.Number >= quest.MinStage)
            .OrderBy(s => s.Number)
            .ThenBy(s => s.Difficulty)
            .FirstOrDefault();
        return best == null ? null : new StageInfo(best.Id, NameOf(quest.Region), best.Number, best.Number);
    }

    private static string NameOf(string region) =>
        OtherDungeonNames.TryGetValue(region, out var name)
            ? name
            : Dungeons.FirstOrDefault(d => d.Region == region).Name ?? region;

    private static StageInfo? LowestBeaten(object userWrapper, List<string> errors)
    {
        var stageData = StageData();
        var stats = GetRequired(userWrapper, "Stages");
        var regionType = GameAccess.FindGameType(RegionTypeIdName) ?? throw new GameMemberMissingException($"type {RegionTypeIdName}");
        var difficultyType = GameAccess.FindGameType(DifficultyIdName) ?? throw new GameMemberMissingException($"type {DifficultyIdName}");
        var dungeon = Enum.Parse(
            GameAccess.FindGameType(AreaTypeIdName) ?? throw new GameMemberMissingException($"type {AreaTypeIdName}"), "Dungeon");
        // A Dungeon's normal stages have DifficultyId.None (seen live on build 11.95: Normal ids do not exist)
        var normal = Enum.Parse(difficultyType, "None");
        var buildStageId = BuildStageIdMethod(stageData);
        StageInfo? best = null;
        for (var order = 0; order < Dungeons.Length; order++)
        {
            var (region, name) = Dungeons[order];
            for (var number = 1; number <= MaxStagesPerDungeon; number++)
            {
                var step = "BuildStageId";
                try
                {
                    var regionId = Enum.Parse(regionType, region);
                    var stageId = Convert.ToInt32(buildStageId.Invoke(null, new[] { dungeon, regionId, normal, (object)number }));
                    step = "GetStageById";
                    if (Call(stageData, "GetStageById", stageId, false) == null)
                    {
                        break;
                    }

                    step = "IsPassed";
                    if (!Convert.ToBoolean(Call(stats, "IsPassed", stageId)))
                    {
                        continue;
                    }

                    // Smaller is better here: the lowest stage first, then the Dungeon order
                    var candidate = new StageInfo(stageId, name, number, number * 100 + order);
                    if (best == null || candidate.Rank < best.Rank)
                    {
                        best = candidate;
                    }

                    break;
                }
                catch (Exception ex)
                {
                    if (errors.Count < 5)
                    {
                        errors.Add($"{name} {number} {step}: {ex.GetBaseException().Message.Split('\n')[0]}");
                    }

                    break;
                }
            }
        }

        return best;
    }
}
