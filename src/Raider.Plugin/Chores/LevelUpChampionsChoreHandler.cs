namespace Raider.Plugin.Chores;

using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Level up champions: when today's Daily quests ask for champion level-ups (LevelUpHero), feeds food champions to
/// another 1-star champion, one at a time, until the quest is completed, as a player does in the Tavern.
/// <para>
/// Food is only a champion that is safe to lose: 1 star, Common, level 1, not locked, in the main inventory (not a
/// Vault or the Bathhouse), without a marker, in no team preset and wearing no artifact. The champion fed is a 1-star
/// Common champion that passes the same checks and is not at its maximum level, the one with the most experience
/// first, so food goes to one champion. Nothing else is ever fed or fed to.
/// </para>
/// <para>
/// Game side: <c>UserWrapper.Heroes</c> (HeroesWrapper): <c>GetInventoryHeroes()</c> lists the Hero objects
/// (<c>Grade</c>, <c>Level</c>, <c>Locked</c>, <c>InInventory</c>, <c>Marker</c>, <c>Type.Rarity</c>),
/// <c>PresetsWithHero(id)</c> the team presets a champion is in, and <c>ArtifactData.ArtifactDataByHeroId</c> what it
/// wears. <c>LevelUpHeroCmd(int heroId, Il2CppStructArray&lt;int&gt; heroMaterialIds,
/// Il2CppStructArray&lt;BlackMarketItemId&gt; bmiMaterialIds, bool isFastFeeding, bool deactivateArtifacts)</c> feeds.
/// </para>
/// <para>Parameters: <c>dryRun</c>, <c>maxFeeds</c> (default 5).</para>
/// </summary>
internal sealed class LevelUpChampionsChoreHandler : IChoreHandler
{
    private const string ChoreName = "Level up champions";
    private const string LevelUp = "Client.Model.Gameplay.Heroes.Commands.LevelUpHeroCmd";
    private const string QuestKind = "LevelUpHero";
    private const int DefaultMaxFeeds = 5;

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        var log = RaiderPlugin.Log;
        if (!GameAccess.IsInGame())
        {
            return new ChoreHandlerResult(false, "No player is logged in to the game yet");
        }

