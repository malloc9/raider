namespace Raider.Core.Models;

/// <summary>
/// One Raid: Shadow Legends player profile, reached by logging into Plarium Play with one Plarium login.
/// </summary>
/// <param name="GameUserId">
/// Raid's own user id for this player, as the plugin reports it; how a running Instance is matched to its Account.
/// Null for Accounts added by hand before any Instance reported them.
/// </param>
public sealed record Account(
    string Id,
    string PlariumLogin,
    string DisplayName,
    Routine Routine,
    string? GameUserId = null
);
