namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Level up Guardian Ring champions: a champion training in a Guardian Ring Training Camp slot earns experience over
/// time; once it has earned a level, the Guardian Ring shows a red dot and the slot's "Upgrade to lvl. X" button
/// applies the levels. This Chore applies them for every slot that has earned at least one.
/// <para>
/// Game side (the game calls the Guardian Ring the Academy): <c>UserWrapper.Academy.TrainingCamp</c>
/// (Client.Model.Gameplay.Academy.TrainingCamp.TrainingCampWrapper):
/// <list type="bullet">
/// <item><c>IndicatorAvailable()</c> is the red dot.</item>
/// <item><c>TrainingCampData.Slots</c> lists the slots (SharedModel.Meta.TrainingCamp.TrainingCampSlotInfo:
/// <c>Index</c>, <c>Level</c>, <c>HeroId</c>, <c>TrainingStartTime</c>).</item>
/// <item><c>NormalizedHeroExperience(hero)</c> is the champion's experience with the training so far added.</item>
/// <item><c>TrainingCampSlotInfoExtensions.TotalXpForLevelRange(from, to, grade)</c> (static) is the experience a
/// champion of that grade needs to go from one level to another.</item>
/// <item><c>LevelUpHeroInTrainingCampCmd(slotIndex)</c> is the "Upgrade to lvl. X" button: it gives the champion the
/// levels it has earned. The game's own validation refuses it when nothing is earned yet.</item>
/// </list>
/// </para>
/// <para>
/// Nothing is spent: the upgrade costs nothing. A slot is upgraded only when its champion is below its grade's
/// maximum level and its trained experience reaches the next level; each slot is checked again on the main thread
/// right before its command.
/// </para>
/// </summary>
internal sealed class LevelUpGuardianRingChoreHandler : IChoreHandler
{
    private const string LevelUpInCamp = "Client.Model.Gameplay.Academy.TrainingCamp.Commands.LevelUpHeroInTrainingCampCmd";
    private const string SlotExtensions =
        "Client.ViewModel.Contextes.Academy.Tabs.TrainingCamp.Extensions.TrainingCampSlotInfoExtensions";

    /// <summary>A champion's maximum level is 10 per star (HeroGrade Stars1 .. Stars6).</summary>
    private const int LevelsPerStar = 10;

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ChoreRun.ExecuteAsync("Level up Guardian Ring champions", parameters, Plan);

    private static ChorePlan Plan(object userWrapper)
    {
        var camp = TrainingCamp(userWrapper);
        var redDot = Convert.ToBoolean(Call(camp, "IndicatorAvailable"));
        var slots = Slots(userWrapper, camp).ToList();
        var commands = slots
            .Where(s => s.Ready)
            .Select(s => new PlannedCommand(
                LevelUpInCamp,
                new object?[] { s.Index },
                new { slot = s.Index, heroId = s.HeroId, champion = s.Name, fromLevel = s.Level, toLevel = s.ReachedLevel },
                () => Recheck(s.Index, s.HeroId)))
            .ToList();

        var details = new { redDot, slots };
        if (slots.All(s => s.HeroId == null))
        {
            return ChorePlan.Nothing("NoChampionTraining", details);
        }

        return commands.Count == 0 ? ChorePlan.Nothing("NoLevelEarned", details) : new ChorePlan(commands, "", details);
    }

    private static object TrainingCamp(object userWrapper) =>
        GetRequired(GetRequired(userWrapper, "Academy"), "TrainingCamp");

    /// <summary>Every Training Camp slot, with its champion and how far its training has got.</summary>
    private static IEnumerable<SlotReport> Slots(object userWrapper, object camp)
    {
        var heroes = GetRequired(userWrapper, "Heroes");
        foreach (var slot in Items(Get(GetRequired(camp, "TrainingCampData"), "Slots")))
        {
            var index = Convert.ToInt32(Get(slot, "Index"));
            var heroId = Convert.ToInt32(Get(slot, "HeroId"));
            if (heroId <= 0)
            {
                yield return new SlotReport(index, null, null, null, null, null, null, null, null, false, "empty");
                continue;
            }

            yield return Describe(heroes, camp, index, heroId);
        }
    }

