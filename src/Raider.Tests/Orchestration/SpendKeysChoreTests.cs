namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Tests for the Chores that spend daily keys: Play Faction Wars, Play Iron Twins Fortress and Play Doom Tower.
/// </summary>
public sealed class SpendKeysChoreTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;

    public SpendKeysChoreTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    public static TheoryData<ChoreType> KeyChores => new()
    {
        ChoreType.PlayFactionWars,
        ChoreType.PlayIronTwinsFortress,
        ChoreType.PlayDoomTower,
    };

    private static Chore ChoreOf(ChoreType type) => Routine.Groups.SelectMany(g => g.Chores).Single(c => c.Type == type);

    [Theory]
    [MemberData(nameof(KeyChores))]
    public void KeyChore_IsInTheDefaultRoutine_AfterBattles_BeforeRewards(ChoreType type)
    {
        var run = Routine.Default().RunOrder().Select(c => c.Type).ToList();

        run.Should().Contain(type);
        run.IndexOf(type).Should().BeGreaterThan(run.IndexOf(ChoreType.FightClanBoss));
        run.IndexOf(type).Should().BeLessThan(run.IndexOf(ChoreType.DoDailyQuests));
    }

    [Theory]
    [MemberData(nameof(KeyChores))]
    public async Task KeyChore_NothingToDo_IsSuccess(ChoreType type)
    {
        var chore = ChoreOf(type);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(chore));
        _gamePort.SetChoreResult(chore, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason = "NoKeysLeft" }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(KeyChores))]
    public async Task KeyChore_Success_KeepsResult(ChoreType type)
    {
        var chore = ChoreOf(type);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(chore));
        var pluginResponse = new { outcome = "Success", stopped = "no keys left", fights = new[] { "Victory", "Victory" }, victories = 2 };
        _gamePort.SetChoreResult(chore, new ChoreExecutionResult(true, Data: pluginResponse));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        var result = run.Results.Should().ContainSingle().Subject;
        result.Outcome.Should().Be(ChoreOutcome.Success);
        result.Chore.Type.Should().Be(type);
        result.Data.Should().NotBeNull();
    }

    [Theory]
    [MemberData(nameof(KeyChores))]
    public async Task KeyChore_Failure_RaisesNotificationAndSnapshot(ChoreType type)
    {
        var chore = ChoreOf(type);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(chore));
        _gamePort.SetChoreResult(chore, new ChoreExecutionResult(false, "the team selection screen did not open"));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(type);
    }
}
