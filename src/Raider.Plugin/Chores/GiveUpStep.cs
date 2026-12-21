namespace Raider.Plugin.Chores;

/// <summary>
/// The next step in giving up a running battle the way the player would: the battle screen's pause button, then the
/// pause dialog's give-up. Decided from what is open, so each poll of the screens takes one step.
/// </summary>
internal static class GiveUpStep
{
    internal enum Step
    {
        /// <summary>The battle is over: its result shows, or after giving up neither it nor its pause dialog is left.</summary>
        Ended,

        /// <summary>The pause dialog is open: give the battle up (<c>CancelBattle()</c>).</summary>
        GiveUp,

        /// <summary>The battle screen is open: press its pause button.</summary>
        Pause,

        /// <summary>Nothing to press now (the pause dialog is on its way, or the battle is ending): look again.</summary>
        Wait,
    }

    /// <summary>How long a press of the pause button is given to open the pause dialog before it is pressed again.</summary>
    public static readonly TimeSpan PauseRetry = TimeSpan.FromSeconds(5);

    /// <param name="battleOpen">The battle screen (HUD) is open.</param>
    /// <param name="pauseOpen">The battle's pause dialog is open.</param>
    /// <param name="resultOpen">The battle's result screen is open.</param>
    /// <param name="gaveUp">The battle has already been given up.</param>
    /// <param name="sincePause">How long since the pause button was last pressed; null when it has not been.</param>
    public static Step Next(bool battleOpen, bool pauseOpen, bool resultOpen, bool gaveUp, TimeSpan? sincePause)
    {
        if (!battleOpen && (resultOpen || (gaveUp && !pauseOpen)))
            return Step.Ended;

        if (gaveUp)
            return Step.Wait;

        if (pauseOpen)
            return Step.GiveUp;

        if (battleOpen && (sincePause == null || sincePause > PauseRetry))
            return Step.Pause;

        return Step.Wait;
    }
}