    private static SlotReport Describe(object heroes, object camp, int index, int heroId)
    {
        try
        {
            var hero = Call(heroes, "GetHero", heroId);
            if (hero == null)
            {
                return new SlotReport(index, heroId, null, null, null, null, null, null, null, false, "champion not found");
            }

            var grade = Get(hero, "Grade")!;
            var level = Convert.ToInt32(Get(hero, "Level"));
            var maxLevel = MaxLevel(grade);
            var experience = Convert.ToInt32(Get(hero, "Experience"));
            var trained = Convert.ToInt32(Call(camp, "NormalizedHeroExperience", hero));
            if (level >= maxLevel)
            {
                return new SlotReport(index, heroId, Name(hero), grade.ToString(), level, maxLevel, experience, trained, level,
                    false, "at its maximum level");
            }

            // The highest level the trained experience reaches (counted from the start of the current level)
            var reached = level;
            while (reached < maxLevel && trained >= XpForLevels(level, reached + 1, grade))
            {
                reached++;
            }

            return new SlotReport(index, heroId, Name(hero), grade.ToString(), level, maxLevel, experience, trained, reached,
                reached > level, reached > level ? null : "still training");
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Could not read Guardian Ring slot {index}: {ex.GetBaseException().Message}");
            return new SlotReport(index, heroId, null, null, null, null, null, null, null, false,
                $"unreadable ({ex.GetBaseException().Message})");
        }
    }

    /// <summary><c>TrainingCampSlotInfoExtensions.TotalXpForLevelRange(from, to, grade)</c>.</summary>
    private static int XpForLevels(int from, int to, object grade)
    {
        var type = GameAccess.FindGameType(SlotExtensions)
            ?? throw new GameMemberMissingException($"type {SlotExtensions}");
        var method = type.GetMethod("TotalXpForLevelRange",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new GameMemberMissingException($"{SlotExtensions}.TotalXpForLevelRange");
        try
        {
            return Convert.ToInt32(method.Invoke(null, new[] { from, to, grade }));
        }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new GameCallException(ex.InnerException.Message, ex.InnerException);
        }
    }

    /// <summary>10 levels per star: HeroGrade Stars1 is 1, Stars6 is 6.</summary>
    private static int MaxLevel(object grade) => Convert.ToInt32(grade) * LevelsPerStar;

    /// <summary>Runs on the main thread right before the upgrade: the same champion must still have earned a level.</summary>
    private static string? Recheck(int slotIndex, int? heroId)
    {
        var userWrapper = GameAccess.GetUserWrapper();
        if (userWrapper == null)
        {
            return "no player is logged in";
        }

        var slot = Slots(userWrapper, TrainingCamp(userWrapper)).FirstOrDefault(s => s.Index == slotIndex);
        if (slot == null || slot.HeroId != heroId)
        {
            return "the slot's champion changed";
        }

        return slot.Ready ? null : $"no level earned any more ({slot.NotReadyBecause})";
    }

    private static string Name(object hero)
    {
        try
        {
            var type = Get(hero, "Type");
            var name = type == null ? null : Get(type, "Name");
            return (name == null ? null : Get(name, "DefaultValue")?.ToString() ?? Get(name, "Key")?.ToString())
                ?? $"type {Get(hero, "TypeId")}";
        }
        catch
        {
            return $"type {Get(hero, "TypeId")}";
        }
    }

    /// <summary>One Training Camp slot, for the plan and the report.</summary>
    private sealed record SlotReport(
        int Index,
        int? HeroId,
        string? Name,
        string? Grade,
        int? Level,
        int? MaxLevel,
        int? Experience,
        int? TrainedExperience,
        int? ReachedLevel,
        bool Ready,
        string? NotReadyBecause);
}
