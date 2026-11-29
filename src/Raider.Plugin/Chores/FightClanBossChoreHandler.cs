namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Fight Clan Boss: uses every Clan Boss key on quick battles against the highest difficulty where the game offers
/// quick battle, with the last team used (the game fills team selection with it).
/// <para>
/// Game side (the game calls a Clan an Alliance): keys are <c>Account.ResourceCount(ResourceTypeId.AllianceBossKey)</c>.
/// Which difficulties are unlocked comes from the Clan Boss list itself (AllianceBossTypeId: Easy 0 … UltraNightmare
/// 5), because the Bosses wrapper's nullable members (<c>MaxUnlockedId</c>, <c>MaxQuickBattleBossAvailable</c>) read
/// as Easy on build 11.95.0. The Chore opens team selection from the highest unlocked difficulty down and fights the
/// first whose quick battle checkbox is not <c>_locked</c>, as a player sees it.
/// </para>
/// <para>
/// Screens, probed live on build 11.95.0: the Clan Boss list (<c>Routing.Open(ViewKey.AllianceBossesDialog)</c>) has
/// one <c>AllianceEnemyItemContext</c> per difficulty (<c>_id</c> is the AllianceBossTypeId, <c>OnClick()</c> selects
/// it), and <c>AllianceEnemiesBattlesContext.OnStartClick()</c> opens team selection
/// (<c>HeroesSelectionAllianceBossDialogContext</c>, last team already in place). Its
/// <c>_quickBattleCheckbox.Active</c> is switched on with <c>OnToggleClicked()</c> when off, and
/// <c>StartBattleClick()</c> plays the battle in the background; a first-time confirmation
/// (<c>AllianceBossQuickBattleConfirmOverlayContext.OnContinue()</c>) may come first. The result is
/// <c>QuickBattleFinishAllianceBossOverlayContext</c>: the game has already sent it
/// (<c>SendBattleFinishResultInstantly</c>), so once <c>_resultIsReady</c>, <c>Close()</c> returns to team selection
/// for the next key.
/// </para>
/// <para>
/// Runs as a job (<see cref="ChoreJobs"/>). Parameters: <c>dryRun</c> (report what it would fight),
/// <c>maxFights</c> (stop after that many; default every key).
/// </para>
/// </summary>
internal sealed class FightClanBossChoreHandler : IChoreHandler
{
    private const string ChoreName = "Fight Clan Boss";

    private const string ListType = "Client.ViewModel.Contextes.AllianceEnemies.Battles.AllianceEnemiesBattlesContext";
    private const string ItemType = "Client.ViewModel.Contextes.AllianceEnemies.EnemyItem.AllianceEnemyItemContext";
    private const string ListStateType = "Client.ViewModel.Contextes.AllianceEnemies.Dialog.AllianceEnemiesDialogContext+State";
    private const string EnemyTypeName = "SharedModel.Meta.Heroes.AllianceEnemyType";
    private const string TeamDialogType = "Client.ViewModel.Contextes.HeroesSelectionDialog.HeroesSelectionAllianceBossDialogContext";
    private const string ConfirmType = "Client.ViewModel.Contextes.HeroesSelectionDialog.AllianceBossQuickBattleConfirmOverlayContext";
    private const string ResultType = "ECS.ViewModel.QuickBattle.QuickBattleFinishAllianceBossOverlayContext";
    private const string BattleHudType = "ECS.ViewModel.BattleHUDContext";
    private const string ResourceTypeIdName = "SharedModel.Meta.Account.ResourceTypeId";
    private const int AllianceBossKey = 300;

    private static readonly string[] Difficulties = { "Easy", "Normal", "Hard", "Brutal", "Nightmare", "UltraNightmare" };

    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(28);
    private static readonly TimeSpan ScreenWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BattleWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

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

