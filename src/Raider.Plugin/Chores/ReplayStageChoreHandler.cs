namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// A Chore that replays one PvE stage for today's Daily quests (Play Campaign, Play Dungeons): when a quest of its
/// kinds is open, it picks a stage the player has beaten (<see cref="BestStage"/>) and replays it on Auto with the last
/// team until those quests are completed. It spends energy only, and nothing when no such quest is open.
/// <para>
/// Game side: stages are <c>StaticData.StageData</c> (StaticStageData): <c>BuildStageId(AreaTypeId, RegionTypeId,
/// DifficultyId, number)</c> (a static method) gives a stage's id (<c>StageIds(region, difficulty)</c> throws
/// "Collection was modified" on build 11.95), <c>GetStageById(id, false)</c> the Stage (<c>HasBoss</c>). The
/// player's results are <c>UserWrapper.Stages.IsPassed(stageId)</c> and <c>GetStars(stageId)</c>.
/// </para>
/// <para>
/// Screens: <c>Routing.Open(TeamViewKey, HeroesSelectionPveDialogContext.State{StageId})</c> opens team selection for
/// the stage (as a quest's Go button does), the last team already in place. <c>StartBattleClick()</c> starts the
/// battle (the HUD's Auto is switched on), and the result is <see cref="ResultDialogType"/>;
/// <c>OnQuickRestartPressed()</c> plays the stage again, <c>Close()</c> leaves. A refusal (such as too little
/// energy) comes as a message box; a champion's info overlay after a battle is closed.
/// </para>
/// <para>
/// Runs as a job. Parameters: <c>dryRun</c>, <c>maxFights</c> (default 20); <c>preview</c> with <c>dryRun</c> shows the
/// stage it would replay even when no quest asks for one.
/// </para>
/// </summary>
internal abstract class ReplayStageChoreHandler : IChoreHandler
{
    /// <summary>The Chore's name, as the Routine and the log show it.</summary>
    protected abstract string ChoreName { get; }

    /// <summary>The Daily quest kinds a battle on the stage makes progress on.</summary>
    protected abstract string[] QuestKinds { get; }

    /// <summary>The ViewKey that opens team selection for a stage of this kind.</summary>
    protected abstract string TeamViewKey { get; }

    /// <summary>The result screen's context type.</summary>
    protected abstract string ResultDialogType { get; }

    /// <summary>Why there is nothing to do when no quest of <see cref="QuestKinds"/> is open.</summary>
    protected abstract string NoQuestReason { get; }

    /// <summary>Why there is nothing to do when <see cref="BestStage"/> finds no stage.</summary>
    protected abstract string NoStageReason { get; }

    /// <summary>The stage to replay (main thread); problems reading stages go to <paramref name="errors"/>.</summary>
    protected abstract StageInfo? BestStage(object userWrapper, List<string> errors);

    private const string TeamDialogType = "Client.ViewModel.Contextes.HeroesSelectionDialog.HeroesSelectionPveDialogContext";
    private const string TeamStateType = TeamDialogType + "+State";
    private const string BattleHudType = "ECS.ViewModel.BattleHUDContext";
    protected const string RegionTypeIdName = "SharedModel.Meta.Stages.RegionTypeId";
    protected const string DifficultyIdName = "SharedModel.Meta.Stages.DifficultyId";
    protected const string AreaTypeIdName = "SharedModel.Meta.Stages.AreaTypeId";
    private const int DefaultMaxFights = 20;
    private const int MaxDefeats = 2;

    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(28);
    private static readonly TimeSpan ScreenWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BattleWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StepWait = TimeSpan.FromSeconds(20);
    private const string HeroIntroType = "Client.ViewModel.Contextes.HeroTypeInfoOverlayContext";

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        if (!GameAccess.IsInGame())
        {
            return new ChoreHandlerResult(false, "No player is logged in to the game yet");
        }

