namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Classic Arena: fights each Classic Arena opponent not fought yet, one by one, on Auto, win or lose, while
/// Classic Arena tokens last; but only opponents whose team has less team power than the player's attack team.
/// Others are skipped. When the list is used up it takes the free refresh if one is ready, never a paid one.
/// <para>
/// Fights are real battles: Raider drives the arena screens the way a player taps them, and the game plays each fight
/// on Auto (see docs/arena-ui-findings.md). Raider never makes up a result. When Raid is on another screen (such as
/// the Bastion), the Chore opens the Classic Arena list through the game's own navigation
/// (<c>Routing.Open(ViewKey.ArenaDialog)</c>); Raid is busy until the Chore ends.
/// </para>
/// <para>
/// Each fight: <c>CurrentOpponentContext.OnStartClick()</c> on the opponent's row opens team selection, which the
/// game fills with the last attack team, and shows both teams' power (<c>MySquad</c> / <c>EnemySquad</c>, each
/// <c>TeamPower</c>); a stronger opponent is skipped by closing the dialog.
/// <c>HeroesSelectionArenaDialogContext.StartBattleClick()</c> starts the
/// battle (<c>BattleHUDContext</c>; Auto switched on with <c>OnChangeModeHit()</c> if it is off). The result dialog
/// (<c>BattleFinishArenaDialogContext</c>) gives the result, and <c>OnContinueClick()</c> returns to the list.
/// </para>
/// <para>
/// Runs as a job (<see cref="ChoreJobs"/>) because fights take minutes. Parameters: <c>dryRun</c> (list what it
/// would fight), <c>maxFights</c> (stop after that many; default no limit).
/// </para>
/// </summary>
internal sealed class PlayClassicArenaChoreHandler : IChoreHandler
{
    private const string ChoreName = "Play Classic Arena";

    private const string ArenaListType = "Client.ViewModel.Contextes.ArenaDialog.ArenaBattleTabContext";
    private const string OpponentRowType = "Client.ViewModel.Contextes.ArenaDialog.CurrentOpponentContext";
    private const string TeamDialogType = "Client.ViewModel.Contextes.HeroesSelectionDialog.HeroesSelectionArenaDialogContext";
    private const string BattleHudType = "ECS.ViewModel.BattleHUDContext";
    private const string ResultDialogType = "Client.ViewModel.Contextes.BattleFinishDialog.BattleFinishArenaDialogContext";
    private const string FreeRefresh = "Client.Model.Gameplay.Battle.Commands.FreeRefreshArenaOpponentsCmd";

    /// <summary>ArenaOpponentStatus.None: not fought yet.</summary>
    private const int NotFought = 0;

    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(28);
    private static readonly TimeSpan ScreenWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BattleWait = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        if (!GameAccess.IsInGame())
        {
            return new ChoreHandlerResult(false, "No player is logged in to the game yet");
        }

        if (Flag(parameters, "dryRun"))
        {
            return await MainThread.RunAsync(DryRun);
        }

