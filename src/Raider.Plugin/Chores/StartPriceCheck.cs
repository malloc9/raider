namespace Raider.Plugin.Chores;

/// <summary>
/// Whether the player can pay for one more battle on a stage, checked before each battle, so a stage that has used up
/// the player's energy (or keys) stops cleanly instead of failing on a battle the game will not start.
/// </summary>
internal static class StartPriceCheck
{
    /// <summary>
    /// Why no further battle can start, or null to go ahead. <paramref name="enough"/> is the game's answer to whether
    /// the player has the battle's price (<c>Account.IsEnough</c>); null when the price or the answer could not be read.
    /// Then the battle goes ahead, as it always has: an unreadable price never stops a Chore that could still play.
    /// </summary>
    public static string? StopReason(bool? enough, string price) =>
        enough == false ? $"not enough for another battle (one costs {price})" : null;
}
