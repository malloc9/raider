namespace Raider.Tests.Orchestration;

/// <summary>
/// Every error a Run meets is collected in the error log, to be looked at together later.
/// </summary>
public sealed class ErrorCollectionTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeErrorLog _errorLog = new();
    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());

    private readonly Chore _first = TestDataBuilder.CreateChore("collect-gem-mine", "Collect Gem Mine", ChoreType.CollectGemMine);
    private readonly Chore _second = TestDataBuilder.CreateChore("claim-arena-rewards", "Claim Arena rewards", ChoreType.ClaimArenaRewards);
    private readonly Chore _third = TestDataBuilder.CreateChore("use-free-summons", "Use free summons", ChoreType.UseFreeSummons);

    public ErrorCollectionTests()
    {
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("7.20.0"));
    }

    private RunOrchestrator Orchestrator(IGamePort? gamePort = null, GameBuild? target = null) => new(
        gamePort ?? _gamePort,
        new FakeSnapshotService(),
        new FakeNotificationService(),
        target ?? TestDataBuilder.CreateGameBuild("7.20.0"),
        new FakeLogger<RunOrchestrator>(),
        _errorLog);

    private Account Account() => TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_first, _second, _third));

    [Fact]
    public async Task RunWithoutErrors_CollectsNothing()
    {
        await Orchestrator().ExecuteRunAsync(Account(), _logDirectory);

        _errorLog.Collected.Should().BeEmpty();
    }

    [Fact]
    public async Task FailedChore_IsCollected_WithItsRunAccountBuildAndSnapshot()
    {
        _gamePort.SetChoreResult(_third, new ChoreExecutionResult(false, "the game server rejected SummonCmd"));

        var run = await Orchestrator().ExecuteRunAsync(Account(), _logDirectory);

        var error = _errorLog.Collected.Should().ContainSingle().Subject;
        error.Kind.Should().Be(CollectedErrorKind.Failed);
        error.ChoreId.Should().Be("use-free-summons");
        error.ChoreName.Should().Be("Use free summons");
        error.Message.Should().Be("the game server rejected SummonCmd");
        error.RunId.Should().Be(run.Id);
        error.AccountId.Should().Be("account-1");
        error.GameBuild.Should().Be("7.20.0");
        error.SnapshotPath.Should().NotBeNull().And.Be(run.Results.Single(r => r.Chore.Id == "use-free-summons").SnapshotPath);
    }

    [Fact]
    public async Task FailureAfterAGameUpdate_IsCollectedAsBrokenByGameUpdate()
    {
        _gamePort.SetChoreResult(_first, new ChoreExecutionResult(false, "method not found"));

        await Orchestrator(target: TestDataBuilder.CreateGameBuild("7.10.0")).ExecuteRunAsync(Account(), _logDirectory);

        _errorLog.Collected.Should().ContainSingle().Which.Kind.Should().Be(CollectedErrorKind.BrokenByGameUpdate);
    }

    [Fact]
    public async Task ProblemsInsideASucceededChore_AreCollected()
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            failed = new[] { new { reason = "the game server rejected ClaimCmd" } },
            notAttempted = 2,
            details = new { sources = new[] { new { source = "Live Arena", status = "unreadable", reason = "screen not found" } } }
        });
        _gamePort.SetChoreResult(_second, new ChoreExecutionResult(true, Data: data));

        await Orchestrator().ExecuteRunAsync(Account(), _logDirectory);

        _errorLog.Collected.Should().OnlyContain(e => e.Kind == CollectedErrorKind.Problem && e.ChoreId == "claim-arena-rewards");
        _errorLog.Collected.Select(e => e.Message).Should().Equal(
            "failed: the game server rejected ClaimCmd",
            "could not read Live Arena: screen not found",
            "2 left for the next Run (out of time)");
    }

    [Fact]
    public async Task StoppedRun_StillCollectsTheErrorsOfTheChoresThatFinished()
    {
        using var cts = new CancellationTokenSource();
        _gamePort.SetChoreResult(_first, new ChoreExecutionResult(false, "Gem Mine not found"));
        _gamePort.StopRunDuring(_second, cts);

        var run = await Orchestrator().ExecuteRunAsync(Account(), _logDirectory, cts.Token);

        run.Status.Should().Be(RunStatus.Stopped);
        _errorLog.Collected.Should().ContainSingle().Which.ChoreId.Should().Be("collect-gem-mine");
    }

    [Fact]
    public async Task RunThatBreaksOff_IsCollectedAsARunError_AndStillThrows()
    {
        var gamePort = new Mock<IGamePort>();
        gamePort.Setup(p => p.GetGameBuildAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("connection refused"));

        var act = () => Orchestrator(gamePort.Object).ExecuteRunAsync(Account(), _logDirectory);

        await act.Should().ThrowAsync<HttpRequestException>();
        var error = _errorLog.Collected.Should().ContainSingle().Subject;
        error.Kind.Should().Be(CollectedErrorKind.RunError);
        error.ChoreId.Should().BeNull();
        error.Message.Should().Be("HttpRequestException: connection refused");
    }

    [Fact]
    public void SameErrorWithOtherNumbers_HasTheSameKey()
    {
        CollectedError Error(string message) => new(DateTimeOffset.UtcNow, CollectedErrorKind.Problem, "run", "acc", "7.20.0",
            "claim-quests", "Claim quests", message);

        Error("3 left for the next Run (out of time)").Key.Should().Be(Error("12 left for the next Run (out of time)").Key);
        Error("failed: quest 4417 rejected").Key.Should().NotBe(Error("could not read Daily").Key);
    }
}
