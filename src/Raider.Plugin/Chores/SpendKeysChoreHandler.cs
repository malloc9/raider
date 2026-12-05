namespace Raider.Plugin.Chores;

/// <summary>
/// A Chore that spends daily keys before they go to waste: it replays the highest stages the player has beaten (see
/// <see cref="ReplayStageChoreHandler"/>) while their keys last, and stops after two defeats on a stage. No Daily quest
/// is needed. An area the Account has not unlocked, or has beaten no stage of, has nothing to do.
/// <para>
/// Keys are resources (SharedModel.Meta.Account.ResourceTypeId) in <c>Account.AccountData.Resources.RawValues</c>;
/// each stage carries the key it costs (<see cref="ReplayStageChoreHandler.StageInfo.KeyResource"/>).
/// </para>
/// </summary>
internal abstract class SpendKeysChoreHandler : ReplayStageChoreHandler
{
    protected const string ViewModelNamespace = "Client.ViewModel.Contextes.";

    protected override bool SpendsKeys => true;

    // A day's keys can take many fights (Faction Wars: about 15 for two open Crypts, at about 2 minutes each), so
    // the keys, not these limits, should end the Chore
    protected override int DefaultMaxFights => 100;
    protected override TimeSpan JobLimit => TimeSpan.FromMinutes(110);

    // Daily quests play no part in spending keys
    protected override string[] QuestKinds { get; } = Array.Empty<string>();
    protected override string NoQuestReason => "NoQuest";

    /// <summary>Not used: key-spending Chores list their stages in <see cref="StagesToPlay"/>.</summary>
    protected override StageInfo? BestStage(object userWrapper, List<string> errors) =>
        StagesToPlay(userWrapper, errors).FirstOrDefault();

    /// <summary>The stages that may be played, best first (main thread).</summary>
    protected abstract override List<StageInfo> StagesToPlay(object userWrapper, List<string> errors);

    protected override double KeysLeft(object userWrapper, StageInfo stage) => ResourceAmount(userWrapper, stage.KeyResource);
}
