namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Play Tag Team Arena: fights each Tag Team Arena opponent not fought yet, one by one, on Auto, win or lose, while
/// Tag Team Arena tokens last; but only opponents where at least 2 of the player's 3 teams have more team power
/// than the enemy team they face (team 1 against team 1, 2 against 2, 3 against 3). Others are skipped. When the
/// list is used up it takes the free refresh if one is ready, never a paid one. If the free refresh is not ready yet,
/// the result says when it will be (<c>comeBackInSeconds</c>), and Raider runs the Chore again then.
/// <para>
/// Real battles, driven through the Tag Team Arena screens like Play Classic Arena (see
/// docs/arena-ui-findings.md). Opening an opponent (<c>Arena3x3BattleOpponentItemContext.OnStartBattleClick()</c>)
/// shows team selection (<c>HeroesSelectionArena3x3DialogContext</c>) with the last teams and both sides' team
/// powers (<c>_userSquads</c> / <c>_enemySquads</c>, each squad's <c>TeamPower</c> and <c>_index</c>). Strong enough:
/// <c>StartBattle()</c>; otherwise the dialog is closed. The three rounds play on Auto, then the result dialogs
/// (<c>BattleFinishArena3x3DialogContext</c>, <c>BattleFinishArena3x3RewardDialogContext</c>) are closed.
/// </para>
/// <para>Only when Tag Team Arena is unlocked for the account (<see cref="LockedReason"/>); otherwise the Chore has
/// nothing to do.</para>
/// <para>Runs as a job; parameters as Play Classic Arena: <c>dryRun</c>, <c>maxFights</c> (0 only opens the list).</para>
/// </summary>
internal sealed class PlayTagTeamArenaChoreHandler : IChoreHandler
{
    private const string ChoreName = "Play Tag Team Arena";

    private const string ListType = "Client.ViewModel.Contextes.Arena3x3Dialog.Tabs.Battle.Arena3x3BattleTabContext";
    private const string RowType = "Client.ViewModel.Contextes.Arena3x3Dialog.Tabs.Battle.Arena3x3BattleOpponentItemContext";
    private const string TeamDialogType = "Client.ViewModel.Contextes.HeroesSelectionDialog.HeroesSelectionArena3x3DialogContext";
    private const string BattleHudType = "ECS.ViewModel.BattleHUDContext";
    private const string BetweenRoundsType = "Client.ViewModel.Contextes.BattleResultBetweenRoundsArena3x3Context";
    private const string ResultType = "Client.ViewModel.Contextes.BattleFinishArena3x3Dialog.BattleFinishArena3x3DialogContext";
    private const string RewardType = "Client.ViewModel.Contextes.BattleFinishArena3x3Dialog.BattleFinishArena3x3RewardDialogContext";
    private const string RoundRowType = "Client.ViewModel.Contextes.BattleFinishArena3x3Dialog.Arena3x3RoundViewResult";
    private const string MessageBoxType = Screens.MessageBoxType;
    private const string FreeRefresh = "Client.Model.Gameplay.Battle.Commands.FreeRefreshArena3x3OpponentsCmd";

    /// <summary>ArenaOpponentStatus.None: not fought yet.</summary>
    private const int NotFought = 0;

    /// <summary>How many of the 3 teams must have more power than the enemy team they face.</summary>
    private const int StrongerTeamsNeeded = 2;

    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(28);
    private static readonly TimeSpan ScreenWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BattleWait = TimeSpan.FromMinutes(15);

    /// <summary>How long team selection may take to fill in the teams (see <see cref="TagTeamTeams"/>).</summary>
    private static readonly TimeSpan TeamsLoadWait = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan TeamsReadAgain = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        if (!GameAccess.IsInGame())
        {
            return new ChoreHandlerResult(false, "No player is logged in to the game yet");
        }

