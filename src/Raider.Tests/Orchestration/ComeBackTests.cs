namespace Raider.Tests.Orchestration;

using FluentAssertions;
using Raider.Core.Models;
using Raider.Core.Ports;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;

/// <summary>
/// A Chore with more to do later (Tag Team Arena waiting for its free refresh) runs again within the same Run. The
/// Run does its other Chores meanwhile, and waits for it only once nothing else is left.
/// </summary>
public sealed class ComeBackTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly Chore _tagTeam = TestDataBuilder.CreateChore("tag-team", "Play Tag Team Arena", ChoreType.PlayTagTeamArena);
    private readonly Chore _second = TestDataBuilder.CreateChore("second", "Collect Gem Mine", ChoreType.CollectGemMine);
    private readonly Chore _third = TestDataBuilder.CreateChore("third", "Clan check-in", ChoreType.ClanCheckIn);
    private readonly Account _account;
    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());

    public ComeBackTests()
    {
        _orchestrator = new RunOrchestrator(_gamePort, new FakeSnapshotService(), new FakeNotificationService(),
            GameBuild.Unknown, new FakeLogger<RunOrchestrator>(), new FakeErrorLog())
        {
            ComeBack = new ComeBackPolicy(MaxWait: TimeSpan.FromSeconds(5), MaxPasses: 3)
        };
        _account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_tagTeam, _second, _third));
    }

    private static ChoreExecutionResult ComeBackIn(TimeSpan wait) => new(true, ComeBackIn: wait);

    private static readonly ChoreExecutionResult Done = new(true);

    private List<string> RunOrderOf(params Chore[] chores)
    {
        var order = _account.Routine.RunOrder().ToList();
        return chores.Select(c => c.Id).OrderBy(id => order.FindIndex(c => c.Id == id)).ToList();
    }

    [Fact]
    public async Task AChoreWithMoreToDoLater_RunsAgainAfterTheOthers_WhenItsTimeComes()
    {
        _gamePort.SetChoreResultSequence(_tagTeam, ComeBackIn(TimeSpan.FromMilliseconds(300)), Done);

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        // The others ran while Tag Team Arena waited; then the Run waited for it
        _gamePort.CallLog.Should().HaveCount(4);
        _gamePort.CallLog.Take(3).Should().BeEquivalentTo(RunOrderOf(_tagTeam, _second, _third), o => o.WithStrictOrdering());
        _gamePort.CallLog.Last().Should().Be("tag-team");
        run.Results.Select(r => r.Chore.Name).Should().Contain("Play Tag Team Arena (pass 2)");
        run.Results.Should().OnlyContain(r => r.Outcome == ChoreOutcome.Success);
    }

    [Fact]
    public async Task AChoreWhoseTimeHasCome_GoesBeforeTheNextChoreInRunOrder()
    {
        _gamePort.SetChoreResultSequence(_tagTeam, ComeBackIn(TimeSpan.Zero), Done);

        await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        var first = _gamePort.CallLog.IndexOf("tag-team");
        _gamePort.CallLog[first + 1].Should().Be("tag-team");
        _gamePort.CallLog.Should().HaveCount(4);
    }

    [Fact]
    public async Task AChoreRunsAtMostMaxPassesTimes()
    {
        _gamePort.SetChoreResult(_tagTeam, ComeBackIn(TimeSpan.Zero));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        _gamePort.CallLog.Count(id => id == "tag-team").Should().Be(3);
        run.Results.Should().HaveCount(5);
    }

    [Fact]
    public async Task AWaitLongerThanMaxWait_IsLeftForTheNextRun()
    {
        _gamePort.SetChoreResult(_tagTeam, ComeBackIn(TimeSpan.FromMinutes(10)));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory);

        _gamePort.CallLog.Count(id => id == "tag-team").Should().Be(1);
        run.Results.Should().HaveCount(3);
    }

    [Fact]
    public async Task StoppingTheRunWhileItWaits_StopsIt()
    {
        _gamePort.SetChoreResult(_tagTeam, ComeBackIn(TimeSpan.FromSeconds(4)));
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var run = await _orchestrator.ExecuteRunAsync(_account, _logDirectory, stop.Token);

        run.Status.Should().Be(RunStatus.Stopped);
        _gamePort.CallLog.Count(id => id == "tag-team").Should().Be(1);
    }

    [Theory]
    [InlineData(60, 1, true)]
    [InlineData(60, 2, true)]
    [InlineData(60, 3, false)] // the third pass is the last
    [InlineData(1201, 1, false)] // longer than 20 minutes
    public void DefaultPolicy_Schedules(int seconds, int pass, bool again) =>
        ComeBackPolicy.Default.Schedules(TimeSpan.FromSeconds(seconds), pass).HasValue.Should().Be(again);

    [Fact]
    public void DefaultPolicy_DoesNotScheduleWithoutAComeBack() =>
        ComeBackPolicy.Default.Schedules(null, 1).Should().BeNull();
}
