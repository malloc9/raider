namespace Raider.Tests.Orchestration;

using System.IO;
using Raider.Core.Models;
using Raider.Core.Services;
using Raider.Tests.Fakes;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// Tests for the Claim free Shop offers chore outcomes.
/// </summary>
public sealed class ClaimFreeShopOffersChoreTests
{
    private readonly FakeGamePort _gamePort = new();
    private readonly FakeSnapshotService _snapshotService = new();
    private readonly FakeNotificationService _notificationService = new();
    private readonly RunOrchestrator _orchestrator;
    private readonly string _logDirectory;
    private readonly Chore _chore =
        TestDataBuilder.CreateChore("shop-1", "Claim free Shop offers", ChoreType.ClaimFreeShopOffers);

    public ClaimFreeShopOffersChoreTests()
    {
        _orchestrator = TestDataBuilder.CreateOrchestrator(_gamePort, _snapshotService, _notificationService);
        _logDirectory = Path.Combine(Path.GetTempPath(), "raider-tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_logDirectory);
        _gamePort.SetGameBuild(TestDataBuilder.CreateGameBuild("1.0.0"));
    }

    [Fact]
    public void DefaultRoutine_IncludesClaimFreeShopOffers()
    {
        Routine.Default().Chores.Select(c => c.Type).Should().Contain(ChoreType.ClaimFreeShopOffers);
    }

    [Theory]
    [InlineData("NoShopOffers")]
    [InlineData("NoFreeOffers")]
    public async Task ClaimFreeShopOffers_NothingFree_IsSuccess(string reason)
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: new { outcome = "NothingToDo", reason }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Success);
        _notificationService.NotificationCount.Should().Be(0);
    }

    [Fact]
    public async Task ClaimFreeShopOffers_Success_KeepsTakenOffers()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        var pluginResponse = new
        {
            outcome = "Success",
            done = new[] { new { kind = "give", offerId = 101, type = "GiftOffer" } }
        };
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(true, Data: pluginResponse));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeFalse();
        var result = run.Results.Should().ContainSingle().Subject;
        result.Outcome.Should().Be(ChoreOutcome.Success);
        result.Chore.Type.Should().Be(ChoreType.ClaimFreeShopOffers);
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task ClaimFreeShopOffers_Failure_RaisesNotificationAndSnapshot()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(false, "the game server rejected PurchaseGiveOfferCmd"));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(ChoreType.ClaimFreeShopOffers);
    }

    [Fact]
    public async Task ClaimFreeShopOffers_ShopShowsFreeButNothingFound_RaisesNotificationAndSnapshot()
    {
        var account = TestDataBuilder.CreateAccount(routine: TestDataBuilder.CreateRoutine(_chore));
        var details = new { shopButton = new { showsFree = true, indicator = "Gift", text = "FREE" } };
        _gamePort.SetChoreResult(_chore, new ChoreExecutionResult(
            false,
            "The Shop button shows FREE but no free offer was found to claim",
            Data: new { outcome = "Failed", details }));

        var run = await _orchestrator.ExecuteRunAsync(account, _logDirectory);

        run.HasFailures.Should().BeTrue();
        run.Results.Should().ContainSingle().Which.Outcome.Should().Be(ChoreOutcome.Failed);
        _notificationService.NotificationCount.Should().Be(1);
        _snapshotService.SavedSnapshots.Should().ContainSingle()
            .Which.Result.Chore.Type.Should().Be(ChoreType.ClaimFreeShopOffers);
    }
}