        // Only once the player has unlocked Tag Team Arena; until then there is nothing to do, not a failure
        var locked = await MainThread.RunAsync(LockedReason);
        if (locked != null)
        {
            RaiderPlugin.Log.LogInfo($"{ChoreName}: nothing to do ({locked})");
            return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = "TagTeamArenaLocked", details = locked, gemsCollected = 0 });
        }

        if (Flag(parameters, "dryRun"))
        {
            return await MainThread.RunAsync(DryRun);
        }

        var maxFights = Number(parameters, "maxFights") ?? int.MaxValue;
        return ChoreJobs.Start(ChoreName, JobLimit, (report, token) => FightAll(maxFights, report, token));
    }

    /// <summary>
    /// Why Tag Team Arena cannot be played yet, or null when it is unlocked: the game must have it on
    /// (<c>Arena3x3.IsEnabled</c>, <c>StaticData.Arena3X3Data.Settings.Enabled</c>) and the account must have reached
    /// its <c>RequiredLevel</c>.
    /// </summary>
    private static string? LockedReason()
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("the game has no logged-in player state");
        if (!Convert.ToBoolean(Get(GetRequired(userWrapper, "Arena3x3"), "IsEnabled")))
        {
            return "Tag Team Arena is not enabled for this account";
        }

        var settings = GetRequired(GetRequired(GetRequired(GameAccess.GetAppModel()!, "StaticData"), "Arena3X3Data"), "Settings");
        if (!Convert.ToBoolean(Get(settings, "Enabled")))
        {
            return "Tag Team Arena is switched off in the game";
        }

        var required = Convert.ToInt32(Get(settings, "RequiredLevel"));
        var level = Convert.ToInt32(Get(GetRequired(userWrapper, "Account"), "Level"));
        return level < required ? $"Tag Team Arena unlocks at level {required} (this account is level {level})" : null;
    }

    /// <summary>What a Run would look at now, without touching the game. Own team powers show on team selection only.</summary>
    private static ChoreHandlerResult DryRun()
    {
        var open = Screens.Active();
        var list = Screens.Find(open, ListType);
        var opponents = Opponents().Select(o =>
        {
            var row = RowFor(open, Convert.ToInt64(Get(o, "UserId")));
            return new
            {
                name = Get(o, "Name")?.ToString(),
                status = Get(o, "Status")?.ToString(),
                roundStatuses = Items(Get(o, "MultiStatus")).Select(r => r.ToString()).ToList(),
                listStatus = row == null ? null : Screens.Value(row, "_opponentStatusId"),
                notAvailableBecause = list == null ? "the list is not open" : Unavailable(o, row),
                enemyTeamPowers = EnemyPowers(o)
            };
        }).ToList();
        return new ChoreHandlerResult(true, null, new
        {
            outcome = "DryRun",
            gemsCollected = 0,
            details = new
            {
                tokens = Tokens(),
                fightPrice = list == null ? null : ResourcesPrice.Describe(FightPrice(open)),
                onTagTeamList = list != null && !Blocked(open),
                freeRefreshReady = list == null ? (object?)null : Screens.Value(list, "_freeRefreshAvailable"),
                availableNow = opponents.Count(o => o.notAvailableBecause == null),
                opponents
            }
        });
    }

    private static async Task<ChoreHandlerResult> FightAll(int maxFights, Action<object> report, CancellationToken token)
    {
        var log = RaiderPlugin.Log;
        var fights = new List<object>();
        var skipped = new List<object>();
        var seen = new HashSet<long>();
        string stopReason;
        // Tokens left but every listed opponent used up: when the free refresh comes, for the Run to come back then
        TimeSpan? comeBackIn = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var notThere = await EnsureOnList(token);
            if (notThere == null && fights.Count >= maxFights)
            {
                stopReason = $"fought the {maxFights} fight(s) asked for";
                break;
            }

            var next = notThere != null ? new Next { Problem = notThere } : await MainThread.RunAsync(() => PickNext(seen));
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
                comeBackIn = next.ComeBackIn;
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
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                continue;
            }

            seen.Add(next.OpponentId);
            var outcome = await FightOne(next.OpponentId, next.Opponent!, token);
            log.LogInfo($"{ChoreName}: {LogText.Describe(outcome)}");
            report(outcome);
            switch (outcome)
            {
                case Skipped or Refused:
                    skipped.Add(outcome);
                    break;
                case FightFailed failed:
                    fights.Add(failed);
                    stopReason = failed.Reason;
                    goto done;
                default:
                    fights.Add(outcome);
                    break;
            }
        }

        done:
        // A fight that failed before it started is kept with the fights (it says why the Chore stopped), not counted
        var finished = fights.OfType<Fight>().ToList();
        log.LogInfo($"{ChoreName}: {finished.Count} fight(s), {skipped.Count} skipped, stopped: {stopReason}");
        return new ChoreHandlerResult(true, null, new
        {
            outcome = finished.Count == 0 ? "NothingToDo" : "Success",
            reason = finished.Count == 0 ? stopReason : null,
            stopped = stopReason,
            won = finished.Count(f => f.Result == "Victory"),
            lost = finished.Count(f => f.Result != "Victory"),
            fights,
            skipped,
            tokensLeft = await MainThread.RunAsync(Tokens),
            // Raider runs the Chore again after this long (the free refresh), doing other Chores meanwhile
            comeBackInSeconds = comeBackIn is { } wait ? (long?)Math.Ceiling(wait.TotalSeconds) : null,
            gemsCollected = 0
        });
    }

    /// <summary>One opponent: team selection, the power check, and the fight or a skip.</summary>
    private static async Task<object> FightOne(long opponentId, string opponentName, CancellationToken token)
    {
        var opened = await MainThread.RunAsync(() =>
        {
            var row = RowFor(Screens.Active(), opponentId);
            if (row == null)
            {
                return "the opponent is no longer on the list";
            }

            Call(row, "OnStartBattleClick");
            return null;
        });
        if (opened != null)
        {
            return new FightFailed(opponentName, opened);
        }

        if (await WaitFor(TeamDialogType, ScreenWait, token) == null)
        {
            return new FightFailed(opponentName, "the team selection screen did not open (a popup may be in the way)");
        }

        // Compare the teams, then start or back out. The screen fills the teams in as it loads: until they are all
        // there, read them again, and only give up (closing the screen) once that has taken too long
        var teamsDeadline = DateTime.UtcNow + TeamsLoadWait;
        Decision decision;
        while (true)
        {
            var lastTry = DateTime.UtcNow + TeamsReadAgain >= teamsDeadline;
            decision = await MainThread.RunAsync(() => Decide(lastTry));
            if (!decision.Loading || lastTry)
            {
                break;
            }

            await Task.Delay(TeamsReadAgain, token);
        }

        if (decision.Problem != null)
        {
            return new FightFailed(opponentName, decision.Problem, decision.Ours, decision.Theirs);
        }

        if (!decision.Fight)
        {
            // Back on the list before the next opponent
            await WaitFor(ListType, ScreenWait, token, requireUnblocked: true);
            return new Skipped(opponentName, decision.Ours!, decision.Theirs!);
        }

        // The game may play it as a quick battle (its own setting), straight to the result
        var deadline = DateTime.UtcNow + BattleWait;
        var finished = false;
        string? refused = null;
        // Each round's result as the screen between rounds shows it (not after the last round, nor in a quick battle)
        var betweenRounds = new Dictionary<int, string>();
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            finished = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, ResultType) != null || Screens.Find(open, RewardType) != null)
                {
                    return true;
                }

                if (Screens.Find(open, BetweenRoundsType) is { } between)
                {
                    ReadBetweenRounds(between, betweenRounds);
                }

                // The game refused the fight with a message (such as "opponent already defeated", when its saved
                // list was out of date): dismiss it and move on to the next opponent
                if (Screens.Find(open, MessageBoxType) is { } box)
                {
                    refused = Screens.DismissMessageBox(box);
                    return true;
                }

                if (Screens.Find(open, BattleHudType) is { } hud
                    && !Convert.ToBoolean(Screens.Value(hud, "_isAutoEnabled"))
                    && Convert.ToBoolean(Screens.Value(hud, "_isAutoModeInteractable")))
                {
                    Call(hud, "OnChangeModeHit");
                }

                return false;
            });
            if (finished)
            {
                break;
            }

            await Task.Delay(Poll, token);
        }

        if (!finished)
        {
            return new FightFailed(opponentName, $"the battle did not end within {BattleWait.TotalMinutes:0} minutes");
        }

        if (refused != null)
        {
            await MainThread.RunAsync(() =>
            {
                if (Screens.Find(Screens.Active(), TeamDialogType) is { } dialog)
                {
                    Call(dialog, "Close");
                }
            });
            return await WaitFor(ListType, ScreenWait, token, requireUnblocked: true) == null
                ? new FightFailed(opponentName, $"the game refused the fight ({refused}) and the list did not come back")
                : new Refused(opponentName, refused);
        }

        await Task.Delay(TimeSpan.FromSeconds(3), token);
        var result = await MainThread.RunAsync(ReadResult);
        var summaryRounds = new Dictionary<int, string>();

        // Close the summary and the rewards dialog (they have no Continue of their own) until the list is back. The
        // rewards dialog can cover the summary: its rounds are read whenever it shows, before anything is closed
        var closeDeadline = DateTime.UtcNow + ScreenWait;
        while (DateTime.UtcNow < closeDeadline)
        {
            var stillOpen = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                if (summaryRounds.Count == 0)
                {
                    ReadSummaryRounds(open, summaryRounds);
                }

                var dialog = Screens.Find(open, ResultType) ?? Screens.Find(open, RewardType);
                if (dialog == null)
                {
                    return false;
                }

                Call(dialog, "Close");
                return true;
            });
            if (!stillOpen)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), token);
        }

        var fight = new Fight(opponentName, result, TagTeamRounds.Combine(summaryRounds, betweenRounds), decision.Ours!, decision.Theirs!);
        return await WaitFor(ListType, ScreenWait, token, requireUnblocked: true) == null
            ? new FightFailed(opponentName, $"did not get back to the opponent list after the fight ({fight.Result})")
            : fight;
    }

    /// <summary>The fight's overall result from the summary dialog (or the rewards dialog when only that one is open).</summary>
    private static string ReadResult()
    {
        var open = Screens.Active();
        if (Screens.Find(open, ResultType) is { } summary)
        {
            return Convert.ToBoolean(Get(summary, "SummaryPlayerLost")) ? "Defeat" : "Victory";
        }

        if (Screens.Find(open, RewardType) is { } reward)
        {
            return Convert.ToBoolean(Screens.Value(reward, "_isBattleWon")) ? "Victory" : "Defeat";
        }

        return "Unknown";
    }

    /// <summary>
    /// The rounds the summary shows (main thread): its round rows (<c>Arena3x3RoundViewResult</c>, <c>_round</c> and
    /// <c>_battleResultType</c>), open as views of their own or held in its <c>_rounds</c>. Nothing while the summary is
    /// not open.
    /// </summary>
    private static void ReadSummaryRounds(List<Screens.OpenView> open, Dictionary<int, string> rounds)
    {
        if (Screens.Find(open, ResultType) is not { } summary)
        {
            return;
        }

        var rows = open.Where(v => v.ContextType == RoundRowType).Select(v => v.Context).ToList();
        if (rows.Count == 0)
        {
            rows = Items(Screens.Value(summary, "_rounds") ?? Get(summary, "_rounds")).Select(AsRealType).ToList();
        }

        for (var i = 0; i < rows.Count; i++)
        {
            try
            {
                var type = Screens.Value(rows[i], "_battleResultType");
                if (type == null)
                {
                    continue;
                }

                var round = Screens.Value(rows[i], "_round") is { } number ? Convert.ToInt32(number) : i;
                rounds[round] = TagTeamRounds.ResultName(Convert.ToInt32(type));
            }
            catch (Exception ex)
            {
                RaiderPlugin.Log.LogDebug($"{ChoreName}: could not read a round of the summary: {ex.GetBaseException().Message}");
            }
        }
    }

    /// <summary>The round the screen between rounds shows (<c>_round</c>, <c>_isVictory</c>) (main thread).</summary>
    private static void ReadBetweenRounds(object between, Dictionary<int, string> rounds)
    {
        try
        {
            if (Screens.Value(between, "_round") is { } round && Screens.Value(between, "_isVictory") is { } won)
            {
                rounds[Convert.ToInt32(round)] = Convert.ToBoolean(won) ? "Victory" : "Defeat";
            }
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogDebug($"{ChoreName}: could not read the round between rounds: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>Each squad's team power, in team order (squad <c>_index</c>).</summary>
    private static List<int> SquadPowers(object? squads)
    {
        if (squads == null)
        {
            return new List<int>();
        }

        return Items(Get(AsRealType(squads), "_heroesSquads"))
            .Select(AsRealType)
            .Select(s => (index: Convert.ToInt32(Screens.Value(s, "_index")), power: Convert.ToInt32(Get(s, "TeamPower"))))
            .OrderBy(s => s.index)
            .Select(s => s.power)
            .ToList();
    }

    private static async Task<string?> EnsureOnList(CancellationToken token)
    {
        var state = await MainThread.RunAsync(() =>
        {
            var open = Screens.Active();
            if (Blocked(open))
            {
                return "busy";
            }

            if (Screens.Find(open, ListType) != null)
            {
                return "open";
            }

            Screens.Open("Arena3x3Dialog");
            return "opening";
        });

        return state switch
        {
            "open" => null,
            "busy" => "Raid is in a fight, its team selection or its result screen; finish it, then run again",
            _ => await WaitFor(ListType, TimeSpan.FromSeconds(60), token, requireUnblocked: true) == null
                ? "the Tag Team Arena opponent list did not open (open it in Raid, then run again)"
                : null
        };
    }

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

    private static Next PickNext(ISet<long> seen)
    {
        var open = Screens.Active();
        var list = Screens.Find(open, ListType);
        if (list == null || Blocked(open))
        {
            return new Next { Problem = "Raid is not on the Tag Team Arena opponent list" };
        }

        var price = FightPrice(open);
        var account = GetRequired(GameAccess.GetUserWrapper()!, "Account");
        if (price == null || !Convert.ToBoolean(Call(account, "IsEnough", price)))
        {
            return new Next { Stop = $"no Tag Team Arena tokens left ({LogText.Amount(Tokens())})" };
        }

        foreach (var opponent in Opponents())
        {
            // Not fought (or skipped, or refused) earlier in this Run, and available now
            var id = Convert.ToInt64(Get(opponent, "UserId"));
            if (!seen.Contains(id) && RowFor(open, id) is { } row && Unavailable(opponent, row) == null)
            {
                return new Next { OpponentId = id, Opponent = OpponentName(opponent, row, id) };
            }
        }

        if (Convert.ToBoolean(Screens.Value(list, "_freeRefreshAvailable")))
        {
            return new Next { RefreshFree = true };
        }

        var timeLeft = Screens.Value(list, "_freeRefreshTimeLeft");
        return new Next
        {
            Stop = $"every listed opponent has been fought or skipped; free refresh in {timeLeft}",
            ComeBackIn = TimeLeft.Parse(timeLeft)
        };
    }

    /// <summary>
    /// Null when the opponent can be fought now, otherwise why not. Tag Team Arena keeps a status per round
    /// (<c>MultiStatus</c>) besides the overall <c>Status</c>, so both must say not fought; the list row must agree
    /// (<c>_opponentStatusId</c> 0) and must not be in quarantine or a league recalculation.
    /// </summary>
    private static string? Unavailable(object opponent, object? row)
    {
        if (Convert.ToInt32(Get(opponent, "Status")) != NotFought)
        {
            return $"already fought ({Get(opponent, "Status")})";
        }

        var rounds = Items(Get(opponent, "MultiStatus")).Select(Convert.ToInt32).ToList();
        if (rounds.Any(r => r != NotFought))
        {
            return $"rounds already fought ({string.Join(", ", rounds)})";
        }

        if (row == null)
        {
            return "not on the list";
        }

        if (Convert.ToInt32(Screens.Value(row, "_opponentStatusId")) != NotFought)
        {
            return $"the list shows it fought ({Screens.Value(row, "_opponentStatusId")})";
        }

        if (Convert.ToBoolean(Screens.Value(row, "_onQuarantine")) || Convert.ToBoolean(Screens.Value(row, "_leagueRecalculating")))
        {
            return "not available right now (quarantine or league recalculation)";
        }

        return null;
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
            if (Screens.Value(row, "_userName")?.ToString() is { } shown && !string.IsNullOrWhiteSpace(shown))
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

    private static bool Blocked(List<Screens.OpenView> open) =>
        open.Any(v => v.ContextType is TeamDialogType or BattleHudType or BetweenRoundsType or ResultType or RewardType or MessageBoxType);

    /// <summary>The stored opponent list (Arena3x3.Data.Opponents, walked by index).</summary>
    private static IEnumerable<object> Opponents()
    {
        var arena = GetRequired(GameAccess.GetUserWrapper()!, "Arena3x3");
        return Items(Get(GetRequired(arena, "Data"), "Opponents")).ToList();
    }

    private static List<int> EnemyPowers(object opponent)
    {
        try
        {
            return Items(Get(opponent, "MultiTeamSetup")).Select(t => Convert.ToInt32(Get(t, "CombatPower"))).ToList();
        }
        catch
        {
            return new List<int>();
        }
    }

    private static object? RowFor(List<Screens.OpenView> open, long userId) =>
        open.Where(v => v.ContextType == RowType)
            .Select(v => v.Context)
            .FirstOrDefault(row => Get(row, "_arenaOpponent") is { } o && Convert.ToInt64(Get(o, "UserId")) == userId);

    private static object? FightPrice(List<Screens.OpenView> open) =>
        open.Where(v => v.ContextType == RowType)
            .Select(v => Screens.Value(v.Context, "_startBattlePrice"))
            .FirstOrDefault(price => price != null);

    private static double Tokens()
    {
        var account = GetRequired(GetRequired(GameAccess.GetUserWrapper()!, "Account"), "AccountData");
        return Convert.ToDouble(Get(GetRequired(account, "Resources"), "Arena3X3Tokens"));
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
        /// <summary>With <see cref="Stop"/>: when the free refresh brings new opponents, if it could be read.</summary>
        public TimeSpan? ComeBackIn { get; init; }
        public string? Problem { get; init; }
    }

    /// <summary>Team selection's verdict: fight, or why not, with both sides' team powers.</summary>
    private sealed record Decision(bool Fight, List<int>? Ours, List<int>? Theirs, string? Problem, bool Loading = false);

    /// <summary>
    /// Team selection's verdict (main thread): fight (the battle is started), skip, or a problem (the screen is closed).
    /// Teams not all there yet are <see cref="Decision.Loading"/>, and the screen is left open, unless
    /// <paramref name="lastTry"/>.
    /// </summary>
    private static Decision Decide(bool lastTry)
    {
        var dialog = Screens.Find(Screens.Active(), TeamDialogType);
        if (dialog == null)
        {
            return new Decision(false, null, null, "the team selection screen closed");
        }

        var ours = SquadPowers(Get(dialog, "_userSquads"));
        var theirs = SquadPowers(Get(dialog, "_enemySquads"));
        if (TagTeamTeams.NotReady(ours, theirs) is { } notReady)
        {
            if (lastTry)
            {
                Call(dialog, "Close");
            }

            return new Decision(false, ours, theirs, notReady, Loading: !lastTry);
        }

        if (TagTeamTeams.Stronger(ours, theirs) < StrongerTeamsNeeded)
        {
            Call(dialog, "Close");
            return new Decision(false, ours, theirs, null);
        }

        Call(dialog, "StartBattle");
        return new Decision(true, ours, theirs, null);
    }

    private sealed record Fight(string Opponent, string Result, List<string> Rounds, List<int> OurTeamPowers, List<int> EnemyTeamPowers);

    private sealed record Skipped(string Opponent, List<int> OurTeamPowers, List<int> EnemyTeamPowers)
    {
        public string Reason => "fewer than 2 of your teams are stronger";
    }

    /// <summary>The game would not start the fight and said why; the Chore goes on with the next opponent.</summary>
    private sealed record Refused(string Opponent, string GameMessage);

    private sealed record FightFailed(string Opponent, string Reason, List<int>? OurTeamPowers = null, List<int>? EnemyTeamPowers = null);
}
