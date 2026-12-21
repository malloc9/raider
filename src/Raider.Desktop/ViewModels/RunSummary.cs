namespace Raider.Desktop.ViewModels;

using System.Globalization;
using System.Text;
using System.Text.Json;
using Raider.Core.Models;

/// <summary>How a Chore of a Run went, as its result line shows it.</summary>
public enum RunResultKind
{
    /// <summary>✗ The Chore failed.</summary>
    Failed,

    /// <summary>⚠ Done, but part of it went wrong (some claims failed, a source unreadable).</summary>
    Problems,

    /// <summary>✓ Done.</summary>
    Done,

    /// <summary>– Nothing to do, with the plugin's reason.</summary>
    NothingToDo,

    /// <summary>■ The Run was stopped by the player.</summary>
    Stopped,

    /// <summary>✗ The Run broke off: its Instance closed, froze or could not act.</summary>
    Aborted,
}

/// <summary>One line of a Run's results: the Chore and what came of it.</summary>
public sealed record RunResultLine(RunResultKind Kind, string Chore, string Detail)
{
    public string Symbol => Kind switch
    {
        RunResultKind.Failed or RunResultKind.Aborted => "✗",
        RunResultKind.Problems => "⚠",
        RunResultKind.Done => "✓",
        RunResultKind.NothingToDo => "–",
        _ => "■",
    };

    public override string ToString() => $"{Symbol} {Chore}: {Detail}";
}

/// <summary>A resource a Run spent or gained, ready to show: "Energy", "−240".</summary>
public sealed record ResourceChangeLine(string Name, double Change)
{
    public string Amount => (Change > 0 ? "+" : "−") + Math.Abs(Change).ToString("N0", CultureInfo.CurrentCulture);
}

/// <summary>Turns a Run into lines a player can read: one per Chore, failures first.</summary>
internal static class RunSummary
{
    /// <summary>
    /// A line per Chore: the failed ones first, so they can't be missed, then the rest in Run order; a stopped Run ends
    /// with what stopped it.
    /// </summary>
    public static IReadOnlyList<RunResultLine> Lines(Run run)
    {
        var lines = run.Results.Select(Line).ToList();
        var ordered = lines.Where(l => l.Kind == RunResultKind.Failed)
            .Concat(lines.Where(l => l.Kind != RunResultKind.Failed))
            .ToList();
        if (run.Status == RunStatus.Stopped)
        {
            ordered.Add(new RunResultLine(RunResultKind.Stopped, run.StatusMessage ?? "Stopped", "stopped by you"));
        }
        else if (run.Status == RunStatus.Aborted)
        {
            // First: it is why the rest of the Routine did not get done
            ordered.Insert(0, new RunResultLine(RunResultKind.Aborted, "Run broke off", run.StatusMessage ?? "the Instance could not go on"));
        }

        return ordered;
    }

    /// <summary>The whole Run in one line: "12 done · 2 with problems · 1 failed".</summary>
    public static string Headline(Run run)
    {
        var lines = run.Results.Select(Line).ToList();
        int Count(RunResultKind kind) => lines.Count(l => l.Kind == kind);

        var parts = new List<string>();
        if (Count(RunResultKind.Failed) is > 0 and var failed) parts.Add($"{failed} failed");
        if (Count(RunResultKind.Problems) is > 0 and var problems) parts.Add($"{problems} with problems");
        if (Count(RunResultKind.Done) is > 0 and var done) parts.Add($"{done} done");
        if (Count(RunResultKind.NothingToDo) is > 0 and var nothing) parts.Add($"{nothing} nothing to do");
        if (run.Status == RunStatus.Stopped) parts.Add("stopped");
        if (run.Status == RunStatus.Aborted) parts.Insert(0, "broke off");
        return parts.Count == 0 ? "No Chores ran" : string.Join(" · ", parts);
    }

    /// <summary>
    /// The Chore a Run is on, while it runs: "▶ Play Faction Wars (12 of 18)"; or, while it waits to run one again,
    /// "⏸ Waiting until 21:47 for Play Tag Team Arena's next pass (12 of 13)" (local time).
    /// </summary>
    public static string Running(RunProgress progress) => progress.WaitingUntil is { } until
        ? $"⏸ Waiting until {until.ToLocalTime():HH:mm} for {progress.Chore.Name}'s next pass ({progress.Number} of {progress.Count})"
        : $"▶ {progress.Chore.Name} ({progress.Number} of {progress.Count})";

