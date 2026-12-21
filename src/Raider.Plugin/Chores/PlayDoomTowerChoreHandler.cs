namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Doom Tower: spends Doom Tower silver keys on the highest boss already beaten (see
/// <see cref="SpendKeysChoreHandler"/>). A beaten regular floor gives nothing when replayed and a beaten boss does,
/// and silver keys are what a beaten boss costs; regular floors, bosses not yet beaten (gold keys) and Secret Rooms
/// are never played.
/// <para>
/// Game side: floors are stages of AreaTypeId.DoomTower, one region per Tower rotation (DoomTower1-3), DifficultyId
/// Normal or Hard; a boss floor's stage has <c>HasBoss</c> (every tenth floor). The key is
/// ResourceTypeId.DoomTowerSilverKey (701,
/// <c>Resources.DoomTowerSilverKeys</c>). Team selection is ViewKey.DoomTowerHeroesSelectionDialog
/// (HeroesSelectionDoomTowerDialogContext with its own State), the result BattleFinishDoomTowerDialogContext. Floors
/// of a rotation that is not open now are passed over.
/// </para>
/// <para>
/// A boss battle still going after the time limit is given up (pause, give up) as too strong for the team for now,
/// and the Chore goes on with the next boss (such as Normal after Hard) instead of failing with the battle left
/// running.
/// </para>
/// </summary>
internal sealed class PlayDoomTowerChoreHandler : SpendKeysChoreHandler
{
    private const int SilverKey = 701;
    private const int MaxFloors = 120;
    private const string TeamDialog = ViewModelNamespace + "HeroesSelectionDialog.HeroesSelectionDoomTowerDialogContext";

    protected override string ChoreName => "Play Doom Tower";
    protected override string TeamViewKey => "DoomTowerHeroesSelectionDialog";
    protected override string TeamDialogType => TeamDialog;
    protected override string TeamStateType => TeamDialog + "+State";
    protected override string ResultDialogType => ViewModelNamespace + "BattleFinishDialog.BattleFinishDoomTowerDialogContext";
    protected override string NoStageReason => "NoDoomTowerBossBeaten";
    protected override string NoKeysReason => "NoSilverKeysLeft";
    protected override bool GivesUpSlowBattles => true;

    protected override List<StageInfo> StagesToPlay(object userWrapper, List<string> errors)
    {
        var area = GameEnum(AreaTypeIdName, "DoomTower");
        var stages = new List<StageInfo>();
        foreach (var rotation in new[] { "DoomTower1", "DoomTower2", "DoomTower3" })
        {
            foreach (var (difficulty, rankBase) in new[] { ("Hard", 1000), ("Normal", 0) })
            {
                var best = HighestPassed(area, GameEnum(RegionTypeIdName, rotation), GameEnum(DifficultyIdName, difficulty),
                    $"Doom Tower {difficulty} floor", MaxFloors, rankBase, errors,
                    include: IsBossFloor, keyResource: SilverKey);
                if (best != null)
                {
                    stages.Add(best);
                }
            }
        }

        return stages.OrderByDescending(s => s.Rank).ToList();
    }

    /// <summary>
    /// A boss floor that is not a Secret Room. Only a floor the game marks with a boss counts (an unreadable HasBoss
    /// throws and the floor is left out).
    /// </summary>
    private static bool IsBossFloor(object stage, int floor) =>
        Convert.ToBoolean(GetRequired(stage, "HasBoss")) && !Convert.ToBoolean(Get(stage, "IsSecretChamber") ?? false);
}
