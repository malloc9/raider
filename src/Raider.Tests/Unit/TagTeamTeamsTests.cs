namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Chores;
using Xunit;

/// <summary>
/// Tag Team Arena's team selection fills its teams in as it loads. Read too early, our teams showed no power and the
/// Chore stopped on a weak opponent (Dec 2026, a Run a minute after Raid started); it now reads them again until they
/// are there.
/// </summary>
public sealed class TagTeamTeamsTests
{
    private static readonly int[] Weak = { 1127, 1116, 1131 };

    [Fact]
    public void AllTeamsThere_IsReady() =>
        TagTeamTeams.NotReady(new[] { 59550, 15982, 18471 }, Weak).Should().BeNull();

    [Fact]
    public void OurTeamsWithoutPowerYet_AreNotReady_AndThePowersAreSaid() =>
        TagTeamTeams.NotReady(new[] { 0, 0, 0 }, Weak).Should()
            .Be("not all 3 of your teams are filled (team powers 0, 0, 0; pick your Tag Team Arena teams in Raid once)");

    [Fact]
    public void OneOfOurTeamsEmpty_IsNotReady() =>
        TagTeamTeams.NotReady(new[] { 59550, 0, 18471 }, Weak).Should().StartWith("not all 3 of your teams are filled");

    [Theory]
    [InlineData(0, 3)]
    [InlineData(3, 0)]
    [InlineData(2, 3)]
    public void TeamsNotAllListedYet_AreNotReady(int ours, int theirs) =>
        TagTeamTeams.NotReady(Enumerable.Repeat(1000, ours).ToList(), Enumerable.Repeat(1000, theirs).ToList())
            .Should().Be($"expected 3 teams a side, saw {ours} and {theirs}");

    [Fact]
    public void Stronger_CountsTeamsWithMorePowerThanTheTeamTheyFace() =>
        TagTeamTeams.Stronger(new[] { 59550, 15982, 18471 }, new[] { 36776, 33956, 86593 }).Should().Be(1);

    [Fact]
    public void AgainstLevelOneCommons_EveryTeamIsStronger() =>
        TagTeamTeams.Stronger(new[] { 59550, 15982, 18471 }, Weak).Should().Be(3);
}
