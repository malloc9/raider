namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Stopping a Run: the Chores that finished keep their results, the one running is not recorded, no further Chore
/// starts, and stopping is not reported as a failure.
/// </summary>
public sealed class StopRunTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;

    private readonly Chore _first = TestDataBuilder.CreateChore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine);
    private readonly Chore _second = TestDataBuilder.CreateChore("buy-market-shards", "Buy Market shards", ChoreType.BuyMarketShards);
    private readonly Chore _third = TestDataBuilder.CreateChore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons);

    public StopRunTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    private Account Account() => TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_first, _second, _third));

    [Fact]
    public async Task StoppedDuringAChore_KeepsFinishedChores_AndRunsNoMore()
    {
        using var cts = new CancellationTokenSource();
        _gamePort.StopRunDuring(_second, cts);

        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory, cts.Token);

        run.Status.Should().Be(RunStatus.Stopped);
        run.StatusMessage.Should().Be("Stopped during Buy Market shards");
        run.Results.Should().ContainSingle().Which.Chore.Should().Be(_first);
        _gamePort.CallLog.Should().Equal("collect-gem-mine", "buy-market-shards");
    }

    [Fact]
    public async Task StoppedRun_IsNotAFailure()
    {
        using var cts = new CancellationTokenSource();
        _gamePort.StopRunDuring(_second, cts);

        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory, cts.Token);

        run.HasFailures.Should().BeFalse();
        _notificationService.NotificationCount.Should().Be(0);
        _snapshotService.SavedSnapshots.Should().BeEmpty();
    }

    [Fact]
    public async Task StoppedBeforeTheFirstChore_RunsNothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory, cts.Token);

        run.Status.Should().Be(RunStatus.Stopped);
        run.Results.Should().BeEmpty();
        _gamePort.CallLog.Should().BeEmpty();
    }

    [Fact]
    public async Task RunNotStopped_IsCompleted()
    {
        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory);

        run.Status.Should().Be(RunStatus.Completed);
        run.Results.Should().HaveCount(3);
    }

    [Fact]
    public async Task StoppingRunsForSeveralAccounts_StopsTheAccountsStillToGo()
    {
        using var cts = new CancellationTokenSource();
        _gamePort.StopRunDuring(_second, cts);
        var accounts = new[]
        {
            TestDataBuilder.CreateAccount(id: "first", routine: TestDataBuilder.CreateRoutine(_first, _second)),
            TestDataBuilder.CreateAccount(id: "second", routine: TestDataBuilder.CreateRoutine(_third)),
        };

        var runs = await _orchestrator.ExecuteRunsAsync(accounts, _logDirectory, cts.Token);

        runs.Should().ContainSingle().Which.Status.Should().Be(RunStatus.Stopped);
        _gamePort.CallLog.Should().NotContain("use-free-summons");
    }
}
