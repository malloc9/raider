namespace Raider.Tests.Orchestration;

using FluentAssertions;
using Raider.Core.Models;
using Raider.Core.Ports;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;

/// <summary>
/// A Run waits for its Instance before each Chore, and breaks off once, with the reason, when the Instance closed,
/// froze, has nobody logged in or cannot act, instead of failing every Chore left the same way.
/// </summary>
public sealed class InstanceReadinessTests
{
    private static readonly ReadinessPolicy Fast = new(
        PollInterval: TimeSpan.FromMilliseconds(1),
        UnansweredChecks: 3,
        FrozenAfter: TimeSpan.FromSeconds(5),
        FrozenWait: TimeSpan.FromMilliseconds(250),
        LoginWait: TimeSpan.FromMilliseconds(250),
        BattleWait: TimeSpan.FromMilliseconds(250));

    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshots = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeErrorLog _errorLog = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly Chore _first = TestDataBuilder.CreateChore("first", "Claim Playtime Rewards", ChoreType.ClaimPlaytimeRewards);
    private readonly Chore _second = TestDataBuilder.CreateChore("second", "Collect Gem Mine", ChoreType.CollectGemMine);
    private readonly Chore _third = TestDataBuilder.CreateChore("third", "Clan check-in", ChoreType.ClanCheckIn);
    private readonly Account _account;
    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());

    public InstanceReadinessTests()
    {
        _orchestrator = new RunOrchestrator(_gamePort, _snapshots, _notifications, GameBuild.Unknown,
            new FakeLogger<RunOrchestrator>(), _errorLog) { Readiness = Fast };
        _account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_first, _second, _third));
    }

    [Fact]
    public async Task Run_WhenTheInstanceStopsAnswering_BreaksOffOnceInsteadOfFailingEveryChore()
    {
        _gamePort.SetChoreResult(_first, new ChoreExecutionResult(false, "Failed to communicate with plugin: An error occurred while sending the request."));
        // Ready for the first Chore; gone from then on
        _gamePort.SetInstanceStatusSequence(new InstanceStatus(IsInGame: true));
        _gamePort.SetInstanceStatus(null);

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Aborted);
        run.StatusMessage.Should().Contain("stopped answering").And.Contain("2 Chore(s) not run");
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Failed);
        _gamePort.CallLog.Should().Equal("first");
        _snapshots.SnapshotCount.Should().Be(0, "an Instance that does not answer has nothing to snapshot");
        _errorLog.Collected.Select(e => e.Kind).Should().Equal(CollectedErrorKind.Failed, CollectedErrorKind.Aborted);
        _notifications.NotificationCount.Should().Be(1);
    }

    [Fact]
    public async Task Run_WhenTheInstanceMissesOneHealthCheck_GoesOn()
    {
        _gamePort.SetInstanceStatusSequence(null, null, new InstanceStatus(IsInGame: true));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Completed);
        run.SuccessCount.Should().Be(3);
    }

    [Fact]
    public async Task Run_WhenThePluginCannotAct_BreaksOffBeforeAnyChore()
    {
        _gamePort.SetInstanceStatus(new InstanceStatus(true, CannotActReason: "this plugin was built without Raid's interop assemblies"));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Aborted);
        run.StatusMessage.Should().Contain("interop assemblies").And.Contain("3 Chore(s) not run");
        run.Results.Should().BeEmpty();
        _gamePort.CallLog.Should().BeEmpty();
        _errorLog.Collected.Should().ContainSingle().Which.Kind.Should().Be(CollectedErrorKind.Aborted);
    }

    [Fact]
    public async Task Run_WhenTheGameStaysFrozen_BreaksOff()
    {
        _gamePort.SetInstanceStatusSequence(new InstanceStatus(IsInGame: true));
        _gamePort.SetInstanceStatus(new InstanceStatus(true, SinceLastFrame: TimeSpan.FromSeconds(30)));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Aborted);
        run.StatusMessage.Should().Contain("froze");
        _gamePort.CallLog.Should().Equal("first");
    }

    [Fact]
    public async Task Run_WhenTheGameUnfreezes_WaitsAndGoesOn()
    {
        var frozen = new InstanceStatus(true, SinceLastFrame: TimeSpan.FromSeconds(12));
        _gamePort.SetInstanceStatusSequence(new InstanceStatus(IsInGame: true), frozen, frozen);

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Completed);
        _gamePort.CallLog.Should().Equal("first", "second", "third");
    }

    [Fact]
    public async Task Run_WaitsForAPlayerToLogIn()
    {
        var loggedOut = new InstanceStatus(IsInGame: false);
        _gamePort.SetInstanceStatusSequence(loggedOut, loggedOut, new InstanceStatus(IsInGame: true));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Completed);
        run.SuccessCount.Should().Be(3);
    }

    [Fact]
    public async Task Run_WhenNobodyLogsIn_BreaksOff()
    {
        _gamePort.SetInstanceStatus(new InstanceStatus(IsInGame: false));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        run.Status.Should().Be(RunStatus.Aborted);
        run.StatusMessage.Should().Contain("No player is logged in");
        _gamePort.CallLog.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_WaitsOutABattle_ThenStartsTheChoreAnyway()
    {
        _gamePort.SetInstanceStatus(new InstanceStatus(true, InBattle: true));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        // The Chores themselves say a battle is on; the Run does not break off for it
        run.Status.Should().Be(RunStatus.Completed);
        _gamePort.CallLog.Should().Equal("first", "second", "third");
    }

    [Fact]
    public async Task Run_StoppedWhileWaiting_ComesBackStopped()
    {
        using var stop = new CancellationTokenSource();
        _gamePort.SetInstanceStatus(new InstanceStatus(IsInGame: false));
        _orchestrator.Readiness = Fast with { LoginWait = TimeSpan.FromMinutes(5) };
        stop.CancelAfter(TimeSpan.FromMilliseconds(250));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory, stop.Token);

        run.Status.Should().Be(RunStatus.Stopped);
        _gamePort.CallLog.Should().BeEmpty();
    }
}
