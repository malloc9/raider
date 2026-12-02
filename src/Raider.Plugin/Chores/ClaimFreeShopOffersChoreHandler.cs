namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Claim free Shop offers: takes Shop offers that cost nothing; nothing priced in real money, gems or silver.
/// <para>
/// Game side (the game calls the Shop the Bank): <c>UserWrapper.Offers</c>
/// (Client.Model.Gameplay.Bank.Offers.OffersWrapper) holds the player's offers:
/// <list type="bullet">
/// <item>Give offers (SharedModel.Meta.Offers.UserOffer) in <c>OffersData.GiveOffers</c> and <c>OpenOffers</c>, plus the
/// free step of each combo chain from <c>AvailableFreeComboOffer(tab)</c>. Free gifts are flagged <c>IsFreeOffer</c>;
/// a combo chain (the Packs tab) mixes paid steps with free ones. Neither kind has a store price (<c>PriceId</c> -1).
/// A free combo step is locked (the server refuses it) until the paid step before it is bought, so only the step
/// <c>AvailableFreeComboOffer</c> returns is taken.
/// <c>PurchaseGiveOfferCmd(id, name, activate, isAutoBattle)</c> takes one.</item>
/// <item>Static offers (SharedModel.Meta.Offers.StaticOffers.ClientStaticOffer) in <c>Static</c>; the free ones are
/// regular offers on a cooldown with no store price (<c>PriceId</c> empty) and no in-game <c>Price</c>, such as the
/// Packs tab's daily Mystery Shard and weekly Ancient Shard.
/// <c>CanBuy(offer)</c> says whether the player may still take it;
/// <c>PurchaseStaticOfferCmd(offerId, name, activate, isAutoBattle, count)</c> takes one.</item>
/// </list>
/// </para>
/// <para>
/// Spending guard: a give offer counts as free only if it has no store price (<c>PriceId</c> -1), is a free gift or a
/// combo chain step, its in-game price reads as zero
/// (<see cref="ResourcesPrice"/>) and it is not already bought or closed; a static offer only if it is a regular
/// offer with no store or dynamic price, it lists no in-game price or one that reads as zero, it has a purchase limit,
/// and the game says it can be bought. Anything unreadable counts as not
/// free. Each offer is checked again on the main thread immediately before its command is created.
/// </para>
/// <para>
/// The Bastion's Shop button shows "FREE" when something there is free (see <see cref="ReadShopBadge"/>). Its badge is
/// reported with every plan; when it shows free and nothing above is free, the Chore fails with the badge and the
/// offers it saw, so a kind of free item it cannot take yet is noticed rather than passed over.
/// </para>
/// </summary>
internal sealed class ClaimFreeShopOffersChoreHandler : IChoreHandler
{
    private const string PurchaseGiveOffer = "Client.Model.Gameplay.Bank.Payments.Commands.PurchaseGiveOfferCmd";
    private const string PurchaseStaticOffer = "Client.Model.Gameplay.Bank.Payments.Commands.PurchaseStaticOfferCmd";

    /// <summary>OfferStateId values after which an offer can no longer be taken.</summary>
    private const int StateBought = 8;
    private const int StateClosed = 10;

    /// <summary>StaticOfferTypeId.Regular.</summary>
    private const int StaticOfferRegular = 1;

    /// <summary>UserOffer.PriceId of an offer with no store (real-money) price.</summary>
    private const int NoStorePrice = -1;

    /// <summary>OfferTypeId.ComboOffer: a step of a combo chain in the Packs tab.</summary>
    private const int OfferTypeCombo = 25;

    /// <summary>The Bastion's on-screen controls, holding the Shop (Bank) button.</summary>
    private const string VillageHudType = "Client.ViewModel.Contextes.VillageHUDContext";

    /// <summary>BankIndicator values on the Shop button that mean something is free to take.</summary>
    private const string IndicatorGift = "Gift";
    private const string IndicatorClaimItems = "ClaimItems";

    /// <summary>BankTab values, the Shop's tabs (Packages is the Packs tab).</summary>
    private static readonly int[] BankTabs = { 1, 2, 3, 4, 5 };

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ChoreRun.ExecuteAsync("Claim free Shop offers", parameters, Plan);

