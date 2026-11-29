namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Use free summons: summons from the Portal's free summon tab as many times as the player can pay for it, up to
/// 10 a Run.
/// <para>
/// Game side (the game calls it a particle summon): the price of one summon is
/// <c>AppModel.StaticData.ParticleSummonData.Price</c> (SharedModel.Meta.Account.Resources), paid in a resource the
/// player earns from the tab's objectives; <c>UserWrapper.Account.Count(price)</c> says how many summons the player
/// can pay for and <c>Account.IsEnough(price)</c> whether one more is affordable. <c>FreeSummonCmd()</c> summons
/// once. The game itself refuses a summon it cannot do, for example a full champion roster.
/// </para>
/// <para>
/// Spending guard: a price that costs silver or gems, or cannot be read, is never paid.
/// </para>
/// <para>Parameter <c>count</c>: at most how many to summon (default 10).</para>
/// </summary>
internal sealed class UseFreeSummonsChoreHandler : IChoreHandler
{
    private const string Summon = "Client.Model.Gameplay.Heroes.Commands.FreeSummonCmd";
    private const int DefaultCount = 10;

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        var wanted = Count(parameters) ?? DefaultCount;
        return ChoreRun.ExecuteAsync("Use free summons", parameters, userWrapper => Plan(userWrapper, wanted));
    }

    private static ChorePlan Plan(object userWrapper, int wanted)
    {
        var price = Price();
        var account = GetRequired(userWrapper, "Account");
        var priceText = ResourcesPrice.Describe(price);
        if (!CostsNoSilverOrGems(price))
        {
            return ChorePlan.Nothing("PriceNotFree", new { price = priceText });
        }

        var affordable = Affordable(account, price);

        var summoning = Math.Min(wanted, affordable);
        var details = new { price = priceText, affordable, wanted, summoning };
        if (summoning <= 0)
        {
            return ChorePlan.Nothing(affordable <= 0 ? "NoFreeSummon" : "NoneWanted", details);
        }

        var commands = Enumerable.Range(1, summoning)
            .Select(n => new PlannedCommand(Summon, Array.Empty<object?>(), new { summon = "Free", number = n }, Recheck))
            .ToList();
        return new ChorePlan(commands, "", details);
    }

    /// <summary>Runs on the main thread right before each summon: the player must still be able to pay for one.</summary>
    private static string? Recheck() =>
        GameAccess.GetUserWrapper() is { } userWrapper && IsEnough(GetRequired(userWrapper, "Account"), Price())
            ? null
            : "not enough left for a free summon";

    private static object Price() =>
        GetRequired(
            GetRequired(GetRequired(GameAccess.GetAppModel() ?? throw new GameStateException("no AppModel"), "StaticData"),
                "ParticleSummonData"),
            "Price");

    private static bool IsEnough(object account, object price) => Convert.ToBoolean(Call(account, "IsEnough", price));

    /// <summary>
    /// How many summons the player can pay for: for each resource in the price, what the player has divided by what
    /// one summon costs, the smallest of those. (The game's own <c>Account.Count(price)</c> throws on this price.)
    /// </summary>
    private static int Affordable(object account, object price)
    {
        var costs = Items(Get(price, "RawValues"))
            .Select(entry => (resource: Get(entry, "Key")!, amount: Convert.ToDouble(Get(entry, "Value"))))
            .Where(c => c.amount > 0)
            .ToList();
        if (costs.Count == 0)
        {
            return 0;
        }

        return costs.Min(c => (int)Math.Floor(Convert.ToDouble(Call(account, "ResourceCount", c.resource)) / c.amount));
    }

    /// <summary>The free summon's price may be anything but silver or gems; an unreadable price is not paid.</summary>
    private static bool CostsNoSilverOrGems(object price)
    {
        try
        {
            return Convert.ToDouble(Get(price, "Silver")) == 0 && Convert.ToDouble(Get(price, "Gems")) == 0;
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read the free summon's price, not summoning: {ex.Message}");
            return false;
        }
    }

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
}
