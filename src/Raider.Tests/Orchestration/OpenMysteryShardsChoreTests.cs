namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Tests for the Open Mystery shards chore outcomes.
/// </summary>
public sealed class OpenMysteryShardsChoreTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;
    private readonly Chore _chore =
        TestDataBuilder.CreateChore("open-mystery-1", "Open Mystery shards", ChoreType.OpenMysteryShards);

    public OpenMysteryShardsChoreTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    [Fact]
    public void OpenMysteryShards_IsAStepOfDoDailyQuests()
    {
        // Not a Chore of its own in the Routine: it runs right before Do Daily quests claims the quests
        Routine.Groups.SelectMany(g => g.Chores).Select(c => c.Type).Should().NotContain(ChoreType.OpenMysteryShards);
        var run = Routine.Default().RunOrder().Select(c => c.Type).ToList();
        run.IndexOf(ChoreType.OpenMysteryShards).Should().BeInRange(0, run.IndexOf(ChoreType.DoDailyQuests) - 1);
        // After Use free summons, which also counts for the Summon champions quest
        run.IndexOf(ChoreType.OpenMysteryShards).Should().BeGreaterThan(run.IndexOf(ChoreType.UseFreeSummons));
    }

    [Theory]
    [InlineData("NoMysteryShards")]
    [InlineData("NoneWanted")]
    public async Task OpenMysteryShards_NothingToOpen_IsSuccess(string reason)
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Fact]
    public async Task OpenMysteryShards_Success_KeepsOpenedShards()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        var pluginResponse = new
        {
            outcome = "Success",
            done = new[] { new { shard = "Mystery", number = 1 } }
        };
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: pluginResponse));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        var result = run.Results.Should().ContainSingle().Subject;
        result.Outcome.Should().Be(ChoreOutcome.Success);
        result.Chore.Type.Should().Be(ChoreType.OpenMysteryShards);
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task OpenMysteryShards_Failure_RaisesNotificationAndSnapshot()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(false, "the game server rejected OpenShardsCmd"));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(ChoreType.OpenMysteryShards);
    }
}
