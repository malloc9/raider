namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Tests for the Do Daily quests chore outcomes.
/// </summary>
public sealed class DoDailyQuestsChoreTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;
    private readonly Chore _chore =
        TestDataBuilder.CreateChore("do-daily-quests-1", "Do Daily quests", ChoreType.DoDailyQuests);

    public DoDailyQuestsChoreTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    [Fact]
    public void DefaultRoutine_RunsDoDailyQuests_ThenDoMissions_ThenClaimQuests_Last()
    {
        // After every Chore that makes progress on a Daily quest; Do Missions next, then the other quest rewards
        Routine.Default().Chores.TakeLast(3).Select(c => c.Type).Should()
            .Equal(ChoreType.DoDailyQuests, ChoreType.DoMissions, ChoreType.ClaimQuests);
    }

    [Theory]
    [InlineData("NoDailyQuests")]
    [InlineData("NothingToClaim")]
    public async Task DoDailyQuests_NothingToOpen_IsSuccess(string reason)
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Where(r => r.Chore.Type == ChoreType.DoDailyQuests).Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Fact]
    public async Task DoDailyQuests_Success_KeepsResult()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        var pluginResponse = new
        {
            outcome = "Success",
            done = new[] { new { questId = 4211, kind = "FightInArenaBattles", description = "Fight Classic Arena battles" } }
        };
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: pluginResponse));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        var result = run.Results.Where(r => r.Chore.Type == ChoreType.DoDailyQuests).Should().ContainSingle().Subject;
        result.Outcome.Should().Be(ChoreOutcome.Success);
        result.Chore.Type.Should().Be(ChoreType.DoDailyQuests);
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task DoDailyQuests_Failure_RaisesNotificationAndSnapshot()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(false, "the game server rejected ClaimPeriodicQuestRewardCmd"));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(ChoreType.DoDailyQuests);
    }
}
