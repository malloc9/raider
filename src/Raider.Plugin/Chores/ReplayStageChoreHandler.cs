namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// A Chore that replays PvE stages the player has beaten, on Auto with the last team. Two kinds:
/// <list type="bullet">
/// <item>For today's Daily quests (Play Campaign, Play Dungeons): when a quest of its kinds is open, it replays one
/// stage (<see cref="BestStage"/>) until those quests are completed. It spends energy only, and nothing when no such
/// quest is open.</item>
/// <item>Spending keys (<see cref="SpendsKeys"/>; see <see cref="SpendKeysChoreHandler"/>): it replays each stage of
/// <see cref="StagesToPlay"/> while that stage's keys last. A stage that cannot be played goes on to the next one.</item>
/// </list>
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
/// energy) comes as a message box; a champion's info overlay after a battle is closed. Before each battle the player's
/// resources are checked against the battle's price (team selection's <c>StartPrice</c>, read once per stage, and
/// <c>Account.IsEnough</c>): a player out of energy stops the stage cleanly instead of a battle failing to start.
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

    /// <summary>True for a Chore that spends keys: it plays while keys last instead of while quests are open.</summary>
    protected virtual bool SpendsKeys => false;

    /// <summary>Why there is nothing to do when no stage has keys left (key-spending Chores).</summary>
    protected virtual string NoKeysReason => "NoKeysLeft";

    /// <summary>The keys left for a stage (main thread; key-spending Chores).</summary>
    protected virtual double KeysLeft(object userWrapper, StageInfo stage) => 0;

    /// <summary>The stages to play, in order (main thread): by default the one <see cref="BestStage"/> picks.</summary>
    protected virtual List<StageInfo> StagesToPlay(object userWrapper, List<string> errors) =>
        BestStage(userWrapper, errors) is { } stage ? new List<StageInfo> { stage } : new List<StageInfo>();

    private const string PveTeamDialogType = "Client.ViewModel.Contextes.HeroesSelectionDialog.HeroesSelectionPveDialogContext";

    /// <summary>The team selection screen's context type.</summary>
    protected virtual string TeamDialogType => PveTeamDialogType;

    /// <summary>The State type that opens team selection for a stage (it has a <c>StageId</c>).</summary>
    protected virtual string TeamStateType => PveTeamDialogType + "+State";
    private const string BattleHudType = "ECS.ViewModel.BattleHUDContext";
    protected const string RegionTypeIdName = "SharedModel.Meta.Stages.RegionTypeId";
    protected const string DifficultyIdName = "SharedModel.Meta.Stages.DifficultyId";
    protected const string AreaTypeIdName = "SharedModel.Meta.Stages.AreaTypeId";
    private const string ReopenTeamSelection = "reopen team selection";
    private const int MaxDefeats = 2;

    private static readonly TimeSpan ScreenWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BattleWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StepWait = TimeSpan.FromSeconds(20);
    private const string HeroIntroType = "Client.ViewModel.Contextes.HeroTypeInfoOverlayContext";
    private const string PauseDialogType = "Client.ViewModel.Contextes.BattlePauseDialogContext";
    private static readonly TimeSpan GiveUpWait = TimeSpan.FromSeconds(30);

    /// <summary>A fight given up because it was still going at the time limit: the team is too strong for now.</summary>
    private const string TooStrong = "TooStrong";

    /// <summary>
    /// Give up a battle still going after the time limit, as too strong for the team, and go on with the next stage;
    /// otherwise the Chore stops on it (and leaves it running).
    /// </summary>
    protected virtual bool GivesUpSlowBattles => false;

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
            Log($"nothing to do ({target.Nothing})");
            return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = target.Nothing, gemsCollected = 0, details = target });
        }

        if (Flag(parameters, "dryRun"))
        {
            // probeTeam (with dryRun only): open team selection, cut the team down as a battle would, report it, leave
            var team = Flag(parameters, "probeTeam") && target.Stage is { MaxChampions: not null } probed
                ? await ProbeTeam(probed)
                : null;
            return new ChoreHandlerResult(true, null, new { outcome = "DryRun", gemsCollected = 0, details = target, team });
        }

        var maxFights = Number(parameters, "maxFights") ?? DefaultMaxFights;
        return ChoreJobs.Start(ChoreName, JobLimit, (report, token) => FightAll(target.Stages, maxFights, report, token));
    }

    /// <summary>The open quests of QuestKinds and the stage to replay for them (main thread).</summary>
    /// <summary>The most fights in one Run, unless the request sets maxFights.</summary>
    protected virtual int DefaultMaxFights => 20;

    /// <summary>
    /// Stop after this many wins in a row that change nothing in <see cref="OpenQuests"/>, or null never to (a quest
    /// whose lines do not show its progress). The game may not be counting the battles at all.
    /// </summary>
    protected virtual int? WinsWithoutProgressLimit => null;

    /// <summary>How long the fights may take before the job is stopped.</summary>
    protected virtual TimeSpan JobLimit => TimeSpan.FromMinutes(28);

    private TargetInfo Target(bool preview)
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("no logged-in player state");
        if (SpendsKeys)
        {
            return KeysTarget(userWrapper, preview);
        }

        var open = OpenQuests(userWrapper);
        var info = new TargetInfo { Quests = open };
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
        else
        {
            info.Stages.Add(info.Stage);
        }

        return info;
    }

    /// <summary>The stages to play and the keys each has (main thread; key-spending Chores).</summary>
    private TargetInfo KeysTarget(object userWrapper, bool preview)
    {
        var info = new TargetInfo();
        var stages = StagesToPlay(userWrapper, info.Errors);
        if (stages.Count == 0)
        {
            info.Nothing = NoStageReason;
            return info;
        }

        foreach (var stage in stages)
        {
            var keys = KeysLeft(userWrapper, stage);
            info.Keys[stage.ToString()] = keys;
            var open = IsOpenToday(stage, info.Errors);
            if (!open)
            {
                info.Closed.Add(stage.ToString());
            }

            if ((keys >= 1 && open) || preview)
            {
                info.Stages.Add(stage);
            }
        }

        info.Stage = info.Stages.FirstOrDefault();
        if (info.Stages.Count == 0)
        {
            // keys left, but every stage that could spend them is in a region closed today
            info.Nothing = info.Closed.Any(s => info.Keys[s] >= 1) ? "NoBeatenStageOpenToday" : NoKeysReason;
        }

        return info;
    }

    /// <summary>
    /// The highest stage beaten in one place (an area, region and difficulty), walking stage numbers from 1 until a
    /// stage does not exist (main thread). <paramref name="include"/> can leave stages out (such as boss floors).
    /// </summary>
    protected static StageInfo? HighestPassed(
        object area, object region, object difficulty, string place, int maxNumber, int rankBase,
        List<string> errors, Func<object, int, bool>? include = null, int keyResource = 0)
    {
        var stageData = StageData();
        var stats = GetRequired(GameAccess.GetUserWrapper()!, "Stages");
        var buildStageId = BuildStageIdMethod(stageData);
        StageInfo? best = null;
        for (var number = 1; number <= maxNumber; number++)
        {
            var step = "BuildStageId";
            try
            {
                var stageId = Convert.ToInt32(buildStageId.Invoke(null, new[] { area, region, difficulty, (object)number }));
                step = "GetStageById";
                var stage = Call(stageData, "GetStageById", stageId, false);
                if (stage == null)
                {
                    break;
                }

                step = "IsPassed";
                if (!Convert.ToBoolean(Call(stats, "IsPassed", stageId)) || (include != null && !include(stage, number)))
                {
                    continue;
                }

                best = new StageInfo(stageId, place, number, rankBase + number) { KeyResource = keyResource };
            }
            catch (Exception ex)
            {
                if (errors.Count < 5)
                {
                    errors.Add($"{place} {number} {step}: {ex.GetBaseException().Message.Split('\n')[0]}");
                }

                break;
            }
        }

        return best;
    }

    /// <summary>
    /// The beaten stages of an area, read from the game's full stage list (StaticStageData.Stages), for areas whose
    /// ids BuildStageId does not give and whose StageIds list cannot be walked (Faction Wars) (main thread).
    /// </summary>
    protected static List<PassedStage> PassedStagesInArea(object area, List<string> errors)
    {
        var stageData = StageData();
        var stats = GetRequired(GameAccess.GetUserWrapper()!, "Stages");
        var areaId = Convert.ToInt32(area);
        var passed = new List<PassedStage>();
        foreach (var stage in Items(GetRequired(stageData, "Stages")).ToList())
        {
            try
            {
                if (Convert.ToInt32(GetRequired(GetRequired(stage, "Area"), "Id")) != areaId)
                {
                    continue;
                }

                var stageId = Convert.ToInt32(GetRequired(stage, "Id"));
                if (!Convert.ToBoolean(Call(stats, "IsPassed", stageId)))
                {
                    continue;
                }

                passed.Add(new PassedStage(
                    stageId,
                    Convert.ToInt32(GetRequired(GetRequired(stage, "Region"), "Id")),
                    Convert.ToInt32(GetRequired(stage, "Difficulty")),
                    Convert.ToInt32(GetRequired(stage, "Number"))));
            }
            catch (Exception ex)
            {
                if (errors.Count < 5)
                {
                    errors.Add($"stage list: {ex.GetBaseException().Message.Split('\n')[0]}");
                }
            }
        }

        return passed;
    }

    /// <summary>A beaten stage: its id, RegionTypeId, DifficultyId and number in the region.</summary>
    protected sealed record PassedStage(int Id, int Region, int Difficulty, int Number);

    /// <summary>
    /// Whether the stage's region is open today: a region with OpenDays (a Fortress region, a Faction Wars Crypt) opens
    /// on those weekdays only, by UTC, the game's day. A region without them, or one that cannot be read, counts as
    /// open (main thread).
    /// </summary>
    protected static bool IsOpenToday(StageInfo stage, List<string> errors)
    {
        try
        {
            var gameStage = Call(StageData(), "GetStageById", stage.Id, false);
            var condition = gameStage == null ? null : Get(GetRequired(gameStage, "Region"), "Condition");
            var days = Items(condition == null ? null : Get(condition, "OpenDays"))
                .Select(day => day is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase boxed ? boxed.Unbox<int>() : Convert.ToInt32(day))
                .ToList();
            return days.Count == 0 || days.Contains((int)DateTime.UtcNow.DayOfWeek);
        }
        catch (Exception ex)
        {
            if (errors.Count < 5)
            {
                errors.Add($"{stage} open days: {ex.GetBaseException().Message.Split('\n')[0]}");
            }

            return true;
        }
    }

    /// <summary>How much of a resource (a SharedModel.Meta.Account.ResourceTypeId value) the player has (main thread).</summary>
    protected static double ResourceAmount(object userWrapper, int resourceTypeId)
    {
        var account = GetRequired(GetRequired(userWrapper, "Account"), "AccountData");
        return Items(Get(GetRequired(account, "Resources"), "RawValues"))
            .Where(entry => Convert.ToInt32(Get(entry, "Key")) == resourceTypeId)
            .Sum(entry => Convert.ToDouble(Get(entry, "Value")));
    }

    /// <summary>A game enum value by name.</summary>
    protected static object GameEnum(string typeName, string name) =>
        Enum.Parse(GameAccess.FindGameType(typeName) ?? throw new GameMemberMissingException($"type {typeName}"), name);

    /// <summary>
    /// The quests not completed yet that a battle on the stage works on, one line each (main thread): today's Daily
    /// quests of <see cref="QuestKinds"/>, plus whatever a Chore adds (Play Dungeons adds Advanced quests). The
    /// fights go on while this is not empty.
    /// </summary>
    protected virtual List<string> OpenQuests(object userWrapper) =>
        DoDailyQuestsChoreHandler.Today(userWrapper)
            .Where(q => QuestKinds.Contains(q.Kind) && q.State is "New" or "Active")
            .Select(q => $"{q.Description} ({q.Kind}, {q.State})")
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

    private async Task<ChoreHandlerResult> FightAll(List<StageInfo> stages, int maxFights, Action<object> report, CancellationToken token)
    {
        var fights = new List<(StageInfo Stage, Fight Fight)>();
        var problems = new List<string>();
        var stops = new List<string>();

        var busy = await OnMainThread(() =>
        {
            var open = Screens.Active();
            return Screens.Find(open, BattleHudType) != null || Screens.Find(open, ResultDialogType) != null;
        }, token);
        if (busy)
        {
            return new ChoreHandlerResult(false, $"Raid is in a battle; {ChoreName} only starts from outside one");
        }

        var outOfFights = false;
        foreach (var top in stages)
        {
            // A lost fight on a stage with an easier one moves down to it (see StageLadder)
            for (StageInfo? stage = top; stage != null && !outOfFights;)
            {
                token.ThrowIfCancellationRequested();
                if (fights.Count >= maxFights)
                {
                    // the stage that used the last fight already says so
                    var allowed = $"fought the {maxFights} fight(s) allowed";
                    if (!stops.Any(s => s.EndsWith(allowed)))
                    {
                        stops.Add(allowed);
                    }

                    outOfFights = true;
                    break;
                }

                // A key-spending Chore checks the stage's keys first: an earlier stage may have used keys it shares
                var current = stage;
                if (SpendsKeys && await OnMainThread(() => KeysLeft(GameAccess.GetUserWrapper()!, current), token) < 1)
                {
                    break;
                }

                var opened = await OpenTeamSelection(stage, token);
                if (opened != null)
                {
                    if (!SpendsKeys)
                    {
                        return new ChoreHandlerResult(false, opened, new { stage = stage.ToString() });
                    }

                    problems.Add($"{stage}: {opened}");
                    await Leave();
                    break;
                }

                var stop = await FightStage(stage, fights, maxFights, report, token);
                if (stop.Failure != null)
                {
                    return stop.Failure;
                }

                if (stop.Problem != null)
                {
                    problems.Add($"{stage}: {stop.Problem}");
                }

                var next = stop.Lost ? stage.Easier : null;
                stops.Add(SpendsKeys
                    ? $"{stage}: {stop.Reason}{(next != null ? $", dropping to {next}" : "")}"
                    : stop.Reason);
                if (next != null)
                {
                    Log($"lost on {stage}; dropping to {next}");
                }

                await Leave();
                stage = next;
            }

            if (outOfFights)
            {
                break;
            }
        }

        var stopReason = stops.Count == 0 ? "no stage had keys left" : string.Join("; ", stops);
        Log($"{fights.Count} fight(s), {fights.Count(f => f.Fight.Result == "Victory")} won, stopped: {stopReason}");
        if (SpendsKeys && fights.Count == 0 && problems.Count > 0)
        {
            return new ChoreHandlerResult(false, string.Join("; ", problems), new { stages = stages.Select(s => s.ToString()) });
        }

        var questsLeft = SpendsKeys
            ? null
            : await OnMainThread(() => OpenQuests(GameAccess.GetUserWrapper()!));
        return new ChoreHandlerResult(true, null, new
        {
            outcome = fights.Count == 0 ? "NothingToDo" : "Success",
            reason = fights.Count == 0 ? stopReason : null,
            stopped = stopReason,
            stage = string.Join(", ", fights.Select(f => f.Stage.ToString()).Distinct().DefaultIfEmpty(stages.FirstOrDefault()?.ToString() ?? "")),
            fights = fights.Select(f => f.Fight.Result),
            victories = fights.Count(f => f.Fight.Result == "Victory"),
            problems,
            questsLeft,
            gemsCollected = 0
        });
    }

    /// <summary>
    /// Replays one stage from its open team selection until its quests are done or its keys run out, the fight limit
    /// is reached, or <see cref="MaxDefeats"/> fights are lost.
    /// </summary>
    private async Task<StageStop> FightStage(
        StageInfo stage, List<(StageInfo Stage, Fight Fight)> fights, int maxFights, Action<object> report, CancellationToken token)
    {
        var fought = 0;
        var defeats = 0;
        var winsWithoutProgress = 0;
        string? lastProgress = null;
        double? keysBeforeWin = null;
        // What one battle costs, read once from the open team selection (later battles restart from the result screen)
        var price = await OnMainThread(StartPrice, token);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!SpendsKeys)
            {
                var open = await OnMainThread(() => OpenQuests(GameAccess.GetUserWrapper()!));
                if (open.Count == 0)
                {
                    return new StageStop($"the {ChoreName} quests are done");
                }

                // Wins that leave the quests exactly as they were are not counting: replaying would never end them
                var progress = string.Join("\n", open);
                if (WinsWithoutProgressLimit is { } limit)
                {
                    winsWithoutProgress = progress == lastProgress ? winsWithoutProgress : 0;
                    if (winsWithoutProgress >= limit)
                    {
                        return new StageStop($"{winsWithoutProgress} win(s) made no progress on {open[0]}");
                    }
                }

                lastProgress = progress;
            }
            else
            {
                var keys = await OnMainThread(() => KeysLeft(GameAccess.GetUserWrapper()!, stage), token);
                if (keys < 1)
                {
                    return new StageStop("no keys left");
                }

                // A won fight that used none of the keys being spent costs something else (or nothing): replaying
                // it would never end on keys, so stop rather than play up to the fight limit
                if (keysBeforeWin is { } before && keys >= before)
                {
                    return new StageStop($"the last win used none of its keys ({keys:0.##} left)");
                }
            }

            if (fights.Count >= maxFights)
            {
                return new StageStop($"fought the {maxFights} fight(s) allowed");
            }

            if (defeats >= StageLadder.DefeatsAllowed(stage.Easier != null, MaxDefeats))
            {
                return new StageStop(defeats == 1 ? "lost a fight" : $"lost {defeats} fights", Lost: true);
            }

            // Out of energy (or keys) is where the Chore stops, not a battle that fails to start
            if (price != null
                && StartPriceCheck.StopReason(await OnMainThread(() => CanPay(price), token), ResourcesPrice.Describe(price)) is { } broke)
            {
                return new StageStop(broke);
            }

            var keysBeforeFight = SpendsKeys ? await OnMainThread(() => KeysLeft(GameAccess.GetUserWrapper()!, stage), token) : 0;
            Log($"fight {fought + 1} on {stage}");
            var fight = await FightOne(stage, firstFight: fought == 0, token);
            Log($"fight {fought + 1}: {fight.Result ?? fight.Problem}");
            if (fight.Problem != null)
            {
                // A Daily-quest Chore that cannot fight at all has failed, as it always has
                if (!SpendsKeys && fights.Count == 0)
                {
                    await Leave();
                    return new StageStop(fight.Problem, Failure: new ChoreHandlerResult(false, fight.Problem, new { stage = stage.ToString() }));
                }

                return new StageStop(fight.Problem, Problem: fought == 0 ? fight.Problem : null);
            }

            fought++;
            fights.Add((stage, fight));
            report(new { stage = stage.ToString(), result = fight.Result });
            if (fight.Result == TooStrong)
            {
                // Replaying would only run into the time limit again; a lower stage, if any, comes next (see StageLadder)
                return new StageStop($"too strong for now (the battle was still going after {BattleWait.TotalMinutes:0} minutes and was given up)",
                    Lost: true);
            }

            if (fight.Result != "Victory")
            {
                defeats++;
                keysBeforeWin = null;
            }
            else
            {
                winsWithoutProgress++;
            }

            if (fight.Result == "Victory" && SpendsKeys)
            {
                keysBeforeWin = keysBeforeFight;
            }
        }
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
                try
                {
                    Call(result, "OnQuickRestartPressed");
                    return null;
                }
                catch (GameMemberMissingException)
                {
                    // A result screen without quick restart: back to team selection for the next fight
                    Call(result, "Close");
                    return ReopenTeamSelection;
                }
            }

            if (Screens.Find(open, TeamDialogType) is not { } dialog)
            {
                return $"the {ChoreName} team selection screen closed";
            }

            if (!Convert.ToBoolean(Screens.Value(dialog, "BattleButtonEnabled")) || !Convert.ToBoolean(Call(dialog, "HasSelectedHeroes")))
            {
                return $"the {ChoreName} team selection screen has no team ready (play the stage once in Raid to set a team)";
            }

            if (stage.MaxChampions is { } most && TrimTeam(dialog, most) is { } trimProblem)
            {
                return trimProblem;
            }

            Call(dialog, "StartBattleClick");
            return null;
        });
        if (startProblem == ReopenTeamSelection)
        {
            await Leave();
            var reopened = await OpenTeamSelection(stage, token);
            return reopened != null ? new Fight(null, reopened) : await FightOne(stage, firstFight: true, token);
        }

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

        var endedMeanwhile = false;
        if (resultDialog == null && GivesUpSlowBattles)
        {
            Log($"the battle on {stage} is still going after {BattleWait.TotalMinutes:0} minutes; giving it up");
            var givenUp = await GiveUp(token);
            if (givenUp == true)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                return new Fight(TooStrong, null);
            }

            // It ended by itself meanwhile: its own result counts
            endedMeanwhile = givenUp == false;
        }

        if (resultDialog == null && !endedMeanwhile)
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

    /// <summary>
    /// Takes champions off the open team selection until at most <paramref name="most"/> are on it, the weakest
    /// (by power) first, as tapping their slots would (main thread). Null when the team is ready, else why not.
    /// </summary>
    private string? TrimTeam(object dialog, int most)
    {
        // The list hands out its slots as IContext proxies; their HeroId is on the real HeroSlotContext
        var slots = Items(Get(GetRequired(dialog, "MySquad"), "Squad")).Select(AsRealType).ToList();
        var filled = slots
            .Select(slot => (Slot: slot, HeroId: Convert.ToInt32(Get(slot, "HeroId") ?? 0)))
            .Where(s => s.HeroId > 0 && Convert.ToBoolean(Get(s.Slot, "Filled")))
            .ToList();
        if (filled.Count > most)
        {
            var heroes = GetRequired(GameAccess.GetUserWrapper()!, "Heroes");
            foreach (var weak in filled.OrderByDescending(s => PowerOf(heroes, s.HeroId)).Skip(most))
            {
                Call(weak.Slot, "Clear");
            }

            try
            {
                Call(dialog, "UpdateSelection");
            }
            catch (GameMemberMissingException)
            {
                // a team screen without it refreshes on its own
            }
        }

        var selected = Items(Call(dialog, "SelectedHeroIds")).Count();
        if (selected == 0)
        {
            return $"the {ChoreName} team selection screen has no team ready (play the stage once in Raid to set a team)";
        }

        return selected > most
            ? $"could not take the team down to {most} champions for the stars ({selected} still on it)"
            : null;
    }

    private static double PowerOf(object heroes, int heroId)
    {
        var hero = Call(heroes, "GetHero", heroId);
        return hero != null && NullableField(hero, "Power") is { } power ? Convert.ToDouble(power) : 0;
    }

    /// <summary>For a dry run: the team a battle on the stage would take, and the stars the game says it can earn.</summary>
    private async Task<object> ProbeTeam(StageInfo stage)
    {
        var opened = await OpenTeamSelection(stage, CancellationToken.None);
        if (opened != null)
        {
            return new { problem = opened };
        }

        try
        {
            return await OnMainThread(() =>
            {
                var dialog = Screens.Find(Screens.Active(), TeamDialogType) ?? throw new GameStateException("team selection closed");
                var before = Items(Call(dialog, "SelectedHeroIds")).Count();
                var problem = TrimTeam(dialog, stage.MaxChampions!.Value);
                var after = Items(Call(dialog, "SelectedHeroIds")).Select(id => Convert.ToInt32(id)).ToList();
                var stats = GetRequired(GameAccess.GetUserWrapper()!, "Stages");
                var stars = Enumerable.Range(1, 5)
                    .ToDictionary(n => $"{n} champions, none lost", n => Call(stats, "CalcStoryStars", 60f, n, 0, true)?.ToString());
                var conditions = Items(Get(dialog, "_starsCondition")).Select(AsRealType)
                    .Select(c => Screens.Value(c, "_condition")?.ToString())
                    .ToList();
                return (object)new { before, after, problem, starsByTeamSize = stars, starConditions = conditions };
            });
        }
        finally
        {
            await Leave();
        }
    }

    /// <summary>
    /// The price of a battle on the stage whose team selection is open (<c>StartPrice</c>, energy for Campaign,
    /// Dungeons and the like); null when it cannot be read (main thread).
    /// </summary>
    private object? StartPrice()
    {
        try
        {
            return Screens.Find(Screens.Active(), TeamDialogType) is { } dialog ? Get(dialog, "StartPrice") : null;
        }
        catch (Exception ex)
        {
            Log($"could not read the battle's price: {ex.GetBaseException().Message.Split('\n')[0]}");
            return null;
        }
    }

    /// <summary>Whether the player has <paramref name="price"/>; null when the game could not tell (main thread).</summary>
    private bool? CanPay(object price)
    {
        try
        {
            return Convert.ToBoolean(Call(GetRequired(GameAccess.GetUserWrapper()!, "Account"), "IsEnough", price));
        }
        catch (Exception ex)
        {
            Log($"could not tell whether the battle's price can be paid: {ex.GetBaseException().Message.Split('\n')[0]}");
            return null;
        }
    }

    /// <summary>
    /// Gives up the running battle the way the player would: the battle screen's pause button, then the pause dialog's
    /// give-up (<c>CancelBattle()</c>, what its confirmation runs). True once it is given up and over; false when it
    /// ended by itself before it could be; null when it could not be given up.
    /// </summary>
    private async Task<bool?> GiveUp(CancellationToken token)
    {
        var deadline = DateTime.UtcNow + GiveUpWait;
        var gaveUp = false;
        DateTime? pausedAt = null;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var ended = await OnMainThread(() =>
            {
                var open = Screens.Active();
                var hud = Screens.Find(open, BattleHudType);
                var pause = Screens.Find(open, PauseDialogType);
                var result = Screens.Find(open, ResultDialogType);
                switch (GiveUpStep.Next(hud != null, pause != null, result != null, gaveUp, DateTime.UtcNow - pausedAt))
                {
                    case GiveUpStep.Step.Ended:
                        return true;
                    case GiveUpStep.Step.GiveUp:
                        Call(pause!, "CancelBattle");
                        Log("gave the battle up");
                        gaveUp = true;
                        break;
                    case GiveUpStep.Step.Pause:
                        Call(hud!, "OnPauseClick");
                        pausedAt = DateTime.UtcNow;
                        break;
                }

                return false;
            });
            if (ended)
            {
                return gaveUp;
            }

            await Task.Delay(Poll, token);
        }

        Log("the battle could not be given up");
        return null;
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
        public List<StageInfo> Stages { get; } = new();
        public Dictionary<string, double> Keys { get; } = new();
        public List<string> Closed { get; } = new();
        public List<string> Errors { get; } = new();
    }

    /// <summary>A stage: its id, where it is (such as "Hard 9" or "Dragon's Lair Normal") and its number.</summary>
    internal sealed record StageInfo(int Id, string Place, int Number, int Rank)
    {
        /// <summary>The key resource (a ResourceTypeId value) a battle on the stage costs, for key-spending Chores.</summary>
        public int KeyResource { get; init; }

        /// <summary>
        /// The most champions to take into the battle, or null for the whole last team. A Campaign stage gives 3 stars
        /// only to a team of 2 or fewer that loses none, so a battle for its stars takes the strongest 2 of the last team.
        /// </summary>
        public int? MaxChampions { get; init; }

        /// <summary>
        /// A lower beaten stage that spends the same keys, to drop to after a lost fight here; null to keep to this
        /// stage (up to <see cref="MaxDefeats"/> lost fights). See <see cref="StageLadder"/>.
        /// </summary>
        public StageInfo? Easier { get; init; }

        public override string ToString() => $"{Place}-{Number}";
    }

    private sealed record Fight(string? Result, string? Problem);

    /// <summary>Why one stage stopped; <c>Problem</c> when it could not be fought at all, <c>Failure</c> to end the Chore;
    /// <c>Lost</c> when it stopped on lost fights.</summary>
    private sealed record StageStop(string Reason, string? Problem = null, ChoreHandlerResult? Failure = null, bool Lost = false);
}
