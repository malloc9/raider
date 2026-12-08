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
}
