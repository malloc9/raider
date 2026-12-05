namespace Raider.Plugin.Game;

using System.Collections;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

/// <summary>
/// Turns values into readable log text: lists and game arrays show their items, numbers use invariant formatting,
/// and Chore outcome records show every field (a record's own ToString shows a list only as its type name).
/// </summary>
internal static class LogText
{
    private static readonly JsonSerializerOptions Json = new()
    {
        // Player names in any script stay readable instead of \uXXXX escapes
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>An outcome record as its type name and its fields, such as <c>Skipped {"Opponent":"x",...}</c>.</summary>
    public static string Describe(object outcome)
    {
        try
        {
            return $"{outcome.GetType().Name} {JsonSerializer.Serialize(outcome, outcome.GetType(), Json)}";
        }
        catch
        {
            return outcome.ToString() ?? outcome.GetType().Name;
        }
    }

    /// <summary>One value, such as a command argument; a list or game array shows its items.</summary>
    public static string Value(object? value)
    {
        switch (value)
        {
            case null:
                return "null";
            case string s:
                return s;
            case IFormattable f:
                return f.ToString(null, CultureInfo.InvariantCulture);
            case IEnumerable items:
                try
                {
                    return "[" + string.Join(", ", items.Cast<object?>().Select(Value)) + "]";
                }
                catch
                {
                    return value.ToString() ?? "?";
                }

            default:
                return value.ToString() ?? "?";
        }
    }

    /// <summary>A resource amount such as tokens, rounded to two decimals.</summary>
    public static string Amount(double amount) => amount.ToString("0.##", CultureInfo.InvariantCulture);
}
