namespace Raider.Plugin.Chores;

/// <summary>
/// Play Iron Twins Fortress: spends Fortress keys on the highest Iron Twins Fortress stage beaten (see
/// <see cref="SpendKeysChoreHandler"/>).
/// <para>
/// Game side (the game calls it "DoubleAscend"): stages are AreaTypeId.Dungeon in the DoubleAscend regions
/// (VoidDoubleAscendDungeon … ForceDoubleAscendDungeon, DoubleAscendDungeon; 211-215), with DifficultyId None like the
/// other Dungeons, or Normal/Hard. The key is ResourceTypeId.DoubleAscend_FortressKey (1101,
/// <c>Resources.FortressKeys</c>). Team selection opens like a Dungeon's (ViewKey.HeroesSelectionDialogToDungeons),
/// the result is BattleFinishDoubleAscendDungeonDialogContext. The Fortress opens one region at a time, so every
/// region's highest beaten stage is listed, the highest first; one that is closed today is passed over.
/// </para>
/// </summary>
internal sealed class PlayIronTwinsFortressChoreHandler : SpendKeysChoreHandler
{
    private const int FortressKey = 1101;
    private const int MaxStages = 30;

    private static readonly string[] Regions =
    {
        "DoubleAscendDungeon", "VoidDoubleAscendDungeon", "SpiritDoubleAscendDungeon", "MagicDoubleAscendDungeon", "ForceDoubleAscendDungeon",
    };

    protected override string ChoreName => "Play Iron Twins Fortress";
    protected override string TeamViewKey => "HeroesSelectionDialogToDungeons";
    protected override string ResultDialogType => ViewModelNamespace + "BattleFinishDialog.BattleFinishDoubleAscendDungeonDialogContext";
    protected override string NoStageReason => "NoIronTwinsStageBeaten";
    protected override string NoKeysReason => "NoFortressKeysLeft";

    protected override List<StageInfo> StagesToPlay(object userWrapper, List<string> errors)
    {
        var area = GameEnum(AreaTypeIdName, "Dungeon");
        var stages = new List<StageInfo>();
        foreach (var regionName in Regions)
        {
            object region;
            try
            {
                region = GameEnum(RegionTypeIdName, regionName);
            }
            catch (ArgumentException)
            {
                continue;
            }

            foreach (var (difficulty, rankBase) in new[] { ("Hard", 2000), ("Normal", 1000), ("None", 0) })
            {
                var best = HighestPassed(area, region, GameEnum(DifficultyIdName, difficulty), $"Iron Twins {regionName} {difficulty}",
                    MaxStages, rankBase, errors, keyResource: FortressKey);
                if (best != null)
                {
                    stages.Add(best);
                    break;
                }
            }
        }

        return stages.OrderByDescending(s => s.Rank).ToList();
    }
}
