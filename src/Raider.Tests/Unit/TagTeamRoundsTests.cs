namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Chores;
using Xunit;

/// <summary>
/// A Tag Team Arena fight's result per round, from the summary after it or the screens between its rounds (every fight
/// logged <c>"Rounds":[]</c> live in Dec 2026, when only the rewards dialog was read).
/// </summary>
public sealed class TagTeamRoundsTests
{
    [Theory]
    [InlineData(1, "Victory")]
    [InlineData(2, "Defeat")]
    [InlineData(3, "Draw")]
    [InlineData(7, "Unknown(7)")]
    public void NamesTheGamesRoundResults(int battleResultType, string name) =>
        TagTeamRounds.ResultName(battleResultType).Should().Be(name);

    [Fact]
    public void TheSummary_HasEveryRound_InRoundOrder()
    {
        var summary = new Dictionary<int, string> { [3] = "Defeat", [1] = "Victory", [2] = "Victory" };
        var between = new Dictionary<int, string> { [1] = "Defeat" };

        TagTeamRounds.Combine(summary, between).Should().Equal("Victory", "Victory", "Defeat");
    }

    [Fact]
    public void WithoutTheSummary_TheRoundsSeenBetweenRoundsAreKept()
    {
        var between = new Dictionary<int, string> { [2] = "Defeat", [1] = "Victory" };

        TagTeamRounds.Combine(new Dictionary<int, string>(), between).Should().Equal("Victory", "Defeat");
    }

    [Fact]
    public void WithNeither_ThereAreNoRounds() =>
        TagTeamRounds.Combine(new Dictionary<int, string>(), new Dictionary<int, string>()).Should().BeEmpty();

    [Fact]
    public void RoundsCountedFromZero_KeepTheirOrder() =>
        TagTeamRounds.Combine(new Dictionary<int, string> { [1] = "Defeat", [0] = "Victory", [2] = "Draw" },
            new Dictionary<int, string>()).Should().Equal("Victory", "Defeat", "Draw");
}
