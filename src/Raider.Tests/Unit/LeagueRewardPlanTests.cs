namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Plugin.Chores;
using Xunit;

/// <summary>
/// Classic Arena weekly league rewards are claimed per league, once per reward waiting there. Claiming for
/// LastWeeklyRewardLeagueId alone was refused by the server every day on 12.0 when that league had none left.
/// </summary>
public sealed class LeagueRewardPlanTests
{
    [Fact]
    public void ALeagueWithARewardWaiting_IsClaimedOnce() =>
        LeagueRewardPlan.Claims(new[] { ("GoldIV", 1, 12) }).Should().Equal(("GoldIV", 1));

    [Fact]
    public void TheRewardWaitsInAnotherLeague_ThanTheLastOne_ItIsClaimedThere()
    {
        // LastWeeklyRewardLeagueId = GoldIV (nothing left there); the reward waits for GoldIII, the league moved down from
        var claims = LeagueRewardPlan.Claims(new[] { ("GoldIV", 0, 12), ("GoldIII", 1, 11) });

        claims.Should().Equal(("GoldIII", 1));
    }

    [Fact]
    public void EveryRewardWaiting_IsClaimed_HighestLeagueFirst()
    {
        var claims = LeagueRewardPlan.Claims(new[] { ("SilverIV", 1, 8), ("GoldI", 2, 9) });

        claims.Should().Equal(("GoldI", 1), ("GoldI", 2), ("SilverIV", 1));
    }

    [Fact]
    public void NoRewardWaitingAnywhere_ClaimsNothing() =>
        LeagueRewardPlan.Claims(new[] { ("GoldIV", 0, 12), ("GoldIII", 0, 11) }).Should().BeEmpty();

    [Fact]
    public void NoLeaguesAtAll_ClaimsNothing() =>
        LeagueRewardPlan.Claims(Array.Empty<(string, int, int)>()).Should().BeEmpty();
}