        try
        {
            var plan = await MainThread.RunAsync(Plan);
            if (plan.Nothing != null)
            {
                log.LogInfo($"{ChoreName}: nothing to do ({plan.Nothing})");
                return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = plan.Nothing, gemsCollected = 0, details = plan });
            }

            if (Flag(parameters, "dryRun"))
            {
                return new ChoreHandlerResult(true, null, new { outcome = "DryRun", gemsCollected = 0, details = plan });
            }

            var maxFeeds = Number(parameters, "maxFeeds") ?? DefaultMaxFeeds;
            var fed = new List<string>();
            string? stopped = null;
            foreach (var food in plan.Food.Take(maxFeeds))
            {
                if (!await MainThread.RunAsync(QuestOpen))
                {
                    stopped = "the Level up champions Daily quest is done";
                    break;
                }

                var target = plan.Target!;
                // IL2CPP arrays are made on the main thread, where the game's runtime is attached
                var args = await MainThread.RunAsync(() => new object?[]
                {
                    target.Id, new Il2CppStructArray<int>(new[] { food.Id }), NoBrews(), false, false
                });
                var result = await GameCommands.RunAsync(
                    LevelUp,
                    args,
                    TimeSpan.FromSeconds(30),
                    () => Recheck(target.Id, food.Id));
                if (result.Status != CommandStatus.Ok)
                {
                    stopped = $"feeding {food} failed: {result.Error}";
                    break;
                }

                fed.Add(food.ToString());
                log.LogInfo($"{ChoreName}: fed {food} to {plan.Target}");
            }

            stopped ??= await MainThread.RunAsync(QuestOpen)
                ? $"fed the {fed.Count} food champion(s) allowed"
                : "the Level up champions Daily quest is done";
            if (fed.Count == 0)
            {
                return new ChoreHandlerResult(false, $"{ChoreName}: {stopped}", new { target = plan.Target?.ToString() });
            }

            var level = await MainThread.RunAsync(() => Hero(plan.Target!.Id) is { } hero ? Convert.ToInt32(Get(hero, "Level")) : 0);
            return new ChoreHandlerResult(true, null, new
            {
                outcome = "Success",
                stopped,
                target = plan.Target!.ToString(),
                levelNow = level,
                fed,
                gemsCollected = 0
            });
        }
        catch (Exception ex)
        {
            log.LogError($"{ChoreName} failed: {ex}");
            return new ChoreHandlerResult(false, $"{ChoreName} failed: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>The champion to level and the food for it (main thread).</summary>
    private static PlanInfo Plan()
    {
        if (!QuestOpen())
        {
            return new PlanInfo { Nothing = "NoLevelUpQuest" };
        }

        var heroes = GetRequired(GameAccess.GetUserWrapper()!, "Heroes");
        var safe = Items(Call(heroes, "GetInventoryHeroes"))
            .Where(hero => SafeToFeed(heroes, hero, requireLevelOne: false))
            .Select(hero => new Champion(
                Convert.ToInt32(Get(hero, "Id")),
                Name(hero),
                Convert.ToInt32(Get(hero, "Level")),
                Convert.ToInt32(Get(hero, "Experience")),
                Convert.ToInt32(Get(hero, "FullExperience"))))
            .ToList();

        // Not at its maximum level: a full Experience bar at the 1-star cap (level 10) shows it
        var target = safe
            .Where(c => c.Level < OneStarMaxLevel)
            .OrderByDescending(c => c.Level).ThenByDescending(c => c.Experience).ThenBy(c => c.Id)
            .FirstOrDefault();
        var food = safe.Where(c => c.Level == 1 && c.Id != target?.Id).OrderBy(c => c.Id).ToList();
        var info = new PlanInfo { Target = target, Food = food, SafeChampions = safe.Count };
        if (target == null)
        {
            info.Nothing = "NoChampionToLevel";
        }
        else if (food.Count == 0)
        {
            info.Nothing = "NoFoodChampion";
        }

        return info;
    }

    private const int OneStarMaxLevel = 10;

    /// <summary>
    /// 1 star, Common, not locked, in the main inventory, no marker, in no team preset, wearing nothing; level 1 when
    /// <paramref name="requireLevelOne"/>.
    /// </summary>
    private static bool SafeToFeed(object heroes, object hero, bool requireLevelOne)
    {
        if (Get(hero, "Grade")?.ToString() != "Stars1"
            || Convert.ToBoolean(Get(hero, "Locked"))
            || !Convert.ToBoolean(Get(hero, "InInventory"))
            || Convert.ToBoolean(Get(hero, "InStorage"))
            || Convert.ToBoolean(Get(hero, "InBathhouse"))
            || Convert.ToBoolean(Get(hero, "IsBoss"))
            || (Get(hero, "Marker")?.ToString() ?? "None") != "None"
            || (requireLevelOne && Convert.ToInt32(Get(hero, "Level")) != 1))
        {
            return false;
        }

        var type = Get(hero, "Type");
        if (type == null || Get(type, "Rarity")?.ToString() != "Common")
        {
            return false;
        }

        var id = Convert.ToInt32(Get(hero, "Id"));
        if (Items(Call(heroes, "PresetsWithHero", id)).Any())
        {
            return false;
        }

        return !WearsArtifacts(heroes, id);
    }

    private static bool WearsArtifacts(object heroes, int heroId)
    {
        var byHero = Get(GetRequired(heroes, "ArtifactData"), "ArtifactDataByHeroId");
        if (byHero == null || !Convert.ToBoolean(Call(byHero, "ContainsKey", heroId)))
        {
            return false;
        }

        var worn = Call(byHero, "get_Item", heroId);
        return worn != null && Items(Get(worn, "ArtifactIdByKind")).Any();
    }

    /// <summary>An empty Il2CppStructArray&lt;BlackMarketItemId&gt;: no XP brews are fed.</summary>
    private static object NoBrews()
    {
        var itemId = GameAccess.FindGameType(BlackMarketItemIdName)
            ?? throw new GameMemberMissingException($"type {BlackMarketItemIdName}");
        return Activator.CreateInstance(typeof(Il2CppStructArray<>).MakeGenericType(itemId), 0L)!;
    }

    private const string BlackMarketItemIdName = "SharedModel.Meta.BlackMarket.BlackMarketItemId";

    private static bool QuestOpen() =>
        GameAccess.GetUserWrapper() is { } userWrapper
        && DoDailyQuestsChoreHandler.Today(userWrapper).Any(q => q.Kind == QuestKind && q.State is "New" or "Active");

    private static object? Hero(int id) =>
        Call(GetRequired(GameAccess.GetUserWrapper()!, "Heroes"), "GetHero", id);

    /// <summary>Right before each feed (main thread): the food must still be safe to lose, the target still there.</summary>
    private static string? Recheck(int targetId, int foodId)
    {
        var heroes = GetRequired(GameAccess.GetUserWrapper()!, "Heroes");
        var food = Call(heroes, "GetHero", foodId);
        if (food == null || !SafeToFeed(heroes, food, requireLevelOne: true))
        {
            return $"champion {foodId} is no longer safe to feed";
        }

        return Call(heroes, "GetHero", targetId) == null ? $"champion {targetId} is gone" : null;
    }

    private static string Name(object hero)
    {
        try
        {
            var type = Get(hero, "Type");
            var name = type == null ? null : Get(type, "Name");
            return (name == null ? null : Get(name, "DefaultValue")?.ToString() ?? Get(name, "Key")?.ToString()) ?? $"type {Get(hero, "TypeId")}";
        }
        catch
        {
            return $"type {Get(hero, "TypeId")}";
        }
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

    private sealed class PlanInfo
    {
        public string? Nothing { get; set; }
        public Champion? Target { get; init; }
        public List<Champion> Food { get; init; } = new();
        public int SafeChampions { get; init; }
        public string? TargetName => Target?.ToString();
        public int FoodCount => Food.Count;
    }

    private sealed record Champion(int Id, string Name, int Level, int Experience, int FullExperience)
    {
        public override string ToString() => $"{Name} #{Id} (level {Level})";
    }
}