        var maxFights = Number(parameters, "maxFights") ?? int.MaxValue;
        return ChoreJobs.Start(ChoreName, JobLimit, (report, token) => FightAll(maxFights, report, token));
    }

    /// <summary>What a Run would do now, without touching the game.</summary>
    private static ChoreHandlerResult DryRun()
    {
        var open = Screens.Active();
        var list = Screens.Find(open, ArenaListType);
        var opponents = Opponents().Select(o => new
        {
            name = Get(o, "Name")?.ToString(),
            status = Get(o, "Status")?.ToString(),
            onCooldown = OnCooldown(o)
        }).ToList();
        return new ChoreHandlerResult(true, null, new
        {
            outcome = "DryRun",
            gemsCollected = 0,
            details = new
            {
                tokens = Tokens(),
                fightPrice = list == null ? null : ResourcesPrice.Describe(FightPrice(open)),
                onArenaList = list != null && !Blocked(open),
                freeRefreshReady = list == null ? (object?)null : Screens.Value(list, "_freeRefreshAvailable"),
                opponents,
                wouldFight = opponents.Count(o => o.status == "None" && !o.onCooldown)
            }
        });
    }

    private static async Task<ChoreHandlerResult> FightAll(int maxFights, Action<object> report, CancellationToken token)
    {
        var log = RaiderPlugin.Log;
        var fights = new List<object>();
        var skipped = new List<object>();
        var fought = new HashSet<long>();
        string stopReason;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // First onto the opponent list (opening it if Raid is elsewhere); maxFights 0 only does that
            var notThere = await EnsureOnArenaList(token);
            if (notThere == null && fights.Count >= maxFights)
            {
                stopReason = $"fought the {maxFights} fight(s) asked for";
                break;
            }

            var next = notThere != null ? new Next { Problem = notThere } : await MainThread.RunAsync(() => PickNext(fought));
            if (next.Problem != null)
            {
                if (fights.Count == 0 && skipped.Count == 0)
                {
                    return new ChoreHandlerResult(false, next.Problem, new { fights, skipped });
                }

                stopReason = next.Problem;
                break;
            }

            if (next.Stop != null)
            {
                stopReason = next.Stop;
                break;
            }

            if (next.RefreshFree)
            {
                var refreshed = await GameCommands.RunAsync(FreeRefresh, Array.Empty<object?>(), ScreenWait);
                if (refreshed.Status != CommandStatus.Ok)
                {
                    stopReason = $"the free opponent refresh did not go through ({refreshed.Error})";
                    break;
                }

                report(new { refreshed = "free" });
                // The list shows the new opponents once the game has them
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                continue;
            }

            fought.Add(next.OpponentId);
            var fight = await FightOne(next.OpponentId, next.Opponent!, token);
            log.LogInfo($"{ChoreName}: {LogText.Describe(fight)}");
            report(fight);
            if (fight is Skipped)
            {
                skipped.Add(fight);
                continue;
            }

            fights.Add(fight);
            if (fight is FightFailed failed)
            {
                stopReason = failed.Reason;
                break;
            }
        }

        log.LogInfo($"{ChoreName}: {fights.Count} fight(s), {skipped.Count} skipped, stopped: {stopReason}");
        var done = fights.OfType<Fight>().ToList();
        return new ChoreHandlerResult(true, null, new
        {
            outcome = done.Count == 0 ? "NothingToDo" : "Success",
            reason = done.Count == 0 ? stopReason : null,
            stopped = stopReason,
            won = done.Count(f => f.Result == "Victory"),
            lost = done.Count(f => f.Result != "Victory"),
            fights,
            skipped,
            tokensLeft = await MainThread.RunAsync(Tokens),
            gemsCollected = 0
        });
    }

    /// <summary>One fight from the opponent list back to the opponent list.</summary>
    private static async Task<object> FightOne(long opponentId, string opponentName, CancellationToken token)
    {
        // Opponent row -> team selection
        var started = await MainThread.RunAsync(() =>
        {
            var open = Screens.Active();
            var row = RowFor(open, opponentId);
            if (row == null)
            {
                return "the opponent is no longer on the list";
            }

            Call(row, "OnStartClick");
            return null;
        });
        if (started != null)
        {
            return new FightFailed(opponentName, started);
        }

        var team = await WaitFor(TeamDialogType, ScreenWait, token);
        if (team == null)
        {
            return new FightFailed(opponentName, "the team selection screen did not open (a popup may be in the way)");
        }

        // Team selection: compare the teams, then start or back out. The enemy team can show a moment after the
        // dialog opens, so its power is read again for a few seconds while it is still 0
        (int Ours, int Theirs) powers = await MainThread.RunAsync(() => Find(TeamDialogType) is { } d ? TeamPowers(d) : (0, 0));
        for (var i = 0; i < 5 && powers.Theirs <= 0; i++)
        {
            await Task.Delay(Poll, token);
            powers = await MainThread.RunAsync(() => Find(TeamDialogType) is { } d ? TeamPowers(d) : powers);
        }

        var startProblem = await MainThread.RunAsync(() =>
        {
            var dialog = Find(TeamDialogType);
            if (dialog == null)
            {
                return "the team selection screen closed";
            }

            if (!Convert.ToBoolean(Screens.Value(dialog, "BattleButtonEnabled")) || !Convert.ToBoolean(Call(dialog, "HasSelectedHeroes")))
            {
                return "the team selection screen has no team ready (pick your attack team in Raid once)";
            }

            // An enemy power the game has not shown (0) is not a reason to skip: the fight goes ahead as before
            if (powers.Theirs > 0 && powers.Ours <= powers.Theirs)
            {
                Call(dialog, "Close");
                return SkipMarker;
            }

            Call(dialog, "StartBattleClick");
            return null;
        });
        if (startProblem == SkipMarker)
        {
            // Back on the list before the next opponent
            return await WaitFor(ArenaListType, ScreenWait, token, requireUnblocked: true) == null
                ? new FightFailed(opponentName, "did not get back to the opponent list after skipping the opponent")
                : new Skipped(opponentName, powers.Ours, powers.Theirs);
        }

        if (startProblem != null)
        {
            return new FightFailed(opponentName, startProblem);
        }

        // The battle starts, or the game refuses with a message (such as too few tokens or "opponent already
        // defeated"): then the message is dismissed, team selection closed, and the token check decides what next
        var startDeadline = DateTime.UtcNow + ScreenWait;
        string? start = null;
        while (start == null && DateTime.UtcNow < startDeadline)
        {
            token.ThrowIfCancellationRequested();
            start = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, Screens.MessageBoxType) is { } box)
                {
                    var message = Screens.DismissMessageBox(box);
                    if (Screens.Find(Screens.Active(), TeamDialogType) is { } dialog)
                    {
                        Call(dialog, "Close");
                    }

                    return "refused:" + message;
                }

                return Screens.Find(open, BattleHudType) != null || Screens.Find(open, ResultDialogType) != null ? "started" : null;
            });
            if (start == null)
            {
                await Task.Delay(Poll, token);
            }
        }

        if (start == null)
        {
            return new FightFailed(opponentName, "the battle did not start");
        }

        if (start.StartsWith("refused:"))
        {
            var message = start["refused:".Length..];
            return await WaitFor(ArenaListType, ScreenWait, token, requireUnblocked: true) == null
                ? new FightFailed(opponentName, $"the game refused the fight ({message}) and the list did not come back")
                : new Refused(opponentName, message);
        }

        // Battle on Auto -> result
        var deadline = DateTime.UtcNow + BattleWait;
        object? resultDialog = null;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            resultDialog = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, ResultDialogType) is { } result)
                {
                    return result;
                }

                if (Screens.Find(open, BattleHudType) is { } hud
                    && !Convert.ToBoolean(Screens.Value(hud, "_isAutoEnabled"))
                    && Convert.ToBoolean(Screens.Value(hud, "_isAutoModeInteractable")))
                {
                    Call(hud, "OnChangeModeHit");
                }

                return null;
            });
            if (resultDialog != null)
            {
                break;
            }

            await Task.Delay(Poll, token);
        }

        if (resultDialog == null)
        {
            return new FightFailed(opponentName, $"the battle did not end within {BattleWait.TotalMinutes:0} minutes");
        }

        // Result -> back to the list
        var fight = await MainThread.RunAsync(() =>
        {
            var dialog = Screens.Find(Screens.Active(), ResultDialogType)!;
            var result = Convert.ToInt32(Screens.Value(dialog, "_battleResultType")) switch
            {
                1 => "Victory",
                2 => "Defeat",
                3 => "Draw",
                var other => $"Unknown({other})"
            };
            return new Fight(opponentName, result, Get(dialog, "_rewardPoints")?.ToString(), powers.Ours, powers.Theirs);
        });

        // Continue does nothing while the dialog is still animating its points, so it is pressed again every few
        // seconds until the dialog closes; the dialog's own Close() is the last resort
        var closeDeadline = DateTime.UtcNow + ScreenWait;
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        while (DateTime.UtcNow < closeDeadline)
        {
            var stillOpen = await MainThread.RunAsync(() =>
            {
                if (Screens.Find(Screens.Active(), ResultDialogType) is not { } dialog)
                {
                    return false;
                }

                Call(dialog, DateTime.UtcNow < closeDeadline - TimeSpan.FromSeconds(10) ? "OnContinueClick" : "Close");
                return true;
            });
            if (!stillOpen)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), token);
        }

        return await WaitFor(ArenaListType, ScreenWait, token, requireUnblocked: true) == null
            ? new FightFailed(opponentName, $"did not get back to the opponent list after the fight ({fight.Result})")
            : fight;
    }

    /// <summary>
    /// Makes sure Raid shows the Classic Arena opponent list, opening it through the game's own navigation when Raid
    /// is on another screen (such as the Bastion). Never while a fight, its team selection or its result is open.
    /// Null when the list is open; otherwise why not.
    /// </summary>
    private static async Task<string?> EnsureOnArenaList(CancellationToken token)
    {
        var state = await MainThread.RunAsync(() =>
        {
            var open = Screens.Active();
            if (Blocked(open))
            {
                return "busy";
            }

            if (Screens.Find(open, ArenaListType) != null)
            {
                return "open";
            }

            Screens.Open("ArenaDialog");
            return "opening";
        });

        return state switch
        {
            "open" => null,
            "busy" => "Raid is in a fight, its team selection or its result screen; finish it, then run again",
            _ => await WaitFor(ArenaListType, TimeSpan.FromSeconds(60), token, requireUnblocked: true) == null
                ? "the Classic Arena opponent list did not open (open it in Raid, then run again)"
                : null
        };
    }

    /// <summary>The open screen of <paramref name="contextType"/>, if any (main thread).</summary>
    private static object? Find(string contextType) => Screens.Find(Screens.Active(), contextType);

    /// <summary>The player's attack team power and the opponent's team power on team selection (main thread).</summary>
    private static (int Ours, int Theirs) TeamPowers(object dialog) =>
        (SquadPower(Get(dialog, "MySquad")), SquadPower(Get(dialog, "EnemySquad")));

    private static int SquadPower(object? squad) =>
        squad == null ? 0 : Convert.ToInt32(Get(AsRealType(squad), "TeamPower"));

    /// <summary>Waits until a screen of <paramref name="contextType"/> is open; null when it never opens.</summary>
    private static async Task<object?> WaitFor(string contextType, TimeSpan wait, CancellationToken token, bool requireUnblocked = false)
    {
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var found = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                return requireUnblocked && Blocked(open) ? null : Screens.Find(open, contextType);
            });
            if (found != null)
            {
                return found;
            }

            await Task.Delay(Poll, token);
        }

        return null;
    }

    /// <summary>What to do next, decided on the main thread.</summary>
    private static Next PickNext(ISet<long> fought)
    {
        var open = Screens.Active();
        var list = Screens.Find(open, ArenaListType);
        if (list == null || Blocked(open))
        {
            return new Next { Problem = "Raid is not on the Classic Arena opponent list" };
        }

        var price = FightPrice(open);
        var account = GetRequired(GameAccess.GetUserWrapper()!, "Account");
        if (price == null || !Convert.ToBoolean(Call(account, "IsEnough", price)))
        {
            return new Next { Stop = $"no Classic Arena tokens left ({LogText.Amount(Tokens())})" };
        }

        foreach (var opponent in Opponents())
        {
            var id = Convert.ToInt64(Get(opponent, "UserId"));
            // Fought already in this Run (a draw can leave the status unchanged) or not to be fought now
            if (fought.Contains(id) || Convert.ToInt32(Get(opponent, "Status")) != NotFought || OnCooldown(opponent))
            {
                continue;
            }

            if (RowFor(open, id) is { } row && Convert.ToBoolean(Screens.Value(row, "_playable")))
            {
                return new Next { OpponentId = id, Opponent = OpponentName(opponent, row, id) };
            }
        }

        // Every listed opponent has been fought: only a free refresh, never a paid one
        if (Convert.ToBoolean(Screens.Value(list, "_freeRefreshAvailable")))
        {
            return new Next { RefreshFree = true };
        }

        return new Next { Stop = $"every listed opponent has been fought or skipped; free refresh in {Screens.Value(list, "_freeRefreshTimeLeft")}" };
    }

    /// <summary>
    /// The opponent's name: the stored name, else the name the list row shows (the stored one can be empty), else
    /// the player id.
    /// </summary>
    private static string OpponentName(object opponent, object row, long id)
    {
        if (Get(opponent, "Name")?.ToString() is { } name && !string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        try
        {
            if (Screens.Value(row, "UserName")?.ToString() is { } shown && !string.IsNullOrWhiteSpace(shown))
            {
                return shown;
            }
        }
        catch
        {
            // Only for the log; the id below will do
        }

        return $"player {id}";
    }

    /// <summary>Something blocking the list, such as team selection, a battle or its result.</summary>
    private static bool Blocked(List<Screens.OpenView> open) =>
        open.Any(v => v.ContextType is TeamDialogType or BattleHudType or ResultDialogType or Screens.MessageBoxType);

    private static IEnumerable<object> Opponents()
    {
        // The stored list (a List, walked by index): GetOpponents() is a lazy query whose list the game changes
        // while it is walked ("Collection was modified")
        var arena = GetRequired(GameAccess.GetUserWrapper()!, "Arena");
        return Items(Get(GetRequired(arena, "ArenaData"), "Opponents")).ToList();
    }

    private static bool OnCooldown(object opponent)
    {
        var arena = GetRequired(GameAccess.GetUserWrapper()!, "Arena");
        return Convert.ToBoolean(Call(arena, "IsOpponentOnCooldown", opponent));
    }

    /// <summary>The opponent's row on the open list.</summary>
    private static object? RowFor(List<Screens.OpenView> open, long userId) =>
        open.Where(v => v.ContextType == OpponentRowType)
            .Select(v => v.Context)
            .FirstOrDefault(row => Get(row, "_opponent") is { } o && Convert.ToInt64(Get(o, "UserId")) == userId);

    /// <summary>What one fight costs, as the list shows it (each row's start price).</summary>
    private static object? FightPrice(List<Screens.OpenView> open) =>
        open.Where(v => v.ContextType == OpponentRowType)
            .Select(v => Screens.Value(v.Context, "_startPrice"))
            .FirstOrDefault(price => price != null);

    private static double Tokens()
    {
        var account = GetRequired(GetRequired(GameAccess.GetUserWrapper()!, "Account"), "AccountData");
        return Convert.ToDouble(Get(GetRequired(account, "Resources"), "Tokens"));
    }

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

    private sealed class Next
    {
        public long OpponentId { get; init; }
        public string? Opponent { get; init; }
        public bool RefreshFree { get; init; }
        public string? Stop { get; init; }
        public string? Problem { get; init; }
    }

    /// <summary>Returned by the team selection step when the opponent is to be skipped.</summary>
    private const string SkipMarker = "skip";

    /// <summary>A fight that ended, won or lost, with both teams' power (0: the game did not show it).</summary>
    private sealed record Fight(string Opponent, string Result, string? Points, int OurTeamPower, int EnemyTeamPower);

    /// <summary>An opponent not fought because its team is at least as strong as the player's.</summary>
    private sealed record Skipped(string Opponent, int OurTeamPower, int EnemyTeamPower)
    {
        public string Reason => "the opponent's team is at least as strong as yours";
    }

    /// <summary>The game would not start the fight and said why; the next round of the loop checks tokens again.</summary>
    private sealed record Refused(string Opponent, string GameMessage);

    /// <summary>A fight that could not be finished; the Chore stops there.</summary>
    private sealed record FightFailed(string Opponent, string Reason);
}
