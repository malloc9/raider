namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// A step of Do Missions: plays the stage the Mission in progress asks for (<see cref="MissionGoals.StageOf"/>), on Auto
/// with the last team, until that Mission is done; the next Mission's stage is played in a later Run, once the game
/// has started it (a New Mission does not count battles). Two wins that do not move the Mission stop the battles. A stage already beaten is replayed; one
/// not beaten yet is tried once the game has unlocked it (the stage before it is beaten). A stage whose region is closed
/// today (a Keep on another weekday) waits for a day it is open. Spends energy only; stops after 2 defeats, 20 battles,
/// or when energy runs out, like the other battle Chores (see <see cref="ReplayStageChoreHandler"/>). A Mission for a
/// Campaign stage's 3 stars is played with the strongest 2 champions of the last team only: the game gives 3 stars only
/// to a team of 2 or fewer that loses none.
/// <para>
/// Game side: <c>UserWrapper.Stages.IsOpened(stageId)</c> says whether the player may play a stage;
/// <c>IsPassed(stageId)</c> whether it is beaten. Campaign and Dungeon stages open different team screens, so each has
/// its own step: <see cref="PlayMissionCampaignChoreHandler"/> and <see cref="PlayMissionDungeonsChoreHandler"/>.
/// </para>
/// </summary>
internal abstract class PlayMissionStagesChoreHandler : ReplayStageChoreHandler
{
    /// <summary>The AreaTypeId name of the stages this step plays: Story or Dungeon.</summary>
    protected abstract string Area { get; }

    /// <summary>The most champions a Campaign team may have and still earn 3 stars.</summary>
    private const int MaxChampionsForStars = 2;

    protected override string[] QuestKinds { get; } = Array.Empty<string>();

    /// <summary>
    /// Two wins that leave the Mission as it was mean the game is not counting them: a stars Mission done right is
    /// done on the first win, and a win on a Dungeon stage counts at once.
    /// </summary>
    protected override int? WinsWithoutProgressLimit => 2;
    protected override string NoQuestReason => "NoMissionStage";
    protected override string NoStageReason => "NoMissionStageOpen";

    /// <summary>
    /// The first Mission in progress of this step's area with a stage that can be played now, as one line; empty when there is
    /// none. Only the first: the battles are on its stage, so they stop once it is done, and the next Mission's stage
    /// waits for the next Run.
    /// </summary>
    protected override List<string> OpenQuests(object userWrapper)
    {
        var errors = new List<string>();
        return Targets(userWrapper)
            .Where(t => Playable(userWrapper, t.Stage, errors) != null)
            .Take(1)
            .Select(t => $"Mission {t.QuestId}: {t.Stage} ({t.Collected}/{t.Required})")
            .ToList();
    }

    /// <summary>The first Mission in progress's stage that can be played now, by Mission order.</summary>
    protected override StageInfo? BestStage(object userWrapper, List<string> errors)
    {
        foreach (var target in Targets(userWrapper))
        {
            if (Playable(userWrapper, target.Stage, errors) is { } stage)
            {
                return stage;
            }
        }

        return null;
    }

    private sealed record Target(int QuestId, MissionStage Stage, long Collected, long Required);

    /// <summary>The Missions in progress asking for a stage in this step's area, in Mission order.</summary>
    private List<Target> Targets(object userWrapper) =>
        DoMissionsChoreHandler.Opened(userWrapper)
            // Only the Mission the game is counting: a New one does not count battles yet (2 wins on its stage left
            // one New and unchanged, seen live on build 11.95); it is started once the Missions before it are done
            .Where(m => m.Quest.State == "InProgress")
            .Select(m => (m.Quest, Stage: MissionGoals.StageOf(m.Quest.Part, m.Quest.Conditions)))
            .Where(m => m.Stage?.Area == Area)
            .OrderBy(m => m.Quest.QuestId)
            .Select(m => new Target(m.Quest.QuestId, m.Stage!, m.Quest.Collected, m.Quest.Required))
            .ToList();

    /// <summary>The stage, when it exists, the player may play it and its region is open today (main thread).</summary>
    private static StageInfo? Playable(object userWrapper, MissionStage mission, List<string> errors)
    {
        try
        {
            var stageData = StageData();
            var stageId = Convert.ToInt32(BuildStageIdMethod(stageData).Invoke(null, new[]
            {
                GameEnum(AreaTypeIdName, mission.Area),
                GameEnum(RegionTypeIdName, mission.Region),
                GameEnum(DifficultyIdName, mission.Difficulty),
                (object)mission.Number,
            }));
            if (Call(stageData, "GetStageById", stageId, false) == null)
            {
                return null;
            }

            var stats = GetRequired(userWrapper, "Stages");
            var passed = Convert.ToBoolean(Call(stats, "IsPassed", stageId));
            if (!passed && !Convert.ToBoolean(Call(stats, "IsOpened", stageId)))
            {
                return null;
            }

            var place = mission.Area == "Story" ? $"{mission.Difficulty} {mission.Region}" : mission.Region;
            // 3 stars need a team of 2 or fewer that loses none: the whole last team would win without them
            var stage = new StageInfo(stageId, passed ? place : $"{place} (first try)", mission.Number, mission.Number)
            {
                MaxChampions = mission.ForStars ? MaxChampionsForStars : null,
            };
            return IsOpenToday(stage, errors) ? stage : null;
        }
        catch (Exception ex)
        {
            if (errors.Count < 5)
            {
                errors.Add($"{mission}: {ex.GetBaseException().Message.Split('\n')[0]}");
            }

            return null;
        }
    }
}

/// <summary>Play Mission Campaign stages, a step of Do Missions (see <see cref="PlayMissionStagesChoreHandler"/>).</summary>
internal sealed class PlayMissionCampaignChoreHandler : PlayMissionStagesChoreHandler
{
    protected override string ChoreName => "Play Mission Campaign stages";
    protected override string Area => "Story";
    protected override string TeamViewKey => "HeroesSelectionDialogToStory";
    protected override string ResultDialogType => "Client.ViewModel.Contextes.BattleFinishDialog.BattleFinishStorylineDialogContext";
}

/// <summary>Play Mission Dungeon stages, a step of Do Missions (see <see cref="PlayMissionStagesChoreHandler"/>).</summary>
internal sealed class PlayMissionDungeonsChoreHandler : PlayMissionStagesChoreHandler
{
    protected override string ChoreName => "Play Mission Dungeon stages";
    protected override string Area => "Dungeon";
    protected override string TeamViewKey => "HeroesSelectionDialogToDungeons";
    protected override string ResultDialogType => "Client.ViewModel.Contextes.BattleFinishDialog.BattleFinishDungeonDialogContext";
}
