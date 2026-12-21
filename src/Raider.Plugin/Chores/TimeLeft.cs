namespace Raider.Plugin.Chores;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// Reads a countdown the game shows, such as Tag Team Arena's time to its next free refresh ("6m 41s", "1h 2m",
/// "00:06:41"), as a TimeSpan; null when it can't be read.
/// </summary>
internal static class TimeLeft
{
    private static readonly Regex Units = new(@"(\d+)\s*([dhms])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static TimeSpan? Parse(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case TimeSpan span:
                return span >= TimeSpan.Zero ? span : null;
            case int or long or double or float:
                var seconds = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null;
        }

        var text = value.ToString()?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed) && text.Contains(':'))
            return parsed >= TimeSpan.Zero ? parsed : null;

        var matches = Units.Matches(text);
        if (matches.Count == 0)
            return null;

        var total = TimeSpan.Zero;
        foreach (Match match in matches)
        {
            var amount = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            total += char.ToLowerInvariant(match.Groups[2].Value[0]) switch
            {
                'd' => TimeSpan.FromDays(amount),
                'h' => TimeSpan.FromHours(amount),
                'm' => TimeSpan.FromMinutes(amount),
                _ => TimeSpan.FromSeconds(amount),
            };
        }

        return total;
    }
}
