namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// A Chore that fails, however it fails, never stops the Run: the next Chore runs regardless.
/// </summary>
public sealed class RunContinuesAfterFailureTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;

    private readonly Chore _first = TestDataBuilder.CreateChore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine);
    private readonly Chore _second = TestDataBuilder.CreateChore("buy-market-shards", "Buy Market shards", ChoreType.BuyMarketShards);
    private readonly Chore _third = TestDataBuilder.CreateChore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons);

    public RunContinuesAfterFailureTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    private Account Account() => TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_first, _second, _third));

    [Fact]
    public async Task FailedChore_NextChoresStillRun()
    {
        _gamePort.SetChoreResult(_second, new ChoreExecutionResult(false, "the game server rejected BuyMagicShopItemCmd"));

        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory);

        _gamePort.CallLog.Should().Equal("collect-gem-mine", "buy-market-shards", "use-free-summons");
        run.Results.Select(r => r.Outcome).Should().Equal(ChoreOutcome.Success, ChoreOutcome.Failed, ChoreOutcome.Success);
    }

    [Fact]
    public async Task ChoreThatThrows_IsFailed_AndNextChoresStillRun()
    {
        _gamePort.SetChoreException(_second, new InvalidOperationException("connection reset"));

        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory);

        _gamePort.CallLog.Should().Equal("collect-gem-mine", "buy-market-shards", "use-free-summons");
        var failed = run.Results[1];
        failed.Outcome.Should().Be(ChoreOutcome.Failed);
        failed.ErrorMessage.Should().Contain("connection reset");
        run.Results[2].Outcome.Should().Be(ChoreOutcome.Success);
    }

    [Fact]
    public async Task SnapshotThatCannotBeSaved_DoesNotStopTheRun()
    {
        _gamePort.SetChoreResult(_first, new ChoreExecutionResult(false, "the game server rejected the Gem Mine claim"));
        _snapshotService.ThrowOnSave = new IOException("disk full");

        var run = await _orchestrator.ExecuteRunAsync(Account(), _logDirectory);

        _gamePort.CallLog.Should().Equal("collect-gem-mine", "buy-market-shards", "use-free-summons");
        run.Results[0].Outcome.Should().Be(ChoreOutcome.Failed);
        run.Results[0].SnapshotPath.Should().BeNull();
        run.Results.Skip(1).Should().OnlyContain(r => r.Outcome == ChoreOutcome.Success);
    }

    [Fact]
    public async Task Cancelling_StillStopsTheRun()
    {
        using var cts = new CancellationTokenSource();
        _gamePort.SetChoreException(_second, new OperationCanceledException(cts.Token));
        cts.Cancel();

        var act = () => _orchestrator.ExecuteRunAsync(Account(), _logDirectory, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _gamePort.CallLog.Should().NotContain("use-free-summons");
    }
}
