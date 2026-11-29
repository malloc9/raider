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
    public void Groups_HoldEveryChoreType_Once()
    {
        var types = Routine.Groups.SelectMany(g => g.Chores).Select(c => c.Type).ToList();
        types.Should().OnlyHaveUniqueItems();
        types.Should().BeEquivalentTo(Enum.GetValues<ChoreType>());
    }

    [Fact]
    public void Default_IsEveryChore_InRunOrder()
    {
        Routine.Default().Chores.Should().Equal(Routine.Groups.SelectMany(g => g.Chores));
        Routine.Default().RunOrder().Should().Equal(Routine.Default().Chores);
    }

    [Fact]
    public void RewardsGroup_IsLast()
    {
        Routine.Groups.Last().Chores.Select(c => c.Type).Should().Equal(ChoreType.DoDailyQuests, ChoreType.ClaimQuests);
    }

    [Fact]
    public void RunOrder_IgnoresTheSavedOrder()
    {
        var saved = new Routine(new[]
        {
            TestDataBuilder.CreateChore("claim-quests", "Claim quests", ChoreType.ClaimQuests),
            TestDataBuilder.CreateChore("play-classic-arena", "Play Classic Arena", ChoreType.PlayClassicArena),
            TestDataBuilder.CreateChore("collect-inbox", "Collect inbox", ChoreType.CollectInbox),
        });

        saved.RunOrder().Select(c => c.Type).Should()
            .Equal(ChoreType.CollectInbox, ChoreType.PlayClassicArena, ChoreType.ClaimQuests);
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

        gamePort.CallLog.Should().Equal("open-mystery-shards", "do-daily-quests", "claim-quests");
    }
}
