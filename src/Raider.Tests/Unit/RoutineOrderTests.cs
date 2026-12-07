namespace Raider.Tests.Unit;

using System.IO;
using Raider.Core.Models;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// A Routine always runs in Run order, fixed by Raider: the Chores that do things first, the rewards last.
/// </summary>
public sealed class RoutineOrderTests
{
    [Fact]
    public void Groups_AndSteps_HoldEveryChoreType_Once()
    {
        var types = Routine.Groups.SelectMany(g => g.Chores)
            .Concat(Routine.DailyQuestSteps)
            .Concat(Routine.MissionSteps)
            .Select(c => c.Type)
            .ToList();
        types.Should().OnlyHaveUniqueItems();
        types.Should().BeEquivalentTo(Enum.GetValues<ChoreType>());
    }

    [Fact]
    public void Default_IsEveryChore_InRunOrder()
    {
        Routine.Default().Chores.Should().Equal(Routine.Groups.SelectMany(g => g.Chores));
        // Do Daily quests brings its steps, right before it
        var run = Routine.Default().RunOrder().ToList();
        var daily = run.FindIndex(c => c.Type == ChoreType.DoDailyQuests);
        run.Skip(daily - Routine.DailyQuestSteps.Count).Take(Routine.DailyQuestSteps.Count).Should().Equal(Routine.DailyQuestSteps);
        // Do Missions likewise
        var missions = run.FindIndex(c => c.Type == ChoreType.DoMissions);
        run.Skip(missions - Routine.MissionSteps.Count).Take(Routine.MissionSteps.Count).Should().Equal(Routine.MissionSteps);
        run.Where(c => Routine.DailyQuestSteps.Concat(Routine.MissionSteps).All(s => s.Type != c.Type))
            .Should().Equal(Routine.Default().Chores);
    }

    [Fact]
    public void RewardsGroup_IsLast()
    {
        Routine.Groups.Last().Chores.Select(c => c.Type).Should().Equal(
            ChoreType.ClaimArenaRewards, ChoreType.ClaimClanRewards, ChoreType.DoDailyQuests, ChoreType.DoMissions,
            ChoreType.ClaimQuests);
    }

    [Fact]
    public void RunOrder_IgnoresTheSavedOrder()
    {
        var saved = new Routine(new[]
        {
            TestDataBuilder.CreateChore("claim-quests", "Claim quests", ChoreType.ClaimQuests),
            TestDataBuilder.CreateChore("play-classic-arena", "Play Classic Arena", ChoreType.PlayClassicArena),
            TestDataBuilder.CreateChore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine),
        });

        saved.RunOrder().Select(c => c.Type).Should()
            .Equal(ChoreType.CollectGemMine, ChoreType.PlayClassicArena, ChoreType.ClaimQuests);
    }

    [Fact]
    public void SavedStep_WithoutDoDailyQuests_RunsOnItsOwn()
    {
        var saved = new Routine(new[]
        {
            TestDataBuilder.CreateChore("open-mystery-shards", "Open Mystery shards", ChoreType.OpenMysteryShards),
            TestDataBuilder.CreateChore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine),
        });

        saved.RunOrder().Select(c => c.Type).Should().Equal(ChoreType.CollectGemMine, ChoreType.OpenMysteryShards);
    }

    [Fact]
    public async Task Run_ExecutesChores_InRunOrder()
    {
        var gamePort = new FakeGamePort();
        gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
        var orchestrator = TestDataBuilder.CreateOrchestrator(gamePort, new FakeSnapshotService(), new FakeNotificationService());
        var account = TestDataBuilder.CreateAccount(routine: new Routine(new[]
        {
            TestDataBuilder.CreateChore("claim-quests", "Claim quests", ChoreType.ClaimQuests),
            TestDataBuilder.CreateChore("do-daily-quests", "Do Daily quests", ChoreType.DoDailyQuests),
            TestDataBuilder.CreateChore("open-mystery-shards", "Open Mystery shards", ChoreType.OpenMysteryShards),
        }));
        var logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(logDirectory);

        await orchestrator.ExecuteRunAsync(account, logDirectory);

        // The saved Open Mystery shards runs once, as a step of Do Daily quests
        gamePort.CallLog.Should().Equal(
            "buy-for-market-quest", "open-mystery-shards", "level-up-champions", "upgrade-artifacts", "play-dungeons", "play-campaign", "do-daily-quests", "claim-quests");
    }
}
