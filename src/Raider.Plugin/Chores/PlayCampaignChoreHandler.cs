namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Campaign, a step of Do Daily quests: when today's Daily quests ask for Campaign stages (ClearScenario),
/// Campaign bosses (DefeatStoryBoss) or spent energy (UseEnergy), replays the hardest Campaign boss stage the player
/// has already beaten with 3 stars, on Auto with the last team, until those quests are completed (see
/// <see cref="ReplayStageChoreHandler"/>).
/// <para>
/// Campaign stages: AreaTypeId.Story, regions RegionTypeId Region1 … Region12, stages 1 to 7, difficulties Normal,
/// Hard, Brutal, Insane. Team selection is ViewKey.HeroesSelectionDialogToStory, the result
/// BattleFinishStorylineDialogContext.
/// </para>
/// </summary>
internal sealed class PlayCampaignChoreHandler : ReplayStageChoreHandler
{
    private const int StagesPerRegion = 7;
    private static readonly string[] CampaignDifficulties = { "Normal", "Hard", "Brutal", "Insane" };

    protected override string ChoreName => "Play Campaign";
    protected override string[] QuestKinds { get; } = { "ClearScenario", "DefeatStoryBoss", "UseEnergy" };
    protected override string TeamViewKey => "HeroesSelectionDialogToStory";
    protected override string ResultDialogType => "Client.ViewModel.Contextes.BattleFinishDialog.BattleFinishStorylineDialogContext";
    protected override string NoQuestReason => "NoCampaignQuest";
    protected override string NoStageReason => "NoThreeStarBossStage";

    /// <summary>
    /// The hardest Campaign boss stage beaten with 3 stars: highest difficulty, then region, then stage number.
    /// </summary>
    protected override StageInfo? BestStage(object userWrapper, List<string> errors)
    {
        var stageData = StageData();
        var stats = GetRequired(userWrapper, "Stages");
        var regionType = GameAccess.FindGameType(RegionTypeIdName) ?? throw new GameMemberMissingException($"type {RegionTypeIdName}");
        var difficultyType = GameAccess.FindGameType(DifficultyIdName) ?? throw new GameMemberMissingException($"type {DifficultyIdName}");
        var story = Enum.Parse(
            GameAccess.FindGameType(AreaTypeIdName) ?? throw new GameMemberMissingException($"type {AreaTypeIdName}"), "Story");
        var buildStageId = BuildStageIdMethod(stageData);
        StageInfo? best = null;
        for (var d = 0; d < CampaignDifficulties.Length; d++)
        {
            var difficulty = Enum.Parse(difficultyType, CampaignDifficulties[d]);
            for (var region = 1; region <= 12; region++)
            {
                var regionId = Enum.Parse(regionType, $"Region{region}");
                for (var number = 1; number <= StagesPerRegion; number++)
                {
                    var step = "BuildStageId";
                    try
                    {
                        var stageId = Convert.ToInt32(buildStageId.Invoke(null, new[] { story, regionId, difficulty, (object)number }));
                        step = "GetStageById";
                        var stage = Call(stageData, "GetStageById", stageId, false);
                        if (stage == null || !Convert.ToBoolean(Get(stage, "HasBoss")))
                        {
                            continue;
                        }

                        step = "IsPassed/GetStars";
                        if (!Convert.ToBoolean(Call(stats, "IsPassed", stageId)) || Convert.ToInt32(Call(stats, "GetStars", stageId)) < 3)
                        {
                            continue;
                        }

                        var candidate = new StageInfo(stageId, $"{CampaignDifficulties[d]} {region}", number, d * 10000 + region * 100 + number);
                        if (best == null || candidate.Rank > best.Rank)
                        {
                            best = candidate;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (errors.Count < 5)
                        {
                            errors.Add($"{CampaignDifficulties[d]} {region}-{number} {step}: {ex.GetBaseException().Message.Split('\n')[0]}");
                        }
                    }
                }
            }
        }

        return best;
    }
}
