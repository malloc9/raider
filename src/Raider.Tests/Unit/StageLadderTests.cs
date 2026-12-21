namespace Raider.Tests.Unit;

using Raider.Plugin.Chores;
using Xunit;
using FluentAssertions;

/// <summary>
/// Faction Wars climbs down a Crypt's beaten stages after a lost fight instead of spending more keys on the same one.
/// </summary>
public sealed class StageLadderTests
{
    private sealed record Stage(string Name, int Crypt, int Rank, Stage? Easier = null);

    private static List<Stage> Build(int maxDrops, params Stage[] beaten) =>
        StageLadder.Build(beaten, s => s.Crypt, s => s.Rank, (s, easier) => s with { Easier = easier }, maxDrops);

    private static IEnumerable<string> Walk(Stage? stage)
    {
        for (; stage != null; stage = stage.Easier)
            yield return stage.Name;
    }

    [Fact]
    public void EachCryptStartsOnItsBestStage_BestCryptFirst()
    {
        var ladders = Build(3,
            new("Barbarians-7", 1, 1007), new("Barbarians-8", 1, 1008),
            new("Skinwalkers-6", 2, 1006),
            new("Dwarves Hard-2", 3, 2002), new("Dwarves-11", 3, 1011));

        ladders.Select(l => l.Name).Should().Equal("Dwarves Hard-2", "Barbarians-8", "Skinwalkers-6");
    }

    [Fact]
    public void ALadderGoesDownTheCryptsBeatenStages_InOrder()
    {
        var ladders = Build(3, new("B-5", 1, 1005), new("B-8", 1, 1008), new("B-6", 1, 1006), new("B-7", 1, 1007));

        Walk(ladders.Single()).Should().Equal("B-8", "B-7", "B-6", "B-5");
    }

    [Fact]
    public void ALadderDropsAtMostMaxDropsStages()
    {
        var beaten = Enumerable.Range(1, 10).Select(n => new Stage($"B-{n}", 1, 1000 + n)).ToArray();

        Walk(Build(3, beaten).Single()).Should().Equal("B-10", "B-9", "B-8", "B-7");
    }

    [Fact]
    public void WithoutDrops_OnlyTheBestStageIsPlayed()
    {
        var ladder = Build(0, new("B-7", 1, 1007), new("B-8", 1, 1008)).Single();

        ladder.Name.Should().Be("B-8");
        ladder.Easier.Should().BeNull();
    }

    [Fact]
    public void ACryptWithOneBeatenStageHasNothingToDropTo() =>
        Build(3, new Stage("S-6", 2, 1006)).Single().Easier.Should().BeNull();

    [Theory]
    [InlineData(true, 1)] // a lost fight drops a stage
    [InlineData(false, 2)] // the lowest stage keeps the usual two lost fights
    public void DefeatsAllowed(bool hasEasier, int allowed) =>
        StageLadder.DefeatsAllowed(hasEasier, maxDefeats: 2).Should().Be(allowed);
}
