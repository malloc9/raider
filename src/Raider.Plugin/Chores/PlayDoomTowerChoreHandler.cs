namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Doom Tower: spends Doom Tower silver keys on the highest regular floor beaten (see
/// <see cref="SpendKeysChoreHandler"/>). Boss floors (gold keys) and Secret Rooms are never played.
/// <para>
/// Game side: floors are stages of AreaTypeId.DoomTower, one region per Tower rotation (DoomTower1-3), DifficultyId
/// Normal or Hard; a boss floor's stage has <c>HasBoss</c>. The key is ResourceTypeId.DoomTowerSilverKey (701,
/// <c>Resources.DoomTowerSilverKeys</c>). Team selection is ViewKey.DoomTowerHeroesSelectionDialog
/// (HeroesSelectionDoomTowerDialogContext with its own State), the result BattleFinishDoomTowerDialogContext. Floors
/// of a rotation that is not open now are passed over.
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
    protected override string NoStageReason => "NoDoomTowerFloorBeaten";
    protected override string NoKeysReason => "NoSilverKeysLeft";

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
                    include: IsRegularFloor, keyResource: SilverKey);
                if (best != null)
                {
                    stages.Add(best);
                }
            }
        }

        return stages.OrderByDescending(s => s.Rank).ToList();
    }

    /// <summary>
    /// A floor without a boss. Boss floors cost gold keys, so a floor counts as regular only when the game says so
    /// (an unreadable HasBoss throws and the floor is left out) and it is not a tenth floor, where the bosses are.
    /// </summary>
    private static bool IsRegularFloor(object stage, int floor) =>
        floor % 10 != 0 && !Convert.ToBoolean(GetRequired(stage, "HasBoss"));
}
