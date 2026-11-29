namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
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

    private const string Refresh = "Client.Model.Gameplay.MagicShop.Commands.RefreshMagicShopPrizesV2Cmd";
    private const string RefreshRequestType = "SharedModel.Meta.MagicShop.Dtos.RefreshPossibleRewardsRequestDto";

    /// <summary>
    /// Loads the Market's current items when its timed refresh is due, as opening the Market screen does: the game
    /// keeps the last items until then, and the server answers "This item is no longer available" to buying one of
    /// them. Only the free refresh (<c>RefreshMagicShopPrizesV2Cmd { IsFree = true }</c>, when
    /// <c>MagicShop.IsFreeRefreshAvailable()</c>), never a paid one. Skipped on a dry run. Null when the items are
    /// current, otherwise why the refresh failed (the Chore then goes on with what it has).
    /// </summary>
    public static async Task<string?> RefreshIfDueAsync(Dictionary<string, object>? parameters)
    {
        if (parameters != null && parameters.TryGetValue("dryRun", out var dry)
            && dry switch { bool b => b, JsonElement { ValueKind: JsonValueKind.True } => true, _ => false })
        {
            return null;
        }

        var args = await MainThread.RunAsync(() =>
        {
            if (!IsFreeRefreshDue())
            {
                return null;
            }

            var type = GameAccess.FindGameType(RefreshRequestType) ?? throw new GameMemberMissingException($"type {RefreshRequestType}");
            var request = New(type);
            (type.GetProperty("IsFree") ?? throw new GameMemberMissingException($"{RefreshRequestType}.IsFree")).SetValue(request, true);
            return new object?[] { request };
        });
        if (args == null)
        {
            return null;
        }

        var result = await GameCommands.RunAsync(Refresh, args, TimeSpan.FromSeconds(30),
            () => IsFreeRefreshDue() ? null : "the Market's free refresh is no longer due");
        if (result.Status == CommandStatus.Ok)
        {
            RaiderPlugin.Log.LogInfo("Market: loaded the current items (free refresh)");
            return null;
        }

        return result.Status == CommandStatus.Skipped ? null : $"the Market's free refresh failed: {result.Error}";
    }

    private static bool IsFreeRefreshDue() =>
        GameAccess.GetUserWrapper() is { } userWrapper
        && Convert.ToBoolean(Call(GetRequired(userWrapper, "MagicShop"), "IsFreeRefreshAvailable"));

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
                boughtItemIds = Items(Get(data, "PurchasedItems")).Select(item => Get(item, "Id")).ToList(),
                // True: these are last refresh's items; a real run loads the current ones first
                freeRefreshDue = Call(market, "IsFreeRefreshAvailable"),
                lastRefreshTime = Get(data, "LastRefreshTime")?.ToString()
            };
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetBaseException().Message})";
        }
    }
}