    private static ChorePlan Plan(object userWrapper)
    {
        var offers = GetRequired(userWrapper, "Offers");
        var commands = new List<PlannedCommand>();
        var seen = new List<object>();

        var claimableCombo = ClaimableComboIds(offers);

        // In id order: a combo chain's earlier steps come before its later ones
        foreach (var offer in GiveOffers(offers).OrderBy(o => Convert.ToInt32(Get(o, "Id"))))
        {
            var id = Convert.ToInt32(Get(offer, "Id"));
            var why = WhyGiveOfferNotFree(offer, claimableCombo);
            var item = new { kind = "give", offerId = id, type = Get(offer, "TypeId")?.ToString() };
            seen.Add(new
            {
                item.kind,
                item.offerId,
                item.type,
                state = Get(offer, "StateId")?.ToString(),
                priceId = Get(offer, "PriceId"),
                isFreeOffer = Get(offer, "IsFreeOffer"),
                price = ResourcesPrice.Describe(Get(offer, "Price")),
                free = why == null,
                notFreeBecause = why
            });
            if (why == null)
            {
                commands.Add(new PlannedCommand(
                    PurchaseGiveOffer, new object?[] { id, "", false, null }, item, () => RecheckGiveOffer(id)));
            }
        }

        foreach (var offer in Items(Get(offers, "Static")))
        {
            var id = Convert.ToInt32(Get(offer, "OfferId"));
            var why = WhyStaticOfferNotFree(offers, offer);
            var item = new { kind = "static", offerId = id, type = Get(offer, "TypeId")?.ToString() };
            seen.Add(new
            {
                item.kind,
                item.offerId,
                item.type,
                title = Try(() => Get(offer, "Title")?.ToString()),
                storePrice = Try(() => HasStorePrice(offer)),
                price = ResourcesPrice.Describe(Get(offer, "Price")),
                prize = Try(() => DescribePrize(Get(offer, "Prize"))),
                limit = Try(() => Get(offer, "PurchaseLimit") is { } l ? $"{Get(l, "Amount")} {Get(l, "Type")}" : null),
                canBuy = Try(() => Call(offers, "CanBuy", offer)),
                webStore = Try(() => IsWebStore(offers, offer)),
                free = why == null,
                notFreeBecause = why
            });
            if (why == null)
            {
                commands.Add(new PlannedCommand(
                    PurchaseStaticOffer, new object?[] { id, "", false, null, null }, item, () => RecheckStaticOffer(id)));
            }
        }

        var badge = ReadShopBadge();
        var details = new { shopButton = badge, shopOffers = seen, gameFreeComboOfferIds = DescribeFreeComboOffers(offers) };
        if (commands.Count > 0)
        {
            return new ChorePlan(commands, "", details);
        }

        // The Bastion's Shop button says something is free, but none of the offers above is one this Chore can take:
        // a kind of free item it does not know yet. Reported as a failure (with the badge and every offer seen) so it
        // is noticed and can be added, instead of passing as nothing to do.
        if (badge.ShowsFree)
        {
            return ChorePlan.Failed(
                $"The Shop button shows {badge.Text ?? badge.Indicator} but no free offer was found to claim", details);
        }

        return ChorePlan.Nothing(seen.Count == 0 ? "NoShopOffers" : "NoFreeOffers", details);
    }

    /// <summary>
    /// What the Bastion's Shop button shows, read from the game's own badge: <c>VillageHUDContext._bankContext</c>
    /// (BankButtonContext) <c>._indicator</c> (BankIndicatorsContext), whose <c>_indicator</c> (BankIndicatorItem)
    /// <c>Type</c> is a SharedModel.Meta.Offers.Enums.BankIndicator and whose <c>_indicatorsText</c> is the text on
    /// the button. <c>Gift</c> (shown as "FREE") and <c>ClaimItems</c> mean something can be taken for nothing;
    /// <c>Limited</c>, <c>Fresh</c> and <c>ExtraPlariumPoints</c> are paid offers. Only readable while the Bastion is
    /// on screen; never fails the Chore by itself being unreadable.
    /// </summary>
    private static ShopBadge ReadShopBadge()
    {
        try
        {
            var hud = Screens.Find(Screens.Active(), VillageHudType);
            if (hud == null)
            {
                return new ShopBadge(false, null, null, null, "the Bastion is not on screen");
            }

            var indicators = GetRequired(GetRequired(hud, "_bankContext"), "_indicator");
            var available = Screens.Value(indicators, "_isIndicatorAvailable") is { } a && Convert.ToBoolean(a);
            var text = Screens.Value(indicators, "_indicatorsText")?.ToString();
            var type = Get(indicators, "_indicator") is { } item ? Get(item, "Type")?.ToString() : null;
            var free = available && (type is IndicatorGift or IndicatorClaimItems
                || string.Equals(text?.Trim(), "FREE", StringComparison.OrdinalIgnoreCase));
            return new ShopBadge(free, available, type, text, null);
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read the Shop button's badge: {ex.GetBaseException().Message}");
            return new ShopBadge(false, null, null, null, $"unreadable ({ex.GetBaseException().Message})");
        }
    }

