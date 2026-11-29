namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Which Market items sit in slots the player has unlocked.
/// <para>
/// Game side: <c>MagicShop.MagicShopData</c> (UserMagicShopData) holds the Market's <c>Items</c> in slot order and
/// the player's <c>SlotCount</c>; only the first <c>SlotCount</c> slots are open, the rest are shown locked (and
/// unlocked with gems), so an item there cannot be bought. Items already bought are in <c>PurchasedItems</c>.
/// </para>
/// </summary>
internal static class MarketSlots
{
    /// <summary>
    /// The ids of the items in unlocked slots. A bought item leaves <c>Items</c> for <c>PurchasedItems</c> but keeps
    /// its slot, so the slots are counted over both, in item id order (ids follow slot order, seen live on build
    /// 11.95): counting <c>Items</c> alone would move an item from a locked slot into an unlocked one after a buy,
    /// and the game server rejects buying it.
    /// </summary>
    public static HashSet<int> UnlockedItemIds(object market)
    {
        var data = GetRequired(market, "MagicShopData");
        var slots = Convert.ToInt32(Get(data, "SlotCount"));
        var forSale = Items(Get(data, "Items")).Select(item => Convert.ToInt32(Get(item, "Id"))).ToList();
        var bought = Items(Get(data, "PurchasedItems")).Select(item => Convert.ToInt32(Get(item, "Id")));
        var unlockedSlots = forSale.Concat(bought).Distinct().OrderBy(id => id).Take(slots).ToHashSet();
        return forSale.Where(unlockedSlots.Contains).ToHashSet();
    }

    /// <summary>The Market's slot layout, for a Chore's report.</summary>
    public static object Describe(object market)
    {
        try
        {
            var data = GetRequired(market, "MagicShopData");
            return new
            {
                slotCount = Get(data, "SlotCount"),
                itemIdsInSlotOrder = Items(Get(data, "Items")).Select(item => Get(item, "Id")).ToList(),
                boughtItemIds = Items(Get(data, "PurchasedItems")).Select(item => Get(item, "Id")).ToList()
            };
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetBaseException().Message})";
        }
    }
}
