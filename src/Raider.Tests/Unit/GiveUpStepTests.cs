namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Chores;
using Xunit;
using static Raider.Plugin.Chores.GiveUpStep;

/// <summary>
/// Giving up a Doom Tower boss battle still going at the time limit: pause, give up, then the battle is over. Each
/// look at the screens takes one step.
/// </summary>
public sealed class GiveUpStepTests
{
    private static readonly TimeSpan JustPaused = TimeSpan.FromSeconds(1);

    [Fact]
    public void ARunningBattleIsPausedFirst() =>
        Next(battleOpen: true, pauseOpen: false, resultOpen: false, gaveUp: false, sincePause: null).Should().Be(Step.Pause);

    [Fact]
    public void ThePauseButtonIsNotPressedAgainWhileItsDialogIsOnItsWay() =>
        Next(battleOpen: true, pauseOpen: false, resultOpen: false, gaveUp: false, sincePause: JustPaused).Should().Be(Step.Wait);

    [Fact]
    public void ThePauseButtonIsPressedAgainWhenItsDialogDidNotOpen() =>
        Next(battleOpen: true, pauseOpen: false, resultOpen: false, gaveUp: false, sincePause: PauseRetry + JustPaused)
            .Should().Be(Step.Pause);

    [Fact]
    public void ThePauseDialogGivesTheBattleUp() =>
        Next(battleOpen: true, pauseOpen: true, resultOpen: false, gaveUp: false, sincePause: JustPaused).Should().Be(Step.GiveUp);

    [Fact]
    public void AfterGivingUp_NothingIsPressedAgain()
    {
        Next(battleOpen: true, pauseOpen: true, resultOpen: false, gaveUp: true, sincePause: JustPaused).Should().Be(Step.Wait);
        Next(battleOpen: true, pauseOpen: false, resultOpen: false, gaveUp: true, sincePause: PauseRetry + JustPaused)
            .Should().Be(Step.Wait);
    }

    [Theory]
    [InlineData(false, true, true)] // the result shows
    [InlineData(false, false, true)] // the battle and its pause dialog are gone
    public void AfterGivingUp_TheBattleIsOverOnceItsScreenIsGone(bool pauseOpen, bool resultOpen, bool gaveUp) =>
        Next(battleOpen: false, pauseOpen, resultOpen, gaveUp, sincePause: JustPaused).Should().Be(Step.Ended);

    [Fact]
    public void ABattleThatEndsByItself_IsOverWhenItsResultShows() =>
        Next(battleOpen: false, pauseOpen: false, resultOpen: true, gaveUp: false, sincePause: null).Should().Be(Step.Ended);

    [Fact]
    public void ABattleScreenGoneWithoutAResult_IsNotTakenForOver_BeforeGivingUp() =>
        Next(battleOpen: false, pauseOpen: false, resultOpen: false, gaveUp: false, sincePause: null).Should().Be(Step.Wait);

    [Fact]
    public void ThePauseDialogStillOpenWithoutTheBattle_IsNotOverYet() =>
        Next(battleOpen: false, pauseOpen: true, resultOpen: false, gaveUp: true, sincePause: JustPaused).Should().Be(Step.Wait);
}
