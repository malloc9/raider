namespace Raider.Plugin.Chores;

/// <summary>
/// One reward a Claim Chore found ready to take: the game command that takes it, and a recheck that runs on the main
/// thread right before the command and returns a reason when the reward is no longer there.
/// <see cref="KnownRejection"/>: see <see cref="PlannedCommand.KnownRejection"/>.
/// </summary>
internal sealed record Claim(string CommandType, object?[] Args, object Item, Func<string?> Recheck, string? KnownRejection = null);

/// <summary>
/// What one reward source holds right now: the rewards ready to take, or why it has none (such as "NotInClan" or
/// "LiveArenaLocked").
/// </summary>
internal sealed record SourceFinding(IReadOnlyList<Claim> Claims, string? NothingReason)
{
    public static SourceFinding Ready(IEnumerable<Claim> claims) => From(claims.ToList(), "NothingReady");

    public static SourceFinding Nothing(string reason) => new(Array.Empty<Claim>(), reason);

    private static SourceFinding From(IReadOnlyList<Claim> claims, string reasonWhenEmpty) =>
        new(claims, claims.Count == 0 ? reasonWhenEmpty : null);
}

/// <summary>
/// One place in the game that keeps rewards for the player, such as the Clan's activity chest or the Live Arena's
/// daily wins. <see cref="Find"/> reads the player's state (the game's UserWrapper) and must not issue anything.
/// </summary>
internal sealed record ClaimSource(string Name, Func<object, SourceFinding> Find);

/// <summary>What a Claim Chore found across all its sources.</summary>
/// <param name="Claims">Every reward ready to take, source by source.</param>
/// <param name="Sources">Per source, for the Run's details: claimable, nothing (and why), or unreadable (and why).</param>
/// <param name="Error">
/// Set when the Chore must fail: no source could be read, or nothing was ready while some source could not be read
/// (a game update most likely renamed something, and the player should hear of it).
/// </param>
internal sealed record ClaimPlan(IReadOnlyList<(string Source, Claim Claim)> Claims, IReadOnlyList<SourceReport> Sources, string? Error)
{
    public IEnumerable<SourceReport> Unreadable => Sources.Where(s => s.Status == "unreadable");
}

/// <summary>How one source looked when the Chore planned.</summary>
internal sealed record SourceReport(string Source, string Status, string? Reason = null, int Claimable = 0);

/// <summary>
/// The shared planning of the Claim Chores: every source is read on its own, so one that cannot be read (or throws
/// for any reason) never stops the others, and every claim is rechecked right before it is taken, so a reward that is
/// gone (taken in the game meanwhile, or expired) is skipped instead of failing. Nothing here issues a command, and
/// nothing is claimed unless the game shows it ready, so a Run that is repeated, or a claim that failed, is simply
/// tried again by the next Run.
/// </summary>
internal static class ClaimPlanner
{
    /// <summary>Upper bound on claims a source contributes to one Run; the rest wait for the next Run.</summary>
    public const int MaxClaimsPerSource = 20;

    public static ClaimPlan Plan(object userWrapper, IEnumerable<ClaimSource> sources)
    {
        var claims = new List<(string, Claim)>();
        var reports = new List<SourceReport>();
        foreach (var source in sources)
        {
            SourceFinding finding;
            try
            {
                finding = source.Find(userWrapper);
            }
            catch (Exception ex)
            {
                reports.Add(new SourceReport(source.Name, "unreadable", Message(ex)));
                continue;
            }

            var ready = finding.Claims.Take(MaxClaimsPerSource).ToList();
            if (ready.Count == 0)
            {
                reports.Add(new SourceReport(source.Name, "nothing", finding.NothingReason ?? "NothingReady"));
                continue;
            }

            reports.Add(new SourceReport(source.Name, "claimable", null, ready.Count));
            claims.AddRange(ready.Select(claim => (source.Name, claim with { Recheck = Guarded(claim.Recheck) })));
        }

        var unreadable = reports.Where(r => r.Status == "unreadable").ToList();
        string? error = null;
        if (reports.Count > 0 && unreadable.Count == reports.Count)
        {
            error = $"Could not read any reward source: {Describe(unreadable)}";
        }
        else if (claims.Count == 0 && unreadable.Count > 0)
        {
            error = $"Nothing to claim, but could not read {Describe(unreadable)}";
        }

        return new ClaimPlan(claims, reports, error);
    }

    /// <summary>
    /// A recheck that cannot read the game's state skips its claim (with the reason) rather than letting the command
    /// go out unchecked or the error escape.
    /// </summary>
    private static Func<string?> Guarded(Func<string?> recheck) => () =>
    {
        try
        {
            return recheck();
        }
        catch (Exception ex)
        {
            return $"could not recheck the reward: {Message(ex)}";
        }
    };

    private static string Describe(IEnumerable<SourceReport> sources) =>
        string.Join("; ", sources.Select(s => $"{s.Source} ({s.Reason})"));

    private static string Message(Exception ex) => ex.GetBaseException().Message;
}
