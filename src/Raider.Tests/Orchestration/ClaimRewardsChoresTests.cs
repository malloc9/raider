namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// The Claim login, Arena and Clan rewards Chores: nothing to claim is no failure, a claim that failed leaves the
/// others' results, and a Chore that could not read its sources fails like any other, without stopping the Run.
/// </summary>
public sealed class ClaimRewardsChoresTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;

    public ClaimRewardsChoresTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    public static TheoryData<ChoreType> ClaimChores => new()
    {
        ChoreType.ClaimLoginRewards,
        ChoreType.ClaimArenaRewards,
        ChoreType.ClaimClanRewards,
    };

    private static Chore ChoreOf(ChoreType type) => Routine.Groups.SelectMany(g => g.Chores).Single(c => c.Type == type);

    [Theory]
    [MemberData(nameof(ClaimChores))]
    public void DefaultRoutine_IncludesTheClaimChore(ChoreType type)
    {
        Routine.Default().Chores.Select(c => c.Type).Should().Contain(type);
    }

    [Fact]
    public void LoginRewards_AreCollectedFirst_ArenaAndClanRewards_AfterTheBattlesAndKeys()
    {
        var order = Routine.Default().RunOrder().Select(c => c.Type).ToList();

        order.IndexOf(ChoreType.ClaimLoginRewards).Should().BeLessThan(order.IndexOf(ChoreType.PlayClassicArena));
        order.IndexOf(ChoreType.ClaimArenaRewards).Should().BeGreaterThan(order.IndexOf(ChoreType.PlayDoomTower));
        order.IndexOf(ChoreType.ClaimClanRewards).Should().BeGreaterThan(order.IndexOf(ChoreType.FightClanBoss));
        order.IndexOf(ChoreType.ClaimClanRewards).Should().BeLessThan(order.IndexOf(ChoreType.DoDailyQuests));
    }

    [Theory]
    [MemberData(nameof(ClaimChores))]
    public async Task NothingToClaim_IsSuccess(ChoreType type)
    {
        var chore = ChoreOf(type);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(chore));
        _gamePort.SetChoreResult(chore, new ChoreExecutionResult(true, Data: new
        {
            outcome = "NothingToDo",
            reason = "NothingToClaim",
            sources = new[] { new { source = "Clan activity", status = "nothing", reason = "NotInClan" } }
        }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(ClaimChores))]
    public async Task SomeClaimsFailed_KeepsWhatWasClaimed(ChoreType type)
    {
        var chore = ChoreOf(type);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(chore));
        _gamePort.SetChoreResult(chore, new ChoreExecutionResult(true, Data: new
        {
            outcome = "Success",
            done = new[] { new { source = "Live Arena daily wins", reward = new { wins = 3 } } },
            failed = new[] { new { item = new { source = "Live Arena milestones" }, reason = "the game server rejected it" } },
        }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Data.Should().NotBeNull();
    }

    [Theory]
    [MemberData(nameof(ClaimChores))]
    public async Task UnreadableSources_FailTheChore_ButNotTheRun(ChoreType type)
    {
        var chore = ChoreOf(type);
        var gemMine = ChoreOf(ChoreType.CollectGemMine);
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(chore, gemMine));
        _gamePort.SetChoreResult(chore, new ChoreExecutionResult(false, "Could not read any reward source: Clan quests (renamed)"));
        _gamePort.SetChoreResult(gemMine, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason = "MineEmpty" }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.Results.Should().HaveCount(2);
        run.Results.Single(r => r.Chore.Type == type).Outcome.Should().Be(ChoreOutcome.Failed);
        run.Results.Single(r => r.Chore.Type == ChoreType.CollectGemMine).Outcome.Should().Be(ChoreOutcome.Success);
        _snapshotService.SavedSnapshots.Should().ContainSingle().Which.Result.Chore.Type.Should().Be(type);
    }
}
