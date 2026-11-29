namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Buy Market shards: buys every Mystery and Ancient shard in the Market that is priced in silver; nothing that costs
/// gems.
/// <para>
/// Game side: the Market is <c>UserWrapper.MagicShop</c> (Client.Model.Gameplay.MagicShop.MagicShopWrapper);
/// <c>GetAvailableItems()</c> lists its MagicShopItems, each with a <c>TypeId</c> (MagicShopItemTypeId: ShardMystery 1,
/// ShardAncient 2) and a <c>Price</c> (SharedModel.Meta.Account.Resources); <c>BuyMagicShopItemCmd(itemId)</c> buys one.
/// Only items in unlocked slots can be bought (<see cref="MarketSlots"/>). The game refuses a buy the player cannot
/// afford.
/// </para>
/// <para>
/// Spending guard: a shard is bought only if its price reads as silver and nothing else
/// (<see cref="ResourcesPrice.SilverOnly"/>); anything priced in gems, or unreadable, is left alone. The price is
/// read again on the main thread immediately before the buy command is created.
/// </para>
/// </summary>
internal sealed class BuyMarketShardsChoreHandler : IChoreHandler
{
    private const string Buy = "Client.Model.Gameplay.MagicShop.Commands.BuyMagicShopItemCmd";

    /// <summary>MagicShopItemTypeId values of the shards this Chore buys.</summary>
    private static readonly Dictionary<int, string> ShardTypes = new() { { 1, "Mystery shard" }, { 2, "Ancient shard" } };

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        // The Market's items are only current once its timed refresh is loaded (see MarketSlots.RefreshIfDueAsync)
        if (await MarketSlots.RefreshIfDueAsync(parameters) is { } problem)
        {
            RaiderPlugin.Log.LogWarning($"Buy Market shards: {problem}");
        }

        return await ChoreRun.ExecuteAsync("Buy Market shards", parameters, Plan);
    }

    private static ChorePlan Plan(object userWrapper)
    {
        var market = GetRequired(userWrapper, "MagicShop");
        var shards = Items(Call(market, "GetAvailableItems"))
            .Where(item => ShardTypes.ContainsKey(Convert.ToInt32(Get(item, "TypeId"))))
            .ToList();
        if (shards.Count == 0)
        {
            return ChorePlan.Nothing("NoShardsInMarket");
        }

        var unlocked = MarketSlots.UnlockedItemIds(market);
        var commands = new List<PlannedCommand>();
        var seen = new List<object>();
        // Cheapest first, so as many as possible are bought when silver runs short
        foreach (var (item, silver) in shards
                     .Select(item => (item, silver: ResourcesPrice.SilverOnly(Get(item, "Price"))))
                     .OrderBy(x => x.silver ?? double.MaxValue))
        {
            var id = Convert.ToInt32(Get(item, "Id"));
            var shard = ShardTypes[Convert.ToInt32(Get(item, "TypeId"))];
            var locked = !unlocked.Contains(id);
            var buy = silver != null && !locked;
            seen.Add(new { itemId = id, shard, price = ResourcesPrice.Describe(Get(item, "Price")), locked, bought = buy });
            if (buy)
            {
                commands.Add(new PlannedCommand(Buy, new object?[] { id }, new { itemId = id, shard, silver }, () => Recheck(id)));
            }
        }

        var details = new { marketShards = seen, slots = MarketSlots.Describe(market) };
        return commands.Count == 0 ? ChorePlan.Nothing("NoShardsForSilver", details) : new ChorePlan(commands, "", details);
    }

    /// <summary>Runs on the main thread right before buying: the shard must still be there and still cost only silver.</summary>
    private static string? Recheck(int itemId)
    {
        var market = GameAccess.GetUserWrapper() is { } userWrapper ? Get(userWrapper, "MagicShop") : null;
        var item = market == null ? null : Call(market, "GetItem", itemId);
        if (item == null)
        {
            return "the shard is no longer in the Market";
        }

        if (!MarketSlots.UnlockedItemIds(market!).Contains(itemId))
        {
            return "the shard is in a locked Market slot";
        }

        return ResourcesPrice.SilverOnly(Get(item, "Price")) != null ? null : "the shard no longer costs only silver";
    }
}
