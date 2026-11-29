namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Campaign: when today's Daily quests ask for Campaign stages (ClearScenario), Campaign bosses
/// (DefeatStoryBoss) or spent energy (UseEnergy), replays the hardest Campaign boss stage the player has already
/// beaten with 3 stars, on Auto with the last team, until those quests are completed. It spends energy only, and
/// nothing when no such quest is open.
/// <para>
/// Game side: stages are <c>StaticData.StageData</c> (StaticStageData): <c>BuildStageId(AreaTypeId.Story, RegionTypeId,
/// DifficultyId, number)</c> gives a stage's id (number 1 to 7; <c>StageIds(region, difficulty)</c> throws "Collection
/// was modified" on build 11.95), <c>GetStageById(id, false)</c> the Stage (<c>HasBoss</c>). The player's results
/// are <c>UserWrapper.Stages.IsPassed(stageId)</c> and <c>GetStars(stageId)</c>.
/// Campaign regions are RegionTypeId Region1 … Region12; difficulties Normal, Hard, Brutal, Insane.
/// </para>
/// <para>
/// Screens: <c>Routing.Open(ViewKey.HeroesSelectionDialogToStory, HeroesSelectionPveDialogContext.State{StageId})</c>
/// opens team selection for the stage (as a quest's Go button does), the last team already in place.
/// <c>StartBattleClick()</c> starts the battle (the HUD's Auto is switched on), and the result is
/// <c>BattleFinishStorylineDialogContext</c>; <c>OnQuickRestartPressed()</c> plays the stage again,
/// <c>Close()</c> leaves. A refusal (such as too little energy) comes as a message box.
/// </para>
/// <para>
/// Runs as a job. Parameters: <c>dryRun</c>, <c>maxFights</c> (default 20).
/// </para>
/// </summary>
internal sealed class PlayCampaignChoreHandler : IChoreHandler
{
    private const string ChoreName = "Play Campaign";

    private const string TeamDialogType = "Client.ViewModel.Contextes.HeroesSelectionDialog.HeroesSelectionPveDialogContext";
    private const string TeamStateType = TeamDialogType + "+State";
    private const string ResultDialogType = "Client.ViewModel.Contextes.BattleFinishDialog.BattleFinishStorylineDialogContext";
    private const string BattleHudType = "ECS.ViewModel.BattleHUDContext";
    private const string RegionTypeIdName = "SharedModel.Meta.Stages.RegionTypeId";
    private const string DifficultyIdName = "SharedModel.Meta.Stages.DifficultyId";
    private const string AreaTypeIdName = "SharedModel.Meta.Stages.AreaTypeId";
    private const int StagesPerRegion = 7;

    /// <summary>The Daily quest kinds a Campaign battle makes progress on.</summary>
    internal static readonly string[] QuestKinds = { "ClearScenario", "DefeatStoryBoss", "UseEnergy" };

    private static readonly string[] CampaignDifficulties = { "Normal", "Hard", "Brutal", "Insane" };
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

        var target = await MainThread.RunAsync(Target);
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

    /// <summary>The open Campaign quests and the stage to replay for them (main thread).</summary>
    private static TargetInfo Target()
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("no logged-in player state");
        var open = OpenQuests(userWrapper);
        var info = new TargetInfo { Quests = open.Select(q => $"{q.Description} ({q.Kind}, {q.State})").ToList() };
        if (open.Count == 0)
        {
            info.Nothing = "NoCampaignQuest";
            return info;
        }

        info.Stage = BestStage(userWrapper, info.Errors);
        if (info.Stage == null)
        {
            info.Nothing = "NoThreeStarBossStage";
        }

