namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Tests for the Level up champions chore outcomes.
/// </summary>
public sealed class LevelUpChampionsChoreTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;
    private readonly Chore _chore =
        TestDataBuilder.CreateChore("level-up-champions-1", "Level up champions", ChoreType.LevelUpChampions);

    public LevelUpChampionsChoreTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    [Fact]
    public void LevelUpChampions_IsAStepOfDoDailyQuests()
    {
        // Not a Chore of its own in the Routine: it runs right before Do Daily quests claims the quests
        Routine.Groups.SelectMany(g => g.Chores).Select(c => c.Type).Should().NotContain(ChoreType.LevelUpChampions);
        var run = Routine.Default().RunOrder().Select(c => c.Type).ToList();
        run.IndexOf(ChoreType.LevelUpChampions).Should().BeInRange(0, run.IndexOf(ChoreType.DoDailyQuests) - 1);
    }

    [Theory]
    [InlineData("NoLevelUpQuest")]
    [InlineData("NoFoodChampion")]
    public async Task LevelUpChampions_NothingToOpen_IsSuccess(string reason)
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Fact]
    public async Task LevelUpChampions_Success_KeepsResult()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        var pluginResponse = new
        {
            outcome = "Success",
            done = new[] { new { target = "Champion #12 (level 4)", fed = 3 } }
        };
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: pluginResponse));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        var result = run.Results.Should().ContainSingle().Subject;
        result.Outcome.Should().Be(ChoreOutcome.Success);
        result.Chore.Type.Should().Be(ChoreType.LevelUpChampions);
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task LevelUpChampions_Failure_RaisesNotificationAndSnapshot()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(false, "feeding failed: the game server rejected LevelUpHeroCmd"));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(ChoreType.LevelUpChampions);
    }
}
