namespace Raider.Tests.Unit;

using Raider.Plugin.Chores;
using Xunit;
using FluentAssertions;

/// <summary>
/// Which open upgrade quest Upgrade artifacts works on, and with which unworn artifact: the Daily quest for an
/// artifact upgraded to a level first, then the Daily quest for artifact upgrades, then the Advanced quest for
/// accessory upgrade attempts.
/// </summary>
public sealed class ArtifactUpgradePlannerTests
{
    private static UpgradeCandidate Artifact(int id, int rank = 1, int rarity = 1, int level = 0) =>
        new(id, IsArtifact: true, rank, rarity, level);

    private static UpgradeCandidate Accessory(int id, int rank = 1, int rarity = 1, int level = 0) =>
        new(id, IsArtifact: false, rank, rarity, level);

    [Fact]
    public void NoOpenQuest_NothingToDo()
    {
        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(null, false, false), new[] { Artifact(1) }, null);

        choice.Goal.Should().BeNull();
        choice.Nothing.Should().Be("NoUpgradeQuest");
    }

    [Fact]
    public void ToLevel_PicksTheArtifactClosestBelowTheLevel_AmongTheCheapest()
    {
        var free = new[]
        {
            Artifact(1, level: 0),
            Artifact(2, level: 3),
            Artifact(3, level: 4), // already at the level: upgrading it does not count
            Artifact(4, rank: 2, level: 3),
            Accessory(5, level: 3)
        };

        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(4, false, false), free, null);

        choice.Goal.Should().Be(UpgradeGoal.ToLevel);
        choice.Artifact!.Id.Should().Be(2);
    }

    [Fact]
    public void ToLevel_KeepsTheArtifactBeingUpgraded_UntilItReachesTheLevel()
    {
        var free = new[] { Artifact(1, level: 3), Artifact(2, level: 1) };

        ArtifactUpgradePlanner.Choose(new UpgradeQuests(4, false, false), free, keepId: 2)
            .Artifact!.Id.Should().Be(2);
    }

    [Fact]
    public void ToLevel_ComesBeforeTheUpgradesQuest()
    {
        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(8, true, false), new[] { Artifact(1, level: 2) }, null);

        choice.Goal.Should().Be(UpgradeGoal.ToLevel);
    }

    [Fact]
    public void ToLevel_WithNoArtifactBelowTheLevel_FallsBackToTheUpgradesQuest()
    {
        var free = new[] { Artifact(1, level: 9) };

        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(8, true, false), free, null);

        choice.Goal.Should().Be(UpgradeGoal.Upgrades);
        choice.Artifact!.Id.Should().Be(1);
    }

    [Fact]
    public void ToLevel_WithNoArtifactBelowTheLevel_AndNothingElseOpen_IsNothingToDo()
    {
        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(8, false, false), new[] { Artifact(1, level: 8) }, null);

        choice.Goal.Should().BeNull();
        choice.Nothing.Should().Be("NoFreeArtifactBelowLevel");
    }

    [Fact]
    public void Upgrades_PicksTheCheapestArtifact_LowestLevelFirst()
    {
        var free = new[] { Artifact(1, level: 5), Artifact(2, level: 0), Artifact(3, rarity: 2), Artifact(4, level: 16) };

        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(null, true, false), free, null);

        choice.Goal.Should().Be(UpgradeGoal.Upgrades);
        choice.Artifact!.Id.Should().Be(2);
    }

    [Fact]
    public void AccessoryQuest_UsesAnAccessory()
    {
        var free = new[] { Artifact(1), Accessory(2) };

        var choice = ArtifactUpgradePlanner.Choose(new UpgradeQuests(null, false, true), free, null);

        choice.Goal.Should().Be(UpgradeGoal.AccessoryUpgrades);
        choice.Artifact!.Id.Should().Be(2);
    }

    [Fact]
    public void AccessoryQuest_WithNoAccessory_IsNothingToDo()
    {
        ArtifactUpgradePlanner.Choose(new UpgradeQuests(null, false, true), new[] { Artifact(1) }, null)
            .Nothing.Should().Be("NoFreeAccessory");
    }
}
