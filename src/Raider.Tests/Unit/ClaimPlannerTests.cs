namespace Raider.Tests.Unit;

using Raider.Plugin.Chores;
using Xunit;
using FluentAssertions;

/// <summary>
/// The Claim Chores read each reward source on its own: one that fails never stops the others, and a claim whose
/// recheck fails is skipped, never sent unchecked.
/// </summary>
public sealed class ClaimPlannerTests
{
    private static readonly object User = new();

    private static Claim ClaimOf(string what, Func<string?>? recheck = null) =>
        new("Game.Commands.TakeCmd", new object?[] { what }, new { what }, recheck ?? (() => null));

    private static ClaimSource Ready(string name, params string[] rewards) =>
        new(name, _ => SourceFinding.Ready(rewards.Select(r => ClaimOf(r))));

    private static ClaimSource Nothing(string name, string reason) => new(name, _ => SourceFinding.Nothing(reason));

    private static ClaimSource Broken(string name, string message) =>
        new(name, _ => throw new InvalidOperationException(message));

    [Fact]
    public void ReadySources_AreAllPlanned_InSourceOrder()
    {
        var plan = ClaimPlanner.Plan(User, new[] { Ready("Clan activity", "chest"), Ready("Live Arena", "day", "wins") });

        plan.Error.Should().BeNull();
        plan.Claims.Select(c => (c.Source, (string)c.Claim.Args[0]!)).Should()
            .Equal(("Clan activity", "chest"), ("Live Arena", "day"), ("Live Arena", "wins"));
        plan.Sources.Should().OnlyContain(s => s.Status == "claimable");
    }

    [Fact]
    public void SourceThatThrows_DoesNotStopTheOthers()
    {
        var plan = ClaimPlanner.Plan(User, new[]
        {
            Broken("Hydra competition", "Raid has no CompetitionEnabled"),
            Ready("Clan quests", "quest 7"),
        });

        plan.Error.Should().BeNull();
        plan.Claims.Should().ContainSingle().Which.Source.Should().Be("Clan quests");
        plan.Unreadable.Should().ContainSingle().Which.Reason.Should().Be("Raid has no CompetitionEnabled");
    }

    [Fact]
    public void NothingReady_IsNoError_AndSaysWhy()
    {
        var plan = ClaimPlanner.Plan(User, new[] { Nothing("Clan activity", "NotInClan"), Ready("Live Arena") });

        plan.Error.Should().BeNull();
        plan.Claims.Should().BeEmpty();
        plan.Sources.Select(s => (s.Source, s.Status, s.Reason)).Should()
            .Equal(("Clan activity", "nothing", "NotInClan"), ("Live Arena", "nothing", "NothingReady"));
    }

    [Fact]
    public void NothingReady_WithAnUnreadableSource_IsAnError()
    {
        var plan = ClaimPlanner.Plan(User, new[] { Nothing("Clan activity", "NotReady"), Broken("Clan quests", "renamed") });

        plan.Error.Should().Be("Nothing to claim, but could not read Clan quests (renamed)");
    }

    [Fact]
    public void NoSourceReadable_IsAnError()
    {
        var plan = ClaimPlanner.Plan(User, new[] { Broken("Monthly loyalty", "a"), Broken("Advent calendar", "b") });

        plan.Error.Should().Be("Could not read any reward source: Monthly loyalty (a); Advent calendar (b)");
        plan.Claims.Should().BeEmpty();
    }

    [Fact]
    public void RecheckThatThrows_SkipsTheClaim_WithTheReason()
    {
        var source = new ClaimSource("Live Arena", _ => SourceFinding.Ready(new[]
        {
            ClaimOf("day", () => throw new InvalidOperationException("LiveArena is null")),
        }));

        var claim = ClaimPlanner.Plan(User, new[] { source }).Claims.Single().Claim;

        claim.Recheck().Should().Be("could not recheck the reward: LiveArena is null");
    }

    [Fact]
    public void Recheck_PassesThroughTheSourcesAnswer()
    {
        var gone = ClaimOf("chest", () => "the Clan activity reward is no longer waiting");
        var source = new ClaimSource("Clan activity", _ => SourceFinding.Ready(new[] { gone, ClaimOf("other") }));

        var claims = ClaimPlanner.Plan(User, new[] { source }).Claims.Select(c => c.Claim.Recheck()).ToList();

        claims.Should().Equal("the Clan activity reward is no longer waiting", null);
    }

    [Fact]
    public void OneSource_GivesAtMostTheCap_TheRestWaitForTheNextRun()
    {
        var many = Enumerable.Range(1, ClaimPlanner.MaxClaimsPerSource + 5).Select(i => $"milestone {i}").ToArray();

        var plan = ClaimPlanner.Plan(User, new[] { Ready("Live Arena milestones", many) });

        plan.Claims.Should().HaveCount(ClaimPlanner.MaxClaimsPerSource);
        plan.Sources.Single().Claimable.Should().Be(ClaimPlanner.MaxClaimsPerSource);
    }

    [Fact]
    public void Sources_ReadTheGivenPlayerState()
    {
        object? seen = null;
        var source = new ClaimSource("Clan activity", user =>
        {
            seen = user;
            return SourceFinding.Nothing("NotReady");
        });

        ClaimPlanner.Plan(User, new[] { source });

        seen.Should().BeSameAs(User);
    }
}