    /// <summary>The Shop button's badge, for the report and the "shows FREE but found nothing" check.</summary>
    private sealed record ShopBadge(bool ShowsFree, bool? Visible, string? Indicator, string? Text, string? NotReadBecause);

    /// <summary>The Shop's give offers, open offers and the free part of each combo chain, each once.</summary>
    private static IEnumerable<object> GiveOffers(object offers)
    {
        var ids = new HashSet<int>();
        // The player's offers as stored (OffersData lists). The game's own ValidGiveOffers is a lazy query whose
        // underlying list the game changes while it is walked ("Collection was modified")
        var data = GetRequired(offers, "OffersData");
        var all = Items(Get(data, "GiveOffers")).Concat(Items(Get(data, "OpenOffers"))).ToList();
        all.AddRange(FreeComboOffers(offers));

        foreach (var offer in all)
        {
            if (ids.Add(Convert.ToInt32(Get(offer, "Id"))))
            {
                yield return offer;
            }
        }
    }

    /// <summary>Null when the give offer is free to take now, otherwise why not.</summary>
    private static string? WhyGiveOfferNotFree(object offer, ISet<int> claimableCombo)
    {
        try
        {
            // An offer sold for real money has a store price (PriceId); free ones have NoStorePrice
            if (Convert.ToInt32(Get(offer, "PriceId")) != NoStorePrice)
            {
                return "has a store price";
            }

            // Free gifts are flagged IsFreeOffer; a combo chain (Packs) mixes paid steps with free ones
            if (!Convert.ToBoolean(Get(offer, "IsFreeOffer")) && Convert.ToInt32(Get(offer, "TypeId")) != OfferTypeCombo)
            {
                return "not a free offer";
            }

            if (!ResourcesPrice.IsFree(Get(offer, "Price")))
            {
                return "has an in-game price";
            }

            // A free combo step stays locked until the paid step before it is bought; the server refuses it then,
            // so only the step the game itself offers as free (AvailableFreeComboOffer) is taken
            if (Convert.ToInt32(Get(offer, "TypeId")) == OfferTypeCombo
                && !Convert.ToBoolean(Get(offer, "IsFreeOffer"))
                && !claimableCombo.Contains(Convert.ToInt32(Get(offer, "Id"))))
            {
                return "locked combo step";
            }

            var state = Convert.ToInt32(Get(offer, "StateId"));
            return state is StateBought or StateClosed ? "already taken or closed" : null;
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read a Shop offer, treating it as not free: {ex.Message}");
            return $"unreadable ({ex.Message})";
        }
    }

    /// <summary>Null when the static offer is free to take now, otherwise why not.</summary>
    private static string? WhyStaticOfferNotFree(object offers, object offer)
    {
        try
        {
            if (HasStorePrice(offer))
            {
                return "has a store price";
            }

            // (HasDynamicPrice throws when there is no dynamic price data, so that data is read directly)
            if (Convert.ToInt32(Get(offer, "TypeId")) != StaticOfferRegular || Get(offer, "DynamicPriceOfferDto") != null)
            {
                return "not a regular offer";
            }

            // The Packs tab's free shards (Mystery Shard daily, Ancient Shard weekly) list no in-game price at all;
            // one that lists a price must list zero of everything
            var price = Get(offer, "Price");
            if (price != null && !ResourcesPrice.IsFree(price))
            {
                return "has an in-game price";
            }

            // Free ones come back on a cooldown; an unlimited offer with no listed price is not one
            if (Get(offer, "PurchaseLimit") == null)
            {
                return "no purchase limit";
            }

            return Convert.ToBoolean(Call(offers, "CanBuy", offer)) ? null : "cannot be taken now";
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read a Shop offer, treating it as not free: {ex.Message}");
            return $"unreadable ({ex.Message})";
        }
    }

    /// <summary>
    /// The offer the game says is the free step of a combo chain, for any tab and for each Shop tab
    /// (<c>AvailableFreeComboOffer(BankTab?)</c>).
    /// </summary>
    private static IEnumerable<object> FreeComboOffers(object offers)
    {
        var method = FindMethod(offers.GetType(), "AvailableFreeComboOffer")
            ?? throw new GameMemberMissingException($"{offers.GetType().FullName}.AvailableFreeComboOffer");
        var tabParameter = method.GetParameters()[0].ParameterType;
        var tabType = tabParameter.GetGenericArguments()[0];
        var tabs = new List<object?> { null };
        tabs.AddRange(BankTabs.Select(tab => Activator.CreateInstance(tabParameter, Enum.ToObject(tabType, tab))));
        foreach (var tab in tabs)
        {
            if (Call(offers, "AvailableFreeComboOffer", new[] { tab }) is { } offer)
            {
                yield return offer;
            }
        }
    }

