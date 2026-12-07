namespace Raider.Plugin.Chores;

/// <summary>
/// The stage a Mission asks for, read from what it counts (its goal's <c>By...</c> part and set conditions, as
/// <see cref="AdvancedQuests.Read"/> gives them). Pure: no game access, so it is unit-tested.
/// </summary>
/// <param name="Area">"Story" (Campaign) or "Dungeon".</param>
/// <param name="Region">The game's RegionTypeId name, such as Region12 or ArcaneKeep.</param>
/// <param name="Difficulty">The game's DifficultyId name: Normal, Hard ... for the Campaign; None (normal) for a
/// Dungeon unless the Mission names one.</param>
/// <param name="Number">The stage number in its region.</param>
/// <param name="ForStars">True when the Mission asks for the stage's stars (3 stars on a Campaign stage), not just a win.</param>
internal sealed record MissionStage(string Area, string Region, string Difficulty, int Number, bool ForStars = false)
{
    public override string ToString() => $"{Area} {Region} {Difficulty} {Number}{(ForStars ? " for stars" : "")}";
}

internal static class MissionGoals
{
    /// <summary>The Dungeons (RegionTypeId names) whose stages Raider plays for a Mission.</summary>
    public static readonly IReadOnlySet<string> DungeonRegions = new HashSet<string>(StringComparer.Ordinal)
    {
        "DragonsLair", "IceGolemCave", "FireGolemCave", "SpiderCave", "MinotaurCave",
        "VoidKeep", "SpiritKeep", "MagicKeep", "ForceKeep", "ArcaneKeep",
    };

    /// <summary>
    /// The stage that works on a Mission, or null when it asks for no one stage Raider plays: a Campaign stage
    /// ("Beat stage 12-7 on Hard", "Get 3 stars on 12-7 Hard"), or a Dungeon stage or higher ("Beat stage 5 or higher of
    /// the Dragon's Lair 10 times", "Collect 25 items from stage 5 or higher of the Arcane Keep"). For "or higher" it is
    /// the lowest stage that counts: the surest win, and the one unlocked first.
    /// </summary>
    public static MissionStage? StageOf(string part, IReadOnlyDictionary<string, string> conditions)
    {
        if (part is not ("ByBattle" or "ByLoot") || !conditions.TryGetValue("RegionTypeId", out var region))
        {
            return null;
        }

        // A battle goal with an action (Clan Boss damage and the like) counts something other than winning a stage
        if (conditions.ContainsKey("Action"))
        {
            return null;
        }

        var area = conditions.GetValueOrDefault("AreaTypeId");
        var number = Number(conditions, "StageOrFloorNumber") ?? Number(conditions, "MinStageOrFloorNumber");
        if (number is not { } stage || stage < 1)
        {
            return null;
        }

        if (area == "Story" && region.StartsWith("Region", StringComparison.Ordinal) && part == "ByBattle")
        {
            return new MissionStage("Story", region, conditions.GetValueOrDefault("Difficulty") ?? "Normal", stage,
                ForStars: conditions.GetValueOrDefault("CollectStars") == "True");
        }

        if ((area is null or "Dungeon") && DungeonRegions.Contains(region))
        {
            return new MissionStage("Dungeon", region, conditions.GetValueOrDefault("Difficulty") ?? "None", stage);
        }

        return null;
    }

    private static int? Number(IReadOnlyDictionary<string, string> conditions, string name) =>
        conditions.TryGetValue(name, out var text) && int.TryParse(text, out var value) ? value : null;
}