        var maxFights = Number(parameters, "maxFights") ?? int.MaxValue;
        return ChoreJobs.Start(ChoreName, JobLimit, (report, token) => FightAll(maxFights, report, token));
    }

    /// <summary>What there is to fight now, read on the main thread.</summary>
    private static TargetInfo Target()
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("no logged-in player state");
        var alliance = GetRequired(userWrapper, "Alliance");
        if (!Convert.ToBoolean(Get(alliance, "HasAlliance")))
        {
            return new TargetInfo { Nothing = "NotInClan" };
        }

        var keys = Keys();
        var info = new TargetInfo { Keys = keys };
        if (keys < 1)
        {
            info.Nothing = "NoClanBossKeys";
        }

        // The difficulty list is only on the Clan Boss screen; shown here when it is open
        if (Screens.Find(Screens.Active(), ListType) is { } list)
        {
            info.Entries = Entries(list).Select(e => e.ToString()).ToList();
        }

        return info;
    }

    /// <summary>
    /// The Clan Boss list's difficulty entries (main thread). The list keeps one AllianceEnemyItemContext per
    /// difficulty in <c>_enemies</c>, scrolled-out ones included; its <c>_id</c> is the AllianceBossTypeId.
    /// (The Bosses wrapper's Nullable&lt;AllianceBossTypeId&gt; members, such as MaxUnlockedId, read as Easy whatever
    /// they hold on build 11.95.0, so they are not used.)
    /// </summary>
    private static List<Entry> Entries(object list)
    {
        var entries = new List<Entry>();
        foreach (var raw in Items(Get(list, "_enemies")))
        {
            if (RealTypeName(raw) != ItemType)
            {
                continue;
            }

            var item = AsRealType(raw);
            entries.Add(new Entry(
                Convert.ToInt32(Get(item, "_id")),
                Screens.Value(item, "_name")?.ToString() ?? "",
                Convert.ToBoolean(Screens.Value(item, "_unlocked")),
                item));
        }

        // Fallback: the entries on screen
        if (entries.Count == 0)
        {
            foreach (var view in Screens.Active().Where(v => v.ContextType == ItemType))
            {
                entries.Add(new Entry(
                    Convert.ToInt32(Get(view.Context, "_id")),
                    Screens.Value(view.Context, "_name")?.ToString() ?? "",
                    Convert.ToBoolean(Screens.Value(view.Context, "_unlocked")),
                    view.Context));
            }
        }

        return entries;
    }

    private static async Task<ChoreHandlerResult> FightAll(int maxFights, Action<object> report, CancellationToken token)
    {
        var log = RaiderPlugin.Log;
        var fights = new List<Fight>();
        string stopReason;

        var listProblem = await OpenList(token);
        if (listProblem != null)
        {
            return new ChoreHandlerResult(false, listProblem);
        }

        var entries = await MainThread.RunAsync(() => Screens.Find(Screens.Active(), ListType) is { } list ? Entries(list) : new List<Entry>());
        var seen = entries.Select(e => e.ToString()).ToList();
        var candidates = entries.Where(e => e.Unlocked).Select(e => e.Id).Distinct().OrderByDescending(id => id).ToList();
        if (candidates.Count == 0)
        {
            return new ChoreHandlerResult(false, "the Clan Boss list shows no unlocked difficulty", new { entries = seen });
        }

        // From the highest unlocked difficulty down, the first whose team selection allows quick battle
        int? found = null;
        var tried = new List<string>();
        foreach (var candidate in candidates)
        {
            var problem = await OpenTeamSelection(candidate, token);
            if (problem != null)
            {
                return new ChoreHandlerResult(false, problem, new { entries = seen, tried });
            }

            var quick = await MainThread.RunAsync(QuickBattleOpen);
            tried.Add($"{Name(candidate)}: {(quick ? "quick battle" : "no quick battle")}");
            if (quick)
            {
                found = candidate;
                break;
            }
        }

        if (found is not { } difficulty)
        {
            await CloseTeamSelection();
            return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = "NoQuickBattle", entries = seen, tried, gemsCollected = 0 });
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (fights.Count >= maxFights)
            {
                stopReason = $"fought the {maxFights} fight(s) asked for";
                break;
            }

            if (await MainThread.RunAsync(Keys) < 1)
            {
                stopReason = "no Clan Boss keys left";
                break;
            }

            var result = await FightOne(token);
            if (result.Problem != null)
            {
                if (fights.Count == 0)
                {
                    return new ChoreHandlerResult(false, result.Problem, new { fights });
                }

                stopReason = result.Problem;
                break;
            }

            var fight = new Fight(Name(difficulty), result.Damage);
            log.LogInfo($"{ChoreName}: {fight}");
            fights.Add(fight);
            report(fight);
        }

        // Leave Raid on the Clan Boss list, not on team selection
        await CloseTeamSelection();

        log.LogInfo($"{ChoreName}: {fights.Count} fight(s), stopped: {stopReason}");
        return new ChoreHandlerResult(true, null, new
        {
            outcome = fights.Count == 0 ? "NothingToDo" : "Success",
            reason = fights.Count == 0 ? stopReason : null,
            stopped = stopReason,
            difficulty = Name(difficulty),
            tried,
            fights,
            totalDamage = fights.Sum(f => f.Damage),
            keysLeft = await MainThread.RunAsync(Keys),
            gemsCollected = 0
        });
    }

    /// <summary>Gets Raid onto the Clan Boss list from wherever it is. Null when there; otherwise why not.</summary>
    private static async Task<string?> OpenList(CancellationToken token)
    {
        var state = await MainThread.RunAsync(() =>
        {
            var open = Screens.Active();
            if (Screens.Find(open, BattleHudType) != null || Screens.Find(open, ResultType) != null)
            {
                return "busy";
            }

            // Team selection may be open for another difficulty: start again from the list
            if (Screens.Find(open, TeamDialogType) is { } dialog)
            {
                Call(dialog, "Close");
            }

            if (Screens.Find(open, ListType) is not { } list || !Items(Get(list, "_enemies")).Any())
            {
                Screens.Open("AllianceBossesDialog", ListState());
            }

            return "ok";
        });
        if (state == "busy")
        {
            return "Raid is in a battle or on its result screen; finish it, then run again";
        }

        return await WaitFor(ListType, TimeSpan.FromSeconds(60), token, unlessOpen: TeamDialogType) == null
            ? "the Clan Boss list did not open (open it in Raid, then run again)"
            : null;
    }

    /// <summary>
    /// Gets Raid onto team selection for <paramref name="difficulty"/>, through the Clan Boss list. Null when there;
    /// otherwise why not.
    /// </summary>
    private static async Task<string?> OpenTeamSelection(int difficulty, CancellationToken token)
    {
        var listProblem = await OpenList(token);
        if (listProblem != null)
        {
            return listProblem;
        }

        var picked = await MainThread.RunAsync(() =>
        {
            if (Screens.Find(Screens.Active(), ListType) is not { } list)
            {
                return "the Clan Boss list closed";
            }

            var entries = Entries(list);
            var entry = entries.FirstOrDefault(e => e.Id == difficulty);
            if (entry == null)
            {
                return $"the Clan Boss list has no {Name(difficulty)} entry (it shows: {string.Join(", ", entries)})";
            }

            Call(entry.Context, "OnClick");
            return (string?)null;
        });
        if (picked != null)
        {
            return picked;
        }

        // Selecting re-renders the battle panel; give it a moment before pressing Start
        await Task.Delay(TimeSpan.FromSeconds(1), token);
        var started = await MainThread.RunAsync(() =>
        {
            if (Screens.Find(Screens.Active(), ListType) is not { } list)
            {
                return "the Clan Boss list closed";
            }

            if (!Convert.ToBoolean(Screens.Value(list, "_canStart")) || !Convert.ToBoolean(Screens.Value(list, "_startButtonEnabled")))
            {
                return $"the game does not allow a {Name(difficulty)} battle now";
            }

            Call(list, "OnStartClick");
            return null;
        });
        if (started != null)
        {
            return started;
        }

        return await WaitFor(TeamDialogType, ScreenWait, token) == null
            ? "the Clan Boss team selection did not open (a popup may be in the way)"
            : null;
    }

    /// <summary>Whether the open team selection's quick battle checkbox can be used (main thread).</summary>
    private static bool QuickBattleOpen()
    {
        if (Screens.Find(Screens.Active(), TeamDialogType) is not { } dialog)
        {
            return false;
        }

        var checkbox = AsRealType(GetRequired(dialog, "_quickBattleCheckbox"));
        return !Convert.ToBoolean(Screens.Value(checkbox, "_locked"));
    }

    private static Task<bool> CloseTeamSelection() =>
        MainThread.RunAsync(() =>
        {
            if (Screens.Find(Screens.Active(), TeamDialogType) is { } dialog)
            {
                Call(dialog, "Close");
            }

            return true;
        });

    /// <summary>One quick battle from team selection back to team selection.</summary>
    private static async Task<FightResult> FightOne(CancellationToken token)
    {
        var startProblem = await MainThread.RunAsync(() =>
        {
            if (Screens.Find(Screens.Active(), TeamDialogType) is not { } dialog)
            {
                return "the Clan Boss team selection closed";
            }

            if (!Convert.ToBoolean(Call(dialog, "HasSelectedHeroes")) || !Convert.ToBoolean(Screens.Value(dialog, "BattleButtonEnabled")))
            {
                return "the Clan Boss team selection has no team ready (fight the Clan Boss once in Raid)";
            }

            var checkbox = AsRealType(GetRequired(dialog, "_quickBattleCheckbox"));
            if (!Convert.ToBoolean(Get(checkbox, "Active")))
            {
                Call(checkbox, "OnToggleClicked");
            }

            if (!Convert.ToBoolean(Get(checkbox, "Active")))
            {
                return "quick battle could not be switched on for this difficulty";
            }

            Call(dialog, "StartBattleClick");
            return null;
        });
        if (startProblem != null)
        {
            return new FightResult { Problem = startProblem };
        }

        var deadline = DateTime.UtcNow + BattleWait;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var step = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, ConfirmType) is { } confirm)
                {
                    Call(confirm, "OnContinue");
                    return (FightResult?)null;
                }

                if (Screens.Find(open, Screens.MessageBoxType) is { } box)
                {
                    return new FightResult { Problem = $"the game refused the battle ({Screens.DismissMessageBox(box)})" };
                }

                if (Screens.Find(open, ResultType) is { } result
                    && Convert.ToBoolean(Screens.Value(result, "_resultIsReady"))
                    && Convert.ToBoolean(Get(result, "IsClosingAllowed")))
                {
                    var damage = Convert.ToInt64(Get(result, "Damage"));
                    Call(result, "Close");
                    return new FightResult { Damage = damage };
                }

                return null;
            });
            if (step != null)
            {
                if (step.Problem != null)
                {
                    return step;
                }

                return await WaitFor(TeamDialogType, ScreenWait, token, unlessOpen: ResultType) == null
                    ? new FightResult { Problem = "did not get back to Clan Boss team selection after the battle" }
                    : step;
            }

            await Task.Delay(Poll, token);
        }

        return new FightResult { Problem = $"the quick battle did not finish within {BattleWait.TotalMinutes:0} minutes" };
    }

    /// <summary>Waits until a screen of <paramref name="contextType"/> is open (and <paramref name="unlessOpen"/> is not).</summary>
    private static async Task<object?> WaitFor(string contextType, TimeSpan wait, CancellationToken token, string? unlessOpen = null)
    {
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var found = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                return unlessOpen != null && Screens.Find(open, unlessOpen) != null ? null : Screens.Find(open, contextType);
            });
            if (found != null)
            {
                return found;
            }

            await Task.Delay(Poll, token);
        }

        return null;
    }

    /// <summary>
    /// The Clan Boss list's state: <c>AllianceEnemiesDialogContext.State</c> with <c>Type</c> AllianceBoss. Opened
    /// without it, the dialog shows no enemy at all.
    /// </summary>
    private static object ListState()
    {
        var stateType = GameAccess.FindGameType(ListStateType) ?? throw new GameMemberMissingException($"type {ListStateType}");
        var enemyType = GameAccess.FindGameType(EnemyTypeName) ?? throw new GameMemberMissingException($"type {EnemyTypeName}");
        var state = New(stateType);
        var type = stateType.GetProperty("Type") ?? throw new GameMemberMissingException($"{ListStateType}.Type");
        type.SetValue(state, Enum.Parse(enemyType, "AllianceBoss"));
        return state;
    }

    private static int Keys()
    {
        var account = GetRequired(GameAccess.GetUserWrapper()!, "Account");
        var key = Enum.ToObject(
            GameAccess.FindGameType(ResourceTypeIdName) ?? throw new GameMemberMissingException($"type {ResourceTypeIdName}"),
            AllianceBossKey);
        return (int)Math.Floor(Convert.ToDouble(Call(account, "ResourceCount", key)));
    }

    private static string Name(int? difficulty) =>
        difficulty is { } d && d >= 0 && d < Difficulties.Length ? Difficulties[d] : difficulty?.ToString() ?? "none";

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
        public int Keys { get; init; }
        public string? Nothing { get; set; }
        public List<string>? Entries { get; set; }
    }

    private sealed class FightResult
    {
        public long Damage { get; init; }
        public string? Problem { get; init; }
    }

    /// <summary>One difficulty on the Clan Boss list.</summary>
    private sealed record Entry(int Id, string Name, bool Unlocked, object Context)
    {
        public override string ToString() => $"{Id} {Name}{(Unlocked ? "" : " (locked)")}";
    }

    /// <summary>One quick battle that finished.</summary>
    private sealed record Fight(string Difficulty, long Damage);
}
