namespace Raider.Tests.Unit;

using Raider.Plugin.Chores;
using Xunit;
using FluentAssertions;

/// <summary>
/// Which stage an open Mission asks for, read from its goal as the game holds it (the goals below were seen live on
/// build 11.95); a Mission that asks for no one stage Raider plays has none.
/// </summary>
public sealed class MissionGoalsTests
{
    private static MissionStage? StageOf(string part, params (string Key, string Value)[] conditions) =>
        MissionGoals.StageOf(part, conditions.ToDictionary(c => c.Key, c => c.Value));

    [Fact]
    public void CampaignStage_OnHard_IsThatStage_JustAWin()
    {
        StageOf("ByBattle", ("OnlyVictory", "True"), ("AreaTypeId", "Story"), ("RegionTypeId", "Region12"),
                ("StageOrFloorNumber", "7"), ("Difficulty", "Hard"))
            .Should().Be(new MissionStage("Story", "Region12", "Hard", 7));
    }

    [Fact]
    public void CampaignThreeStars_IsThatStage_ForItsStars()
    {
        StageOf("ByBattle", ("AreaTypeId", "Story"), ("RegionTypeId", "Region12"), ("StageOrFloorNumber", "7"),
                ("Difficulty", "Hard"), ("CollectStars", "True"))
            .Should().Be(new MissionStage("Story", "Region12", "Hard", 7, ForStars: true));
    }

    [Fact]
    public void DungeonBattles_OrHigher_AreItsLowestStage()
    {
        StageOf("ByBattle", ("AutoBattleOnly", "True"), ("RegionTypeId", "DragonsLair"), ("MinStageOrFloorNumber", "5"))
            .Should().Be(new MissionStage("Dungeon", "DragonsLair", "None", 5));
    }

    [Fact]
    public void KeepLoot_IsItsStage()
    {
        StageOf("ByLoot", ("AreaTypeId", "Dungeon"), ("RegionTypeId", "ArcaneKeep"), ("StageOrFloorNumber", "7"),
                ("StageEqualsOrHigher", "True"))
            .Should().Be(new MissionStage("Dungeon", "ArcaneKeep", "None", 7));
    }

    [Theory]
    [InlineData("ByHero")]
    [InlineData("ByArena")]
    [InlineData("ByFuse")]
    public void OtherKinds_HaveNoStage(string part)
    {
        StageOf(part, ("RegionTypeId", "Region1"), ("StageOrFloorNumber", "7")).Should().BeNull();
    }

    [Fact]
    public void ClanBossDamage_HasNoStage()
    {
        StageOf("ByBattle", ("Action", "CollectDamageForAllianceBoss"), ("OneClanBoss", "True"), ("AreaTypeId", "AllianceBoss"))
            .Should().BeNull();
    }

    [Fact]
    public void StarsOverAWholeDifficulty_HaveNoStage()
    {
        StageOf("ByBattle", ("AreaTypeId", "Story"), ("Difficulty", "Normal"), ("CollectStars", "True")).Should().BeNull();
    }

    [Fact]
    public void ADungeonRaiderDoesNotPlay_HasNoStage()
    {
        StageOf("ByBattle", ("RegionTypeId", "ArtifactAscendDungeon"), ("MinStageOrFloorNumber", "15")).Should().BeNull();
    }

    [Fact]
    public void CampaignLoot_HasNoStage()
    {
        StageOf("ByLoot", ("AreaTypeId", "Story"), ("RegionTypeId", "Region3"), ("StageOrFloorNumber", "2")).Should().BeNull();
    }
}