        // preview (with dryRun only): show the stage it would replay even when no quest asks for one
        var preview = Flag(parameters, "dryRun") && Flag(parameters, "preview");
        var target = await MainThread.RunAsync(() => Target(preview));
        if (target.Nothing != null)
        {
            return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = target.Nothing, gemsCollected = 0, details = target });
        }

        if (Flag(parameters, "dryRun"))
        {
            return new ChoreHandlerResult(true, null, new { outcome = "DryRun", gemsCollected = 0, details = target });
        }

        var maxFights = Number(parameters, "maxFights") ?? DefaultMaxFights;
        return ChoreJobs.Start(ChoreName, JobLimit, (report, token) => FightAll(target.Stage!, maxFights, report, token));
    }

    /// <summary>The open quests of QuestKinds and the stage to replay for them (main thread).</summary>
    private TargetInfo Target(bool preview)
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("no logged-in player state");
        var open = OpenQuests(userWrapper);
        var info = new TargetInfo { Quests = open.Select(q => $"{q.Description} ({q.Kind}, {q.State})").ToList() };
        if (open.Count == 0 && !preview)
        {
            info.Nothing = NoQuestReason;
            return info;
        }

        info.Stage = BestStage(userWrapper, info.Errors);
        if (info.Stage == null)
        {
            info.Nothing = NoStageReason;
        }

        return info;
    }

    /// <summary>Today's Daily quests a battle on the stage works on that are not completed yet.</summary>
    private List<DoDailyQuestsChoreHandler.DailyQuest> OpenQuests(object userWrapper) =>
        DoDailyQuestsChoreHandler.Today(userWrapper)
            .Where(q => QuestKinds.Contains(q.Kind) && q.State is "New" or "Active")
            .ToList();

    /// <summary>The game's StaticStageData.</summary>
    protected static object StageData()
    {
        var staticData = GetRequired(GameAccess.GetAppModel() ?? throw new GameStateException("no AppModel"), "StaticData");
        return Get(staticData, "StageData") ?? GetRequired(staticData, "Stages");
    }

    /// <summary>StaticStageData.BuildStageId, a static method, which Il2CppReflection.Call does not look for.</summary>
    protected static System.Reflection.MethodInfo BuildStageIdMethod(object stageData) =>
        stageData.GetType().GetMethod("BuildStageId",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        ?? throw new GameMemberMissingException("SharedModel.Meta.Stages.StaticStageData.BuildStageId");

    private async Task<ChoreHandlerResult> FightAll(StageInfo stage, int maxFights, Action<object> report, CancellationToken token)
    {
        var fights = new List<Fight>();
        var defeats = 0;
        string stopReason;

        var busy = await OnMainThread(() =>
        {
            var open = Screens.Active();
            return Screens.Find(open, BattleHudType) != null || Screens.Find(open, ResultDialogType) != null;
        }, token);
        if (busy)
        {
            return new ChoreHandlerResult(false, $"Raid is in a battle; {ChoreName} only starts from outside one");
        }

        var opened = await OpenTeamSelection(stage, token);
        if (opened != null)
        {
            return new ChoreHandlerResult(false, opened, new { stage = stage.ToString() });
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var left = await OnMainThread(() => OpenQuests(GameAccess.GetUserWrapper()!).Count);
            if (left == 0)
            {
                stopReason = $"the {ChoreName} Daily quests are done";
                break;
            }

            if (fights.Count >= maxFights)
            {
                stopReason = $"fought the {maxFights} fight(s) allowed";
                break;
            }

            if (defeats >= MaxDefeats)
            {
                stopReason = $"lost {defeats} fights";
                break;
            }

            Log($"fight {fights.Count + 1} on {stage}");
            var fight = await FightOne(stage, firstFight: fights.Count == 0, token);
            Log($"fight {fights.Count + 1}: {fight.Result ?? fight.Problem}");
            if (fight.Problem != null)
            {
                stopReason = fight.Problem;
                if (fights.Count == 0)
                {
                    await Leave();
                    return new ChoreHandlerResult(false, fight.Problem, new { stage = stage.ToString() });
                }

                break;
            }

            fights.Add(fight);
            report(new { stage = stage.ToString(), result = fight.Result });
            if (fight.Result != "Victory")
            {
                defeats++;
            }
        }

        await Leave();
        var questsLeft = await OnMainThread(() => OpenQuests(GameAccess.GetUserWrapper()!)
            .Select(q => q.Description).ToList());
        return new ChoreHandlerResult(true, null, new
        {
            outcome = fights.Count == 0 ? "NothingToDo" : "Success",
            reason = fights.Count == 0 ? stopReason : null,
            stopped = stopReason,
            stage = stage.ToString(),
            fights = fights.Select(f => f.Result),
            victories = fights.Count(f => f.Result == "Victory"),
            questsLeft,
            gemsCollected = 0
        });
    }

    /// <summary>Opens team selection for the stage; null when it is open and has a team ready.</summary>
    private async Task<string?> OpenTeamSelection(StageInfo stage, CancellationToken token)
    {
        Log($"opening team selection for {stage} (stage {stage.Id})");
        await OnMainThread(() =>
        {
            var stateType = GameAccess.FindGameType(TeamStateType) ?? throw new GameMemberMissingException($"type {TeamStateType}");
            var state = New(stateType);
            (stateType.GetProperty("StageId") ?? throw new GameMemberMissingException($"{TeamStateType}.StageId"))
                .SetValue(state, stage.Id);
            Screens.Open(TeamViewKey, state);
            return true;
        }, token);
        Log("asked Raid to open team selection");

        return await WaitFor(TeamDialogType, ScreenWait, token) == null
            ? $"the {ChoreName} team selection screen did not open (a popup may be in the way)"
            : null;
    }

    /// <summary>
    /// One battle: from team selection the first time, then from the result screen with quick restart. Ends on the
    /// result screen.
    /// </summary>
    private async Task<Fight> FightOne(StageInfo stage, bool firstFight, CancellationToken token)
    {
        var startProblem = await OnMainThread(() =>
        {
            var open = Screens.Active();
            if (!firstFight && Screens.Find(open, ResultDialogType) is { } result)
            {
                Call(result, "OnQuickRestartPressed");
                return null;
            }

            if (Screens.Find(open, TeamDialogType) is not { } dialog)
            {
                return $"the {ChoreName} team selection screen closed";
            }

            if (!Convert.ToBoolean(Screens.Value(dialog, "BattleButtonEnabled")) || !Convert.ToBoolean(Call(dialog, "HasSelectedHeroes")))
            {
                return $"the {ChoreName} team selection screen has no team ready (play the stage once in Raid to set a team)";
            }

            Call(dialog, "StartBattleClick");
            return null;
        });
        if (startProblem != null)
        {
            return new Fight(null, startProblem);
        }

        // The battle starts (the result screen of the last one goes away), or the game refuses with a message
        var startDeadline = DateTime.UtcNow + ScreenWait;
        string? start = null;
        while (start == null && DateTime.UtcNow < startDeadline)
        {
            token.ThrowIfCancellationRequested();
            start = await OnMainThread(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, Screens.MessageBoxType) is { } box)
                {
                    return "refused:" + Screens.DismissMessageBox(box);
                }

                return Screens.Find(open, BattleHudType) != null ? "started" : null;
            });
            if (start == null)
            {
                await Task.Delay(Poll, token);
            }
        }

        if (start == null)
        {
            return new Fight(null, $"the battle on {stage} did not start (energy may have run out)");
        }

        if (start.StartsWith("refused:"))
        {
            return new Fight(null, $"the game refused the battle on {stage}: {start["refused:".Length..]}");
        }

        // Battle on Auto -> result
        var deadline = DateTime.UtcNow + BattleWait;
        object? resultDialog = null;
        while (resultDialog == null && DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            resultDialog = await OnMainThread(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, ResultDialogType) is { } result && Screens.Find(open, BattleHudType) == null)
                {
                    return result;
                }

                // A stage that drops a champion the player collects shows that champion's info overlay after the
                // battle, over the result screen; closing it shows the result
                if (Screens.Find(open, HeroIntroType) is { } intro)
                {
                    Call(intro, "Close");
                    Log("closed the champion info overlay");
                    return null;
                }

                if (Screens.Find(open, BattleHudType) is { } hud
                    && !Convert.ToBoolean(Screens.Value(hud, "_isAutoEnabled"))
                    && Convert.ToBoolean(Screens.Value(hud, "_isAutoModeInteractable")))
                {
                    Call(hud, "OnChangeModeHit");
                }

                return null;
            });
            if (resultDialog == null)
            {
                await Task.Delay(Poll, token);
            }
        }

        if (resultDialog == null)
        {
            var screens = await OnMainThread(() => string.Join(", ", Screens.Active()
                .Select(v => v.ContextType[(v.ContextType.LastIndexOf('.') + 1)..])
                .Where(n => !n.EndsWith("NotificationsContext"))
                .Distinct()));
            return new Fight(null, $"the battle did not end within {BattleWait.TotalMinutes:0} minutes (open: {screens})");
        }

        // Let the result screen settle before reading it and before the next quick restart
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        return await OnMainThread(() =>
        {
            var dialog = Screens.Find(Screens.Active(), ResultDialogType);
            var value = dialog == null ? null : Screens.Value(dialog, "_battleResultType");
            var result = value == null ? "Unknown" : Convert.ToInt32(value) switch
            {
                1 => "Victory",
                2 => "Defeat",
                3 => "Draw",
                var other => $"Unknown({other})"
            };
            return new Fight(result, null);
        });
    }

    /// <summary>Closes the result screen or team selection, whichever is open.</summary>
    private async Task Leave()
    {
        for (var i = 0; i < 5; i++)
        {
            var closed = await OnMainThread(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, Screens.MessageBoxType) is { } box)
                {
                    Screens.DismissMessageBox(box);
                    return false;
                }

                if (Screens.Find(open, ResultDialogType) is { } result)
                {
                    Call(result, "Close");
                    return false;
                }

                if (Screens.Find(open, TeamDialogType) is { } dialog)
                {
                    Call(dialog, "Close");
                    return false;
                }

                return true;
            });
            if (closed)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    private async Task<object?> WaitFor(string contextType, TimeSpan wait, CancellationToken token)
    {
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var found = await OnMainThread(() =>
            {
                var open = Screens.Active();
                // The stage's champion is introduced first when it is one the player collects (seen live on a
                // stage that drops Spiritwalker); closing the overlay goes on to the screen asked for
                if (Screens.Find(open, HeroIntroType) is { } intro)
                {
                    Call(intro, "Close");
                    Log("closed the champion info overlay");
                    return null;
                }

                return Screens.Find(open, contextType);
            }, token);
            if (found != null)
            {
                return found;
            }

            await Task.Delay(Poll, token);
        }

        return null;
    }

    /// <summary>
    /// Main-thread work that gives up after <see cref="StepWait"/> and on cancellation, so a step the game never
    /// gets to cannot hold the job forever.
    /// </summary>
    private async Task<T> OnMainThread<T>(Func<T> work, CancellationToken token = default)
    {
        var task = MainThread.RunAsync(work);
        var finished = await Task.WhenAny(task, Task.Delay(StepWait, token));
        token.ThrowIfCancellationRequested();
        if (finished != task)
        {
            throw new GameStateException($"Raid did not get to a step within {StepWait.TotalSeconds:0} seconds");
        }

        return await task;
    }

    private void Log(string message) => RaiderPlugin.Log.LogInfo($"{ChoreName}: {message}");

    private static bool Flag(Dictionary<string, object>? parameters, string name) =>
        parameters != null && parameters.TryGetValue(name, out var value)
        && value switch { bool b => b, JsonElement { ValueKind: JsonValueKind.True } => true, _ => false };

    private static int? Number(Dictionary<string, object>? parameters, string name) =>
        parameters != null && parameters.TryGetValue(name, out var value)
            ? value switch
            {
                int i => i,
                long l => (int)l,
                JsonElement { ValueKind: JsonValueKind.Number } e => e.GetInt32(),
                _ => null
            }
            : null;

    private sealed class TargetInfo
    {
        public List<string> Quests { get; init; } = new();
        public string? Nothing { get; set; }
        public StageInfo? Stage { get; set; }
        public string? StageName => Stage?.ToString();
        public List<string> Errors { get; } = new();
    }

    /// <summary>A stage: its id, where it is (such as "Hard 9" or "Dragon's Lair Normal") and its number.</summary>
    internal sealed record StageInfo(int Id, string Place, int Number, int Rank)
    {
        public override string ToString() => $"{Place}-{Number}";
    }

    private sealed record Fight(string? Result, string? Problem);
}
