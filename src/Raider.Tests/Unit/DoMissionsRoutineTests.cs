namespace Raider.Tests.Unit;

using Raider.Core.Models;
using Xunit;
using FluentAssertions;

/// <summary>
/// Do Missions runs after Do Daily quests (whose steps spend energy on today's quests first) and brings its own
/// battle steps, right before it, as Do Daily quests does.
/// </summary>
public sealed class DoMissionsRoutineTests
{
    private static Chore Get(ChoreType type) => Routine.Groups.SelectMany(g => g.Chores).Single(c => c.Type == type);

    [Fact]
    public void DefaultRoutine_HasDoMissions_ButNotItsSteps()
    {
        var types = Routine.Default().Chores.Select(c => c.Type).ToList();

        types.Should().Contain(ChoreType.DoMissions);
        types.Should().NotContain(new[] { ChoreType.PlayMissionCampaign, ChoreType.PlayMissionDungeons });
    }

    [Fact]
    public void Run_PlaysTheMissionStages_AfterDailyQuests_RightBeforeDoMissions()
    {
        var run = Routine.Default().RunOrder().Select(c => c.Type).ToList();

        run.IndexOf(ChoreType.PlayMissionDungeons).Should().BeGreaterThan(run.IndexOf(ChoreType.DoDailyQuests));
        run.SkipWhile(t => t != ChoreType.PlayMissionDungeons).Take(3).Should()
            .Equal(ChoreType.PlayMissionDungeons, ChoreType.PlayMissionCampaign, ChoreType.DoMissions);
        run.IndexOf(ChoreType.DoMissions).Should().BeLessThan(run.IndexOf(ChoreType.ClaimQuests));
    }

    [Fact]
    public void WithoutDoMissions_NoMissionStageIsPlayed()
    {
        var routine = new Routine(new[] { Get(ChoreType.DoDailyQuests), Get(ChoreType.ClaimQuests) });

        routine.RunOrder().Select(c => c.Type).Should()
            .NotContain(new[] { ChoreType.PlayMissionCampaign, ChoreType.PlayMissionDungeons });
    }

    [Fact]
    public void AStepSavedOnItsOwn_RunsOnce_WithDoMissions()
    {
        var step = Routine.MissionSteps[0];
        var routine = new Routine(new[] { step, Get(ChoreType.DoMissions) });

        routine.RunOrder().Count(c => c.Type == step.Type).Should().Be(1);
    }
}
