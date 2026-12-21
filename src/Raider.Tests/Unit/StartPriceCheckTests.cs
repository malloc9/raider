namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Chores;
using Xunit;

/// <summary>
/// Before each battle the player's energy (or keys) is checked against the battle's price, so running out stops the
/// Chore cleanly instead of a battle failing to start ("the battle on Brutal 2-7 did not start", seen live in Dec 2026).
/// </summary>
public sealed class StartPriceCheckTests
{
    [Fact]
    public void TooLittleEnergy_StopsBeforeTheBattle_SayingWhatOneCosts() =>
        StartPriceCheck.StopReason(enough: false, "Energy=8").Should().Be("not enough for another battle (one costs Energy=8)");

    [Fact]
    public void EnoughEnergy_GoesAhead() =>
        StartPriceCheck.StopReason(enough: true, "Energy=8").Should().BeNull();

    [Fact]
    public void AnUnreadablePrice_GoesAhead_AsBefore() =>
        StartPriceCheck.StopReason(enough: null, "unreadable (x)").Should().BeNull();
}
