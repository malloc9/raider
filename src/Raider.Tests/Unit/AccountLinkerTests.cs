namespace Raider.Tests.Unit;

using FluentAssertions;
using Raider.Core.Models;
using Raider.Core.Services;
using Xunit;

public sealed class AccountLinkerTests
{
    private static Instance LoggedIn(int pid, string? userId, string? playerName = null) =>
        new(pid.ToString(), pid, string.Empty, null, InstanceState.Idle, null, null, null, null, userId, playerName);

    private static Account Account(string id, string name, string? gameUserId = null, Routine? routine = null) =>
        new(id, $"{id}@example.com", name, routine ?? Routine.Default(), gameUserId);

    [Fact]
    public void Instance_IsLinkedToTheAccountWithItsGameUserId()
    {
        var accounts = new[] { Account("a", "Alice", "100"), Account("b", "Bob", "200") };

        var (updated, instances, changed) = AccountLinker.Link(accounts, new[] { LoggedIn(1, "200", "Bob") });

        instances.Single().AccountId.Should().Be("b");
        changed.Should().BeFalse();
        updated.Should().BeEquivalentTo(accounts);
    }

    [Fact]
    public void UnknownPlayer_GetsANewAccountNamedAfterThem_WithTheDefaultRoutine()
    {
        var (updated, instances, changed) = AccountLinker.Link(Array.Empty<Account>(), new[] { LoggedIn(1, "300", "Carol") });

        changed.Should().BeTrue();
        var created = updated.Should().ContainSingle().Subject;
        created.DisplayName.Should().Be("Carol");
        created.GameUserId.Should().Be("300");
        created.Routine.Chores.Should().HaveCount(Routine.Default().Chores.Count);
        instances.Single().AccountId.Should().Be(created.Id);
    }

    [Fact]
    public void UnknownPlayer_TakesOverAnUnlinkedAccountWithTheSameName_KeepingItsRoutine()
    {
        var routine = new Routine(Routine.Default().Chores.Take(2).ToList());
        var accounts = new[] { Account("old", "Carol", gameUserId: null, routine) };

        var (updated, instances, changed) = AccountLinker.Link(accounts, new[] { LoggedIn(1, "300", "carol") });

        changed.Should().BeTrue();
        var linked = updated.Should().ContainSingle().Subject;
        linked.Id.Should().Be("old");
        linked.GameUserId.Should().Be("300");
        linked.Routine.Should().Be(routine);
        instances.Single().AccountId.Should().Be("old");
    }

    [Fact]
    public void AnAccountAlreadyLinkedToAnotherPlayer_IsNeverTakenOver()
    {
        var accounts = new[] { Account("a", "Carol", "999") };

        var (updated, instances, _) = AccountLinker.Link(accounts, new[] { LoggedIn(1, "300", "Carol") });

        updated.Should().HaveCount(2);
        instances.Single().AccountId.Should().NotBe("a");
    }

    [Fact]
    public void InstanceWithNobodyLoggedIn_HasNoAccount_AndCreatesNone()
    {
        var (updated, instances, changed) = AccountLinker.Link(
            new[] { Account("a", "Alice", "100") },
            new[] { LoggedIn(1, userId: null) });

        instances.Single().AccountId.Should().BeNull();
        changed.Should().BeFalse();
        updated.Should().ContainSingle();
    }

    [Fact]
    public void PlayerWithoutAName_GetsAnAccountNamedAfterTheirUserId()
    {
        var (updated, _, _) = AccountLinker.Link(Array.Empty<Account>(), new[] { LoggedIn(1, "300", playerName: null) });

        updated.Single().DisplayName.Should().Be("Player 300");
    }
}
