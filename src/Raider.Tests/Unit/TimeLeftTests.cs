namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Chores;
using Xunit;

/// <summary>Countdowns the game shows, such as Tag Team Arena's time to its next free refresh, read as a TimeSpan.</summary>
public sealed class TimeLeftTests
{
    [Theory]
    [InlineData("6m 41s", 401)] // as seen live on 12.0
    [InlineData("1h 2m", 3720)]
    [InlineData("45s", 45)]
    [InlineData("1d 2h", 93600)]
    [InlineData("00:06:41", 401)]
    [InlineData(" 14M 5S ", 845)]
    public void ReadsTheGamesCountdowns(string shown, int seconds) =>
        TimeLeft.Parse(shown).Should().Be(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void TakesATimeSpanOrSecondsAsTheyAre()
    {
        TimeLeft.Parse(TimeSpan.FromMinutes(3)).Should().Be(TimeSpan.FromMinutes(3));
        TimeLeft.Parse(90).Should().Be(TimeSpan.FromSeconds(90));
        TimeLeft.Parse(90L).Should().Be(TimeSpan.FromSeconds(90));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData(-5)]
    public void IsNullWhenItCannotBeRead(object? shown) =>
        TimeLeft.Parse(shown).Should().BeNull();
}
