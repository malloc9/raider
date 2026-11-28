namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Reads an in-game price (SharedModel.Meta.Account.Resources), shared by the Chores that only take free things.
/// <para>
/// Spending guard: a price counts as free only if it reads as empty with zero silver, zero gems and no non-zero
/// resource at all; anything unreadable, a missing (null) price included, counts as not free.
/// </para>
/// </summary>
internal static class ResourcesPrice
{
    /// <summary>The price's non-zero resources, e.g. "Silver=25000", for the report.</summary>
    public static string Describe(object? price)
    {
        if (price == null)
        {
            return "none";
        }

        try
        {
            var parts = Items(Get(price, "RawValues"))
                .Select(entry => (resource: Get(entry, "Key")?.ToString(), amount: Convert.ToDouble(Get(entry, "Value"))))
                .Where(p => p.amount != 0)
                .Select(p => $"{p.resource}={p.amount}");
            var text = string.Join(", ", parts);
            return text.Length == 0 ? "zero" : text;
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.Message})";
        }
    }

    public static bool IsFree(object? price)
    {
        // No price at all is unreadable, not free: a game update that moves the price must not make everything free
        if (price == null)
        {
            return false;
        }

        try
        {
            if (!Convert.ToBoolean(Call(price, "IsEmpty"))
                || Convert.ToDouble(Get(price, "Silver")) != 0
                || Convert.ToDouble(Get(price, "Gems")) != 0)
            {
                return false;
            }

            // Every resource the price lists must be zero
            return Items(Get(price, "RawValues")).All(entry => Convert.ToDouble(Get(entry, "Value")) == 0);
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read a price, treating it as not free: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// The silver amount when the price is silver and nothing else (no gems, no other resource); null otherwise,
    /// including when it cannot be read.
    /// </summary>
    public static double? SilverOnly(object? price)
    {
        if (price == null)
        {
            return null;
        }

        try
        {
            var silver = Convert.ToDouble(Get(price, "Silver"));
            if (silver <= 0 || Convert.ToDouble(Get(price, "Gems")) != 0)
            {
                return null;
            }

            // Every other resource the price lists must be zero
            var others = Items(Get(price, "RawValues"))
                .Where(entry => Get(entry, "Key")?.ToString() != "Silver")
                .Any(entry => Convert.ToDouble(Get(entry, "Value")) != 0);
            return others ? null : silver;
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read a price, treating it as not silver: {ex.Message}");
            return null;
        }
    }
}
