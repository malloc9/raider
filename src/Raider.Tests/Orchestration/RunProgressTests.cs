namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>A Run tells whoever watches it which Chore it is on, as each one starts.</summary>
public sealed class RunProgressTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;

    private readonly Chore _first = TestDataBuilder.CreateChore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine);
    private readonly Chore _second = TestDataBuilder.CreateChore("buy-market-shards", "Buy Market shards", ChoreType.BuyMarketShards);
    private readonly Chore _third = TestDataBuilder.CreateChore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons);

    public RunProgressTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, new FakeSnapshotService(), new FakeNotificationService());
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    /// <summary>Collects reports as they are made (Progress&lt;T&gt; would post them later).</summary>
    private sealed class Collect : IProgress<RunProgress>
    {
        public List<RunProgress> Reports { get; } = new();

        public void Report(RunProgress value) => Reports.Add(value);
    }

    [Fact]
    public async Task EachChore_IsReported_InRunOrder_AsItStarts()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_first, _second, _third));
        var progress = new Collect();

        await _orchestrator.ExecuteRunAsync(account, _logDirectory, progress: progress);

        var expected = account.Routine.RunOrder().ToList();
        progress.Reports.Select(p => p.Chore).Should().Equal(expected);
        progress.Reports.Select(p => p.Number).Should().Equal(1, 2, 3);
        progress.Reports.Should().OnlyContain(p => p.Count == 3);
    }

    [Fact]
    public async Task StoppedRun_ReportsNoChoreAfterTheStop()
    {
        using var cts = new CancellationTokenSource();
        _gamePort.StopRunDuring(_second, cts);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_first, _second, _third));
        var progress = new Collect();

        await _orchestrator.ExecuteRunAsync(account, _logDirectory, cts.Token, progress);

        // Stopped during the second Chore: the third never starts, so it is never reported
        progress.Reports.Select(p => p.Chore).Should().Equal(_first, _second);
    }
}
