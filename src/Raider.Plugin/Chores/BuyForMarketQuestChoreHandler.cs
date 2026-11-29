namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Buy for the Market quest: when today's Daily quests ask for Market purchases (PurchaseItemInMagicShop) and the
/// quest is still open, buys what it needs from the Market: a shard when one is for sale, otherwise the cheapest item,
/// as many as the quest still needs. It runs after Buy Market shards, so it only buys when that bought nothing.
/// <para>
/// Spending guard, as Buy Market shards: only items priced in silver and nothing else
/// (<see cref="ResourcesPrice.SilverOnly"/>), in unlocked slots (<see cref="MarketSlots"/>); never anything that
/// costs gems. Right before each buy the quest must still be open and the item still there at a silver-only price.
/// </para>
/// <para>
/// Game side: <c>UserWrapper.MagicShop.GetAvailableItems()</c> (MagicShopItem: <c>Id</c>, <c>TypeId</c>,
/// <c>Price</c>), <c>BuyMagicShopItemCmd(itemId)</c>.
/// </para>
/// </summary>
internal sealed class BuyForMarketQuestChoreHandler : IChoreHandler
{
    private const string Buy = "Client.Model.Gameplay.MagicShop.Commands.BuyMagicShopItemCmd";
    private const string QuestKind = "PurchaseItemInMagicShop";

    /// <summary>MagicShopItemTypeId values of shards: bought first when for sale.</summary>
    private static readonly HashSet<int> ShardTypes = new() { 1, 2 };

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        // The Market's items are only current once its timed refresh is loaded (see MarketSlots.RefreshIfDueAsync)
        if (await MarketSlots.RefreshIfDueAsync(parameters) is { } problem)
        {
            RaiderPlugin.Log.LogWarning($"Buy for the Market quest: {problem}");
        }

        return await ChoreRun.ExecuteAsync("Buy for the Market quest", parameters, Plan);
    }

    private static ChorePlan Plan(object userWrapper)
    {
        var quest = DoDailyQuestsChoreHandler.Today(userWrapper)
            .FirstOrDefault(q => q.Kind == QuestKind && q.State is "New" or "Active");
        if (quest == null)
        {
            return ChorePlan.Nothing("NoMarketQuest");
        }

        var still = Math.Max(1, quest.Needed - (int)quest.Progress);
        var market = GetRequired(userWrapper, "MagicShop");
        var unlocked = MarketSlots.UnlockedItemIds(market);
        var forSilver = Items(Call(market, "GetAvailableItems"))
            .Select(item => new
            {
                Id = Convert.ToInt32(Get(item, "Id")),
                Type = Convert.ToInt32(Get(item, "TypeId")),
                Silver = ResourcesPrice.SilverOnly(Get(item, "Price")),
                Price = ResourcesPrice.Describe(Get(item, "Price"))
            })
            .Where(i => i.Silver != null && unlocked.Contains(i.Id))
            .ToList();
        var shardsForSale = forSilver.Any(i => ShardTypes.Contains(i.Type));
        var chosen = forSilver
            .OrderByDescending(i => ShardTypes.Contains(i.Type))
            .ThenBy(i => i.Silver)
            .Take(still)
            .ToList();
        var details = new
        {
            quest = $"{quest.Progress}/{quest.Needed}",
            shardsForSale,
            forSilver = forSilver.Select(i => new { itemId = i.Id, type = i.Type, price = i.Price }),
            slots = MarketSlots.Describe(market)
        };
        if (chosen.Count == 0)
        {
            return ChorePlan.Nothing("NothingForSilver", details);
        }

        var commands = chosen
            .Select(i => new PlannedCommand(Buy, new object?[] { i.Id },
                new { itemId = i.Id, type = i.Type, shard = ShardTypes.Contains(i.Type), silver = i.Silver },
                () => Recheck(i.Id)))
            .ToList();
        return new ChorePlan(commands, "", details);
    }

    /// <summary>Right before each buy (main thread): the quest still open, the item still there for silver only.</summary>
    private static string? Recheck(int itemId)
    {
        if (GameAccess.GetUserWrapper() is not { } userWrapper)
        {
            return "no logged-in player state";
        }

        if (!DoDailyQuestsChoreHandler.Today(userWrapper).Any(q => q.Kind == QuestKind && q.State is "New" or "Active"))
        {
            return "the Market Daily quest is done";
        }

        var market = GetRequired(userWrapper, "MagicShop");
        var item = Call(market, "GetItem", itemId);
        if (item == null)
        {
            return "the item is no longer in the Market";
        }

        if (!MarketSlots.UnlockedItemIds(market).Contains(itemId))
        {
            return "the item is in a locked Market slot";
        }

        return ResourcesPrice.SilverOnly(Get(item, "Price")) != null ? null : "the item no longer costs only silver";
    }
}
