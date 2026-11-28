namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Which Market items sit in slots the player has unlocked.
/// <para>
/// Game side: <c>MagicShop.MagicShopData</c> (UserMagicShopData) holds the Market's <c>Items</c> in slot order and
/// the player's <c>SlotCount</c>; only the first <c>SlotCount</c> slots are open, the rest are shown locked (and
/// unlocked with gems), so an item there cannot be bought.
/// </para>
/// </summary>
internal static class MarketSlots
{
    /// <summary>The ids of the items in unlocked slots.</summary>
    public static HashSet<int> UnlockedItemIds(object market)
    {
        var data = GetRequired(market, "MagicShopData");
        var slots = Convert.ToInt32(Get(data, "SlotCount"));
        return Items(Get(data, "Items"))
            .Take(slots)
            .Select(item => Convert.ToInt32(Get(item, "Id")))
            .ToHashSet();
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
                itemIdsInSlotOrder = Items(Get(data, "Items")).Select(item => Get(item, "Id")).ToList()
            };
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetBaseException().Message})";
        }
    }
}