    /// <summary>✓ done, ⚠ done with problems (every one listed), – nothing to do (with the plugin's reason), or ✗ failed.</summary>
    public static RunResultLine Line(ChoreResult result)
    {
        var chore = result.Chore.Name;
        if (result.IsFailure)
            return new RunResultLine(RunResultKind.Failed, chore, result.ErrorMessage ?? "failed");

        var outcome = ReadString(result.Data, "outcome");
        var reason = ReadString(result.Data, "reason");
        if (outcome == "NothingToDo")
            return new RunResultLine(RunResultKind.NothingToDo, chore, $"nothing to do{(reason != null ? $" ({reason})" : "")}");

        var problems = ChoreProblems.Of(result);
        if (outcome == "Refused")
            return new RunResultLine(RunResultKind.Problems, chore, $"nothing taken: {string.Join("; ", problems)}");

        if (problems.Count == 0)
            return new RunResultLine(RunResultKind.Done, chore, "done");

        // Part of it went wrong: shown, not hidden behind "done"; the plugin log has the details
        return new RunResultLine(RunResultKind.Problems, chore,
            $"done, with {problems.Count} problem{(problems.Count == 1 ? "" : "s")}: {string.Join("; ", problems)}");
    }

    /// <summary>The resources the Run used up, most first.</summary>
    public static IReadOnlyList<ResourceChangeLine> Spent(Run run) =>
        Changes(run).Where(c => c.Change < 0).OrderBy(c => c.Change).ToList();

    /// <summary>The resources the Run brought in, most first.</summary>
    public static IReadOnlyList<ResourceChangeLine> Gained(Run run) =>
        Changes(run).Where(c => c.Change > 0).OrderByDescending(c => c.Change).ToList();

    private static IEnumerable<ResourceChangeLine> Changes(Run run) =>
        (run.ResourceChanges ?? new Dictionary<string, double>())
        .Where(c => c.Value != 0)
        .Select(c => new ResourceChangeLine(ResourceName(c.Key), c.Value));

    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.Ordinal)
    {
        ["Gem"] = "Gems",
        ["Token"] = "Classic Arena tokens",
        ["Arena3x3Token"] = "Tag Team Arena tokens",
        ["Arena3X3ShopCurrency"] = "Tag Team Arena coins",
        ["LiveArenaToken"] = "Live Arena tokens",
        ["AutoBattleTicket"] = "Auto battle tickets",
        ["AllianceBossKey"] = "Clan Boss keys",
        ["DoomTowerGoldKey"] = "Doom Tower gold keys",
        ["DoomTowerSilverKey"] = "Doom Tower silver keys",
        ["DoubleAscend_FortressKey"] = "Iron Twins keys",
        ["AllianceHydraKey"] = "Hydra keys",
        ["AllianceChimeraKey"] = "Chimera keys",
        ["CursedCity_Key"] = "Cursed City keys",
        ["Medal_Bronze"] = "Bronze medals",
        ["Medal_Silver"] = "Silver medals",
        ["Medal_Gold"] = "Gold medals",
    };

    /// <summary>A resource's name for a player: a known one by its game name, the rest spelled out (Orb_MagicLow → Orb Magic Low).</summary>
    public static string ResourceName(string gameName)
    {
        if (KnownNames.TryGetValue(gameName, out var known))
            return known;

        if (gameName.StartsWith("FractionWarKey_", StringComparison.Ordinal))
            return $"Faction Wars keys ({Spaced(gameName["FractionWarKey_".Length..])})";

        return Spaced(gameName);
    }

    private static string Spaced(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.Replace('_', ' '))
        {
            if (char.IsUpper(c) && text.Length > 0 && text[^1] != ' ' && !char.IsUpper(text[^1]))
                text.Append(' ');
            text.Append(c);
        }

        return text.ToString();
    }

    private static string? ReadString(object? data, string name) =>
        data is JsonElement { ValueKind: JsonValueKind.Object } json
        && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
