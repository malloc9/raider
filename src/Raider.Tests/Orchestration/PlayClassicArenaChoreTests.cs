namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Tests for the Play Classic Arena chore outcomes.
/// </summary>
public sealed class PlayClassicArenaChoreTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;
    private readonly Chore _chore =
        TestDataBuilder.CreateChore("arena-1", "Play Classic Arena", ChoreType.PlayClassicArena);

    public PlayClassicArenaChoreTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    [Fact]
    public void DefaultRoutine_IncludesPlayClassicArena()
    {
        Routine.Default().Chores.Select(c => c.Type).Should().Contain(ChoreType.PlayClassicArena);
    }

    [Theory]
    [InlineData("no Classic Arena tokens left (0)")]
    [InlineData("every listed opponent has been fought; free refresh in 3h")]
    public async Task PlayClassicArena_NothingToFight_IsSuccess(string reason)
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Fact]
    public async Task PlayClassicArena_Success_KeepsEveryFightWonOrLost()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        var pluginResponse = new
        {
            outcome = "Success",
            done = new[] { new { opponent = "Player 1", result = "Defeat", points = "-4" } }
        };
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: pluginResponse));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        var result = run.Results.Should().ContainSingle().Subject;
        result.Outcome.Should().Be(ChoreOutcome.Success);
        result.Chore.Type.Should().Be(ChoreType.PlayClassicArena);
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task PlayClassicArena_Failure_RaisesNotificationAndSnapshot()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(false, "Raid is not on the Classic Arena opponent list (open it, then run again)"));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(ChoreType.PlayClassicArena);
    }
}
