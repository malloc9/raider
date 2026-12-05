namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Open Mystery shards, a step of Do Daily quests: when today's Daily quests ask for summons (SummonHero) and the
/// quest is still open, summons from Mystery shards in the Portal as a player does (Summon x1, once per shard), as
/// many as the quest still needs and the player has, and stops as soon as the quest is completed. Nothing is
/// summoned when no such quest is open.
/// <para>
/// Game side: <c>UserWrapper.Shards.GetShard(ShardTypeId.Mystery)</c> (SharedModel.Meta.Shards.Shard) holds the
/// player's <c>Count</c>. Issuing <c>OpenShardsCmd(ShardTypeId, count)</c> directly is rejected by the game server
/// (build 11.95), so the Chore uses the Portal screen: <c>Routing.Open(ViewKey.PortalDialog)</c> opens
/// <c>PortalDialogContext</c>, whose <c>_summonTab</c> (SummonTabContext) selects a shard with
/// <c>SelectShardTypeId(1)</c> and summons one with <c>SingleSummon()</c>. A summon is done when the shard count has
/// gone down and the Portal is no longer <c>_uiBlocked</c>; any screen the summon opens on top (the champion's info,
/// a message) is closed before the next one. The game refuses a summon it cannot do, for example a full roster.
/// </para>
/// <para>
/// Runs as a job (summons animate). Parameters: <c>dryRun</c>, <c>count</c> (at most how many to open; default what
/// the quest still needs).
/// </para>
/// </summary>
internal sealed class OpenMysteryShardsChoreHandler : IChoreHandler
{
    private const string ChoreName = "Open Mystery shards";
    private const string ShardTypeIdName = "SharedModel.Meta.Shards.ShardTypeId";
    private const string PortalType = "Client.ViewModel.Contextes.PortalDialogContext";
    private const int MysteryShard = 1;
    private const string QuestKind = "SummonHero";
    private const string QuestDone = "the Summon champions Daily quest is done";

    private static readonly TimeSpan JobLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ScreenWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SummonWait = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

    /// <summary>Screens a summon may open on top of the Portal; each is closed before the next summon.</summary>
    private static readonly string[] AfterSummonScreens =
    {
        "Client.ViewModel.Contextes.PortalDialog.PortalHeroInfoDialogContext",
        "Client.ViewModel.Contextes.SummonedSoulOverlay.SummonedSoulOverlayContext",
        "Client.ViewModel.Contextes.HeroTypeInfoOverlayContext",
    };

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        if (!GameAccess.IsInGame())
        {
            return new ChoreHandlerResult(false, "No player is logged in to the game yet");
        }

