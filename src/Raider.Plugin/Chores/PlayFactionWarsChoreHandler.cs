namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;

/// <summary>
/// Play Faction Wars: spends each faction's Faction Wars keys on the highest stage beaten in that faction's Crypt
/// (Hard before Normal), one Crypt after another (see <see cref="SpendKeysChoreHandler"/>).
/// <para>
/// Game side ("Fraction" in the game's names): stages are AreaTypeId.Fractions, one region per Crypt
/// (RegionTypeId.Fraction_&lt;faction&gt;, 501-517), DifficultyId Normal or Hard. Their ids do not follow
/// BuildStageId, so the beaten stages are read from the game's full stage list. Each Crypt has its own key, the
/// ResourceTypeId FractionWarKey_&lt;faction&gt;, whose value is the Crypt's region id. Team selection is
/// ViewKey.HeroesSelectionDialogToFractionWars (HeroesSelectionFractionWarsDialogContext, which opens with the PvE
/// State), the result BattleFinishFractionWarsDialogContext. A Crypt that is closed today refuses the battle; the
/// Chore then goes on with the next Crypt.
/// </para>
/// </summary>
internal sealed class PlayFactionWarsChoreHandler : SpendKeysChoreHandler
{
    protected override string ChoreName => "Play Faction Wars";
    protected override string TeamViewKey => "HeroesSelectionDialogToFractionWars";
    protected override string TeamDialogType => ViewModelNamespace + "HeroesSelectionDialog.HeroesSelectionFractionWarsDialogContext";
    protected override string ResultDialogType => ViewModelNamespace + "BattleFinishDialog.BattleFinishFractionWarsDialogContext";
    protected override string NoStageReason => "NoFactionWarsStageBeaten";
    protected override string NoKeysReason => "NoFactionWarsKeysLeft";

    /// <summary>How many lower beaten stages of a Crypt a Run may drop to after losing on its best one.</summary>
    private const int MaxStageDrops = 3;

    /// <summary>
    /// Each Crypt's highest beaten stage (Hard before Normal), the highest first. Each one leads down to the Crypt's next
    /// lower beaten stages: a lost fight drops one stage instead of spending more keys on the same one.
    /// </summary>
    protected override List<StageInfo> StagesToPlay(object userWrapper, List<string> errors)
    {
        var regionType = GameAccess.FindGameType(RegionTypeIdName)
            ?? throw new GameMemberMissingException($"type {RegionTypeIdName}");
        // Hard ranks above Normal, so a Crypt beaten on Hard plays Hard
        var rankBases = new Dictionary<int, int>
        {
            [Convert.ToInt32(GameEnum(DifficultyIdName, "Hard"))] = 2000,
            [Convert.ToInt32(GameEnum(DifficultyIdName, "Normal"))] = 1000,
        };
        var crypts = Enum.GetNames(regionType).Where(n => n.StartsWith("Fraction_"))
            .ToDictionary(n => Convert.ToInt32(Enum.Parse(regionType, n)), n => n["Fraction_".Length..]);

        var beaten = PassedStagesInArea(GameEnum(AreaTypeIdName, "Fractions"), errors)
            .Where(s => crypts.ContainsKey(s.Region))
            .Select(s => new StageInfo(s.Id, $"{crypts[s.Region]} {DifficultyName(s.Difficulty)}", s.Number,
                rankBases.GetValueOrDefault(s.Difficulty) + s.Number) { KeyResource = s.Region });
        return StageLadder.Build(beaten, s => s.KeyResource, s => s.Rank, (s, easier) => s with { Easier = easier }, MaxStageDrops);
    }

    private static string DifficultyName(int difficulty) =>
        Enum.GetName(GameAccess.FindGameType(DifficultyIdName)!, difficulty) ?? difficulty.ToString();
}
