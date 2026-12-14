namespace Raider.Tests.Unit;

using System.Text.Json;
using Raider.Core.Models;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// A Chore that succeeded can still have had part of it go wrong; those parts are read from the plugin's result so the
/// Run summary does not hide them behind "done".
/// </summary>
public sealed class ChoreProblemsTests
{
    private static readonly Chore Chore =
        TestDataBuilder.CreateChore("claim-arena-rewards", "Claim Arena rewards", ChoreType.ClaimArenaRewards);

    private static ChoreResult Succeeded(object data) =>
        ChoreResult.Success(Chore, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, data: data);

    [Fact]
    public void CleanSuccess_HasNoProblems()
    {
        ChoreProblems.Of(Succeeded(new { outcome = "Success", done = new[] { new { step = 910 } } })).Should().BeEmpty();
    }

    [Fact]
    public void FailedUnconfirmedUnreadableAndLeftOver_AreAllListed()
    {
        var data = new
        {
            outcome = "Success",
            done = new[] { new { step = 910 } },
            failed = new[] { new { item = new { step = 920 }, reason = "the game server rejected CollectLiveArenaMilestoneRewardCmd" } },
            unconfirmed = new[] { new { item = new { league = "GoldI" }, reason = "no answer in time" } },
            skipped = new[] { new { item = new { step = 930 }, reason = "milestone 930 is no longer waiting" } },
            notAttempted = 2,
            details = new
            {
                sources = new object[]
                {
                    new { source = "Live Arena milestones", status = "claimable", claimable = 2 },
                    new { source = "Live Arena season top", status = "unreadable", reason = "Raid has no SeasonTopRewardAvailable" },
                }
            }
        };

        ChoreProblems.Of(Succeeded(data)).Should().Equal(
            "failed: the game server rejected CollectLiveArenaMilestoneRewardCmd",
            "not confirmed: no answer in time",
            "could not read Live Arena season top: Raid has no SeasonTopRewardAvailable",
            "2 left for the next Run (out of time)");
    }

    [Fact]
    public void SkippedRewards_AreNoProblem()
    {
        var data = new { outcome = "Success", skipped = new[] { new { item = new { step = 930 }, reason = "gone" } }, notAttempted = 0 };

        ChoreProblems.Of(Succeeded(data)).Should().BeEmpty();
    }

    [Fact]
    public void ReadsThePluginsJson_AsItArrives()
    {
        var json = JsonSerializer.Deserialize<JsonElement>(
            """{"outcome":"Success","failed":[{"item":{"step":920},"reason":"rejected"}],"notAttempted":0}""");

        ChoreProblems.Of(Succeeded(json)).Should().Equal("failed: rejected");
    }

    [Fact]
    public void FailedChore_OrNoData_HasNoProblemList()
    {
        ChoreProblems.Of(ChoreResult.Failed(Chore, "boom", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)).Should().BeEmpty();
        ChoreProblems.Of(ChoreResult.Success(Chore, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)).Should().BeEmpty();
    }

    [Fact]
    public void RewardsTheServerIsKnownToRefuse_AreListed()
    {
        var data = new
        {
            outcome = "Refused",
            refused = new[] { new { item = new { league = "SilverI" }, reason = "the game server rejected ClaimLastLeagueRewardCmd; known" } }
        };

        ChoreProblems.Of(Succeeded(data)).Should().Equal(
            "refused by the game server: the game server rejected ClaimLastLeagueRewardCmd; known");
    }
}