        var details = await MainThread.RunAsync(() => Details(Count(parameters)));
        if (details.Quest == null)
        {
            RaiderPlugin.Log.LogInfo($"{ChoreName}: nothing to do (NoSummonQuest)");
            return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = "NoSummonQuest", gemsCollected = 0, details });
        }

        if (details.Opening <= 0)
        {
            RaiderPlugin.Log.LogInfo($"{ChoreName}: nothing to do ({(details.MysteryShards <= 0 ? "NoMysteryShards" : "NoneWanted")})");
            return new ChoreHandlerResult(true, null, new
            {
                outcome = "NothingToDo",
                reason = details.MysteryShards <= 0 ? "NoMysteryShards" : "NoneWanted",
                gemsCollected = 0,
                details
            });
        }

        if (Flag(parameters, "dryRun"))
        {
            return new ChoreHandlerResult(true, null, new { outcome = "DryRun", gemsCollected = 0, details });
        }

        return ChoreJobs.Start(ChoreName, JobLimit, (report, token) => SummonAll(details.Opening, report, token));
    }

    private static DetailsInfo Details(int? count)
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("no logged-in player state");
        var quest = OpenQuest(userWrapper);
        // Progress can read 0 on a quest already under way, so this is at most what is opened: each summon first
        // checks that the quest is still open
        var stillNeeded = quest == null ? 0 : Math.Max(1, quest.Needed - (int)quest.Progress);
        var wanted = Math.Min(count ?? stillNeeded, stillNeeded);
        var have = MysteryShards();
        var heroes = GetRequired(userWrapper, "Heroes");
        return new DetailsInfo
        {
            Quest = quest == null ? null : $"{quest.Description} {quest.Progress}/{quest.Needed}",
            MysteryShards = have,
            Wanted = wanted,
            Opening = Math.Min(wanted, have),
            RosterChampions = Convert.ToInt32(Get(heroes, "InventoryHeroesCount")),
            RosterSlots = Convert.ToInt32(Get(heroes, "InventorySlotsCount"))
        };
    }

    private static async Task<ChoreHandlerResult> SummonAll(int count, Action<object> report, CancellationToken token)
    {
        var log = RaiderPlugin.Log;
        var summoned = 0;
        string? stopped = null;
        for (var n = 1; n <= count; n++)
        {
            token.ThrowIfCancellationRequested();
            if (await MainThread.RunAsync(() => OpenQuest(GameAccess.GetUserWrapper()!) == null))
            {
                stopped = QuestDone;
                break;
            }

            var problem = await SummonOneAsync(token);
            if (problem != null)
            {
                stopped = problem;
                break;
            }

            summoned++;
            report(new { summon = n });
            log.LogInfo($"{ChoreName}: summon {n} done");
        }

        await ClosePortal();
        var left = await MainThread.RunAsync(MysteryShards);
        log.LogInfo($"{ChoreName}: {summoned} summoned, stopped: {stopped ?? $"opened the {summoned} shard(s) asked for"}, {left} Mystery shard(s) left");
        if (summoned == 0 && stopped == QuestDone)
        {
            return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = "NoSummonQuest", gemsCollected = 0 });
        }

        if (summoned == 0)
        {
            return new ChoreHandlerResult(false, $"{ChoreName}: {stopped ?? "nothing was summoned"}", new { mysteryShardsLeft = left });
        }

        return new ChoreHandlerResult(true, null, new
        {
            outcome = "Success",
            summoned,
            stopped = stopped ?? $"opened the {summoned} shard(s) asked for",
            mysteryShardsLeft = left,
            gemsCollected = 0
        });
    }

    /// <summary>
    /// Summons once from a Mystery shard in the Portal (Summon x1), opening the Portal when it is not open, and waits
    /// for the summon to finish. Null when done, otherwise why not. Also used by Level up champions to get food.
    /// </summary>
    internal static async Task<string?> SummonOneAsync(CancellationToken token)
    {
        if (await MainThread.RunAsync(() => SummonTab() == null))
        {
            var opened = await OpenPortal(token);
            if (opened != null)
            {
                return opened;
            }
        }

        var before = await MainThread.RunAsync(MysteryShards);
        if (before <= 0)
        {
            return "no Mystery shard left";
        }

        var start = await MainThread.RunAsync(() =>
        {
            var summonTab = SummonTab();
            if (summonTab == null)
            {
                return "the Portal's Summon tab is not open";
            }

            Call(summonTab, "SelectShardTypeId", MysteryShard);
            if (Convert.ToInt32(Screens.Value(summonTab, "_selectedShardTypeId")) != MysteryShard)
            {
                return "the Portal did not select the Mystery shard";
            }

            Call(summonTab, "SingleSummon");
            return null;
        });
        return start ?? await WaitForSummon(before, token);
    }

    /// <summary>Closes the Portal and what a summon opened on top, when open.</summary>
    internal static Task ClosePortalAsync() => ClosePortal();

    /// <summary>How many Mystery shards the player has (main thread).</summary>
    internal static int MysteryShardCount() => MysteryShards();

    /// <summary>
    /// Waits until the shard count went down and the Portal is free again, closing what the summon opens on top;
    /// null when done, otherwise why not.
    /// </summary>
    private static async Task<string?> WaitForSummon(int before, CancellationToken token)
    {
        var deadline = DateTime.UtcNow + SummonWait;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            var state = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                if (Screens.Find(open, Screens.MessageBoxType) is { } box)
                {
                    var message = Screens.DismissMessageBox(box);
                    return MysteryShards() < before ? "wait" : "refused:" + message;
                }

                foreach (var type in AfterSummonScreens)
                {
                    if (Screens.Find(open, type) is { } screen)
                    {
                        Call(screen, "Close");
                        return "wait";
                    }
                }

                var portal = Screens.Find(open, PortalType);
                var blocked = portal != null && Convert.ToBoolean(Screens.Value(portal, "_uiBlocked"));
                return MysteryShards() < before && portal != null && !blocked ? "done" : "wait";
            });
            if (state == "done")
            {
                return null;
            }

            if (state.StartsWith("refused:"))
            {
                return $"the game refused the summon: {state["refused:".Length..]}";
            }

            await Task.Delay(Poll, token);
        }

        return $"the summon did not finish within {SummonWait.TotalSeconds:0} seconds";
    }

    private static async Task<string?> OpenPortal(CancellationToken token)
    {
        var open = await MainThread.RunAsync(() => Screens.Find(Screens.Active(), PortalType) != null);
        if (!open)
        {
            await MainThread.RunAsync(() =>
            {
                Screens.Open("PortalDialog");
                return true;
            });
        }

        var deadline = DateTime.UtcNow + ScreenWait;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            if (await MainThread.RunAsync(() => SummonTab() != null))
            {
                return null;
            }

            await Task.Delay(Poll, token);
        }

        return "the Portal did not open on its Summon tab (a popup may be in the way)";
    }

    private static async Task ClosePortal()
    {
        for (var i = 0; i < 5; i++)
        {
            var closed = await MainThread.RunAsync(() =>
            {
                var open = Screens.Active();
                foreach (var type in AfterSummonScreens)
                {
                    if (Screens.Find(open, type) is { } screen)
                    {
                        Call(screen, "Close");
                        return false;
                    }
                }

                if (Screens.Find(open, PortalType) is { } portal)
                {
                    Call(portal, "Close");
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

    /// <summary>The Portal's Summon tab, when the Portal is open on it (main thread).</summary>
    private static object? SummonTab()
    {
        var portal = Screens.Find(Screens.Active(), PortalType);
        if (portal == null || Get(portal, "Current")?.ToString() != "Summon")
        {
            return null;
        }

        return Get(portal, "_summonTab") is { } tab ? AsRealType(tab) : null;
    }

    private static DoDailyQuestsChoreHandler.DailyQuest? OpenQuest(object userWrapper) =>
        DoDailyQuestsChoreHandler.Today(userWrapper).FirstOrDefault(q => q.Kind == QuestKind && q.State is "New" or "Active");

    private static int MysteryShards()
    {
        var shards = GetRequired(GameAccess.GetUserWrapper()!, "Shards");
        var typeId = Enum.ToObject(
            GameAccess.FindGameType(ShardTypeIdName) ?? throw new GameMemberMissingException($"type {ShardTypeIdName}"),
            MysteryShard);
        var shard = Call(shards, "GetShard", typeId);
        return shard == null ? 0 : Convert.ToInt32(Get(shard, "Count"));
    }

    private static bool Flag(Dictionary<string, object>? parameters, string name) =>
        parameters != null && parameters.TryGetValue(name, out var value)
        && value switch { bool b => b, JsonElement { ValueKind: JsonValueKind.True } => true, _ => false };

    private static int? Count(Dictionary<string, object>? parameters) =>
        parameters != null && parameters.TryGetValue("count", out var value)
            ? value switch
            {
                int i => i,
                long l => (int)l,
                JsonElement { ValueKind: JsonValueKind.Number } e => e.GetInt32(),
                _ => null
            }
            : null;

    private sealed class DetailsInfo
    {
        public string? Quest { get; init; }
        public int MysteryShards { get; init; }
        public int Wanted { get; init; }
        public int Opening { get; init; }
        public int RosterChampions { get; init; }
        public int RosterSlots { get; init; }
    }
}