        return info;
    }

    /// <summary>Today's Daily quests a Campaign battle works on that are not completed yet.</summary>
    private static List<DoDailyQuestsChoreHandler.DailyQuest> OpenQuests(object userWrapper) =>
        DoDailyQuestsChoreHandler.Today(userWrapper)
            .Where(q => QuestKinds.Contains(q.Kind) && q.State is "New" or "Active")
            .ToList();

    /// <summary>
    /// The hardest Campaign boss stage beaten with 3 stars: highest difficulty, then region, then stage number.
    /// </summary>
    private static StageInfo? BestStage(object userWrapper, List<string> errors)
    {
        var stageData = StageData();
        var stats = GetRequired(userWrapper, "Stages");
        var regionType = GameAccess.FindGameType(RegionTypeIdName) ?? throw new GameMemberMissingException($"type {RegionTypeIdName}");
        var difficultyType = GameAccess.FindGameType(DifficultyIdName) ?? throw new GameMemberMissingException($"type {DifficultyIdName}");
        var story = Enum.Parse(
            GameAccess.FindGameType(AreaTypeIdName) ?? throw new GameMemberMissingException($"type {AreaTypeIdName}"), "Story");
        // A static method, which Il2CppReflection.Call does not look for
        var buildStageId = stageData.GetType().GetMethod("BuildStageId",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new GameMemberMissingException("SharedModel.Meta.Stages.StaticStageData.BuildStageId");
        StageInfo? best = null;
        for (var d = 0; d < CampaignDifficulties.Length; d++)
        {
            var difficulty = Enum.Parse(difficultyType, CampaignDifficulties[d]);
            for (var region = 1; region <= 12; region++)
            {
                var regionId = Enum.Parse(regionType, $"Region{region}");
                // StageIds(region, difficulty) throws "Collection was modified" on build 11.95, so the ids are built
                // the game's own way instead: a Campaign region has stages 1 to 7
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

                        var candidate = new StageInfo(stageId, CampaignDifficulties[d], region, number, d);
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

    private static object StageData()
    {
        var staticData = GetRequired(GameAccess.GetAppModel() ?? throw new GameStateException("no AppModel"), "StaticData");
        return Get(staticData, "StageData") ?? GetRequired(staticData, "Stages");
    }

    private static async Task<ChoreHandlerResult> FightAll(StageInfo stage, int maxFights, Action<object> report, CancellationToken token)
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
            return new ChoreHandlerResult(false, "Raid is in a battle; Play Campaign only starts from outside one");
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
                stopReason = "the Campaign Daily quests are done";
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
    private static async Task<string?> OpenTeamSelection(StageInfo stage, CancellationToken token)
    {
        Log($"opening team selection for {stage} (stage {stage.Id})");
        await OnMainThread(() =>
        {
            var stateType = GameAccess.FindGameType(TeamStateType) ?? throw new GameMemberMissingException($"type {TeamStateType}");
            var state = New(stateType);
            (stateType.GetProperty("StageId") ?? throw new GameMemberMissingException($"{TeamStateType}.StageId"))
                .SetValue(state, stage.Id);
            Screens.Open("HeroesSelectionDialogToStory", state);
            return true;
        }, token);
        Log("asked Raid to open team selection");

        return await WaitFor(TeamDialogType, ScreenWait, token) == null
            ? "the Campaign team selection screen did not open (a popup may be in the way)"
            : null;
    }

    /// <summary>
    /// One battle: from team selection the first time, then from the result screen with quick restart. Ends on the
    /// result screen.
    /// </summary>
    private static async Task<Fight> FightOne(StageInfo stage, bool firstFight, CancellationToken token)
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
                return "the Campaign team selection screen closed";
            }

            if (!Convert.ToBoolean(Screens.Value(dialog, "BattleButtonEnabled")) || !Convert.ToBoolean(Call(dialog, "HasSelectedHeroes")))
            {
                return "the Campaign team selection screen has no team ready (play the stage once in Raid to set a team)";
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
    private static async Task Leave()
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

    private static async Task<object?> WaitFor(string contextType, TimeSpan wait, CancellationToken token)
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
    private static async Task<T> OnMainThread<T>(Func<T> work, CancellationToken token = default)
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

    private static void Log(string message) => RaiderPlugin.Log.LogInfo($"{ChoreName}: {message}");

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

    /// <summary>A Campaign stage: difficulty, region (chapter) and stage number.</summary>
    internal sealed record StageInfo(int Id, string Difficulty, int Region, int Number, int DifficultyIndex)
    {
        public int Rank => DifficultyIndex * 10000 + Region * 100 + Number;
        public override string ToString() => $"{Difficulty} {Region}-{Number}";
    }

    private sealed record Fight(string? Result, string? Problem);
}