    private static System.Reflection.MethodInfo? FindMethod(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var method = t.GetMethod(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
            if (method != null)
            {
                return method;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a static offer is sold for real money. Its <c>PriceId</c> (int?) reads fine when set; reading it when
    /// empty throws a NullReferenceException in the interop proxy (as does the game's own <c>HasPrice()</c>), so that
    /// one error means no store price. Any other error is left to count as unreadable.
    /// </summary>
    private static bool HasStorePrice(object offer)
    {
        try
        {
            return HasValue(Get(offer, "PriceId"));
        }
        catch (Exception ex) when (ex.GetBaseException() is NullReferenceException)
        {
            return false;
        }
    }

    /// <summary>
    /// The game's own web-store check, <c>OffersWrapperReadOnly.IsWebStore(offer)</c>, which may be static. Report
    /// only: it is true for the free shards the player can claim in the game too.
    /// </summary>
    private static bool IsWebStore(object offers, object offer)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        for (var type = offers.GetType(); type != null; type = type.BaseType)
        {
            var method = type.GetMethods(any).FirstOrDefault(m => m.Name == "IsWebStore" && m.GetParameters().Length == 1
                && m.GetParameters()[0].ParameterType.IsInstanceOfType(offer));
            if (method != null)
            {
                try
                {
                    return Convert.ToBoolean(method.Invoke(method.IsStatic ? null : offers, new[] { offer }));
                }
                catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
                {
                    throw new GameCallException(ex.InnerException.Message, ex.InnerException);
                }
            }
        }

        throw new GameMemberMissingException($"{offers.GetType().FullName}.IsWebStore");
    }

    /// <summary>A report value, or the reason it could not be read.</summary>
    private static object? Try(Func<object?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetBaseException().Message})";
        }
    }

    /// <summary>What an offer gives (shards and other items, resources), for the report.</summary>
    private static string? DescribePrize(object? unitedPrize)
    {
        var prize = unitedPrize == null ? null : Get(unitedPrize, "PrimaryPrize");
        if (prize == null)
        {
            return null;
        }

        var parts = Items(Get(prize, "BlackMarketItems"))
            .Select(entry => $"{Get(entry, "Key")}x{Get(entry, "Value")}")
            .ToList();
        if (Get(prize, "Resources") is { } resources && ResourcesPrice.Describe(resources) is var text && text != "zero")
        {
            parts.Add(text);
        }

        return string.Join(", ", parts);
    }

    /// <summary>The ids of the combo steps the game itself offers as free right now.</summary>
    private static ISet<int> ClaimableComboIds(object offers) =>
        FreeComboOffers(offers).Select(o => Convert.ToInt32(Get(o, "Id"))).ToHashSet();

    /// <summary>The offers the game itself calls a free combo step, for the report.</summary>
    private static object DescribeFreeComboOffers(object offers)
    {
        try
        {
            return FreeComboOffers(offers).Select(o => Convert.ToInt32(Get(o, "Id"))).Distinct().ToList();
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.Message})";
        }
    }

    /// <summary>Runs on the main thread right before taking: the give offer must still be there and still free.</summary>
    private static string? RecheckGiveOffer(int offerId)
    {
        var offers = GameAccess.GetUserWrapper() is { } userWrapper ? Get(userWrapper, "Offers") : null;
        var offer = offers == null
            ? null
            : GiveOffers(offers).FirstOrDefault(o => Convert.ToInt32(Get(o, "Id")) == offerId);
        if (offer == null)
        {
            return "the offer is no longer in the Shop";
        }

        return WhyGiveOfferNotFree(offer, ClaimableComboIds(offers!)) is { } why ? $"the offer is no longer free ({why})" : null;
    }

    /// <summary>Runs on the main thread right before taking: the static offer must still be there and still free.</summary>
    private static string? RecheckStaticOffer(int offerId)
    {
        var offers = GameAccess.GetUserWrapper() is { } userWrapper ? Get(userWrapper, "Offers") : null;
        var offer = offers == null
            ? null
            : Items(Get(offers, "Static")).FirstOrDefault(o => Convert.ToInt32(Get(o, "OfferId")) == offerId);
        if (offer == null)
        {
            return "the offer is no longer in the Shop";
        }

        return WhyStaticOfferNotFree(offers!, offer) is { } why ? $"the offer is no longer free ({why})" : null;
    }
}
