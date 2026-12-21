namespace Raider.Tests.Unit;

using System.Text.Json;
using Raider.Core.Models;
using Raider.Desktop.ViewModels;
using Raider.Tests.TestHelpers;
using Xunit;
using FluentAssertions;

/// <summary>
/// The Run results shown in an Instance's tab: a line per Chore with the failures first, a one-line headline, and the
/// resources spent and gained.
/// </summary>
public sealed class RunSummaryTests
{
    [Fact]
    public void Running_NamesTheChore_AndItsPlace() =>
        RunSummary.Running(new RunProgress(TestDataBuilder.CreateChore("ff", "Play Faction Wars", ChoreType.PlayFactionWars), 12, 18))
            .Should().Be("▶ Play Faction Wars (12 of 18)");

    [Fact]
    public void Waiting_SaysUntilWhen_InLocalTime_AndForWhichChore()
    {
        var until = new DateTimeOffset(2026, 12, 21, 20, 47, 0, TimeSpan.Zero);
        var chore = TestDataBuilder.CreateChore("tag-team", "Play Tag Team Arena", ChoreType.PlayTagTeamArena);

        RunSummary.Running(new RunProgress(chore, 12, 13, until))
            .Should().Be($"⏸ Waiting until {until.ToLocalTime():HH:mm} for Play Tag Team Arena's next pass (12 of 13)");
    }

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static ChoreResult Done(string name, object? data = null) =>
        ChoreResult.Success(TestDataBuilder.CreateChore(name, name), Now, Now,
            data: data == null ? null : JsonSerializer.SerializeToElement(data));

    private static ChoreResult Failed(string name, string error) =>
        ChoreResult.Failed(TestDataBuilder.CreateChore(name, name), error, null, Now, Now);

    private static Run RunOf(IReadOnlyDictionary<string, double>? resources, RunStatus status, params ChoreResult[] results) =>
        new("run", TestDataBuilder.CreateAccount(), GameBuild.Unknown, GameBuild.Unknown, results, Now, Now, "logs",
            status, status == RunStatus.Stopped ? "Stopped during Play Campaign" : null, resources);

    private static Run RunOf(params ChoreResult[] results) => RunOf(null, RunStatus.Completed, results);

    [Fact]
    public void Lines_PutFailuresFirst_ThenTheRestInRunOrder()
    {
        var run = RunOf(
            Done("Claim Playtime rewards"),
            Done("Collect Gem Mine", new { outcome = "NothingToDo", reason = "NotReady" }),
            Failed("Play Campaign", "No team"));

        RunSummary.Lines(run).Select(l => (l.Kind, l.Chore)).Should().Equal(
            (RunResultKind.Failed, "Play Campaign"),
            (RunResultKind.Done, "Claim Playtime rewards"),
            (RunResultKind.NothingToDo, "Collect Gem Mine"));
        RunSummary.Lines(run)[0].ToString().Should().Be("✗ Play Campaign: No team");
    }

    [Fact]
    public void Lines_StoppedRun_EndsWithWhatStoppedIt()
    {
        var run = RunOf(null, RunStatus.Stopped, Done("Claim Playtime rewards"));

        RunSummary.Lines(run).Last().Should().Be(
            new RunResultLine(RunResultKind.Stopped, "Stopped during Play Campaign", "stopped by you"));
    }

    [Fact]
    public void Headline_CountsEachKind_FailuresFirst()
    {
        var run = RunOf(Done("A"), Done("B"), Failed("C", "x"), Done("D", new { outcome = "NothingToDo" }));

        RunSummary.Headline(run).Should().Be("1 failed · 2 done · 1 nothing to do");
    }

    [Fact]
    public void SpentAndGained_SplitTheResourceChanges_LargestFirst()
    {
        var run = RunOf(new Dictionary<string, double>
        {
            ["Energy"] = -240, ["Token"] = -10, ["Silver"] = 125000, ["Gem"] = 30, ["Orb_MagicLow"] = 2,
        }, RunStatus.Completed, Done("A"));

        RunSummary.Spent(run).Select(l => (l.Name, l.Amount)).Should().Equal(("Energy", "−240"), ("Classic Arena tokens", "−10"));
        RunSummary.Gained(run).Select(l => l.Name).Should().Equal("Silver", "Gems", "Orb Magic Low");
        RunSummary.Gained(run)[0].Amount.Should().StartWith("+125");
    }

    [Theory]
    [InlineData("FractionWarKey_DarkElves", "Faction Wars keys (Dark Elves)")]
    [InlineData("AutoBattleTicket", "Auto battle tickets")]
    [InlineData("MythicalDust", "Mythical Dust")]
    public void ResourceName_IsReadable(string gameName, string shown)
    {
        RunSummary.ResourceName(gameName).Should().Be(shown);
    }

    [Fact]
    public void ABrokenOffRun_SaysWhyFirst_AndInItsHeadline()
    {
        var run = new Run("run", TestDataBuilder.CreateAccount(), GameBuild.Unknown, GameBuild.Unknown,
            new[] { Done("Claim Playtime rewards") }, Now, Now, "logs", RunStatus.Aborted,
            "Raid stopped answering (the game closed or crashed); 4 Chore(s) not run, from Play Campaign on");

        var lines = RunSummary.Lines(run);
        lines[0].Kind.Should().Be(RunResultKind.Aborted);
        lines[0].Detail.Should().Contain("stopped answering");
        RunSummary.Headline(run).Should().StartWith("broke off");
    }

    [Fact]
    public void AClaimTheServerRefused_ShowsAsAProblem_NotAFailure()
    {
        var line = RunSummary.Line(Done("Claim Arena rewards", new
        {
            outcome = "Refused",
            refused = new[] { new { item = new { league = "SilverI" }, reason = "the game server rejected ClaimLastLeagueRewardCmd" } }
        }));

        line.Kind.Should().Be(RunResultKind.Problems);
        line.Detail.Should().StartWith("nothing taken: refused by the game server");
    }
}
