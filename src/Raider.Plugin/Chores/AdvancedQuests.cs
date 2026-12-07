namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Today's Advanced quests (the quest window's Advanced tab), read from the game, and the two kinds Raider works on.
/// <para>
/// Game side: <c>UserWrapper.Quests.QuestData.OpenedStates</c> holds QuestState objects; an Advanced quest is one
/// whose quest (<c>Quests.GetQuest(id)</c>) has <c>CategoryId</c> AdvancedDaily. Its state (<c>StateId</c>: New,
/// InProgress, Completed) and its goal are on the QuestState: <c>Completions</c> holds QuestCompletion objects, each
/// with one <c>By...</c> part set (ByBattle, ByArtifact, ...), and that part holds <c>CountRequired</c>,
/// <c>CountCollected</c> and the goal's conditions as nullable fields (only those that are set apply). Seen live on
/// build 11.95 for quests such as "Clear Stage 15 or higher of the Sand Devil's Necropolis 3 times" and "Make 4
/// Accessory upgrade attempts".
/// </para>
/// </summary>
internal static class AdvancedQuests
{
    private const string Category = "AdvancedDaily";

    /// <summary>The <c>By...</c> parts of a QuestCompletion, one of which says what the quest counts.</summary>
    private static readonly string[] Parts =
    {
        "ByBattle", "ByArtifact", "ByHero", "ByArena", "ByArena3X3", "ByLoot", "ByForge", "ByResourceSpent",
        "ByResourceGained", "ByAction", "ByClient", "ByQuest", "ByMastery", "ByFuse", "ByPowerUp", "ByAllianceActivity",
        "ByBattleSide", "ByRelic", "ByRelicStone", "ByLiveArena", "BySiege", "ByFoggyForest", "ByTournament",
        "BySoloEvent", "ByCvc", "ByCapitolBonus", "ByAreaBonus", "ByLiveArenaSeasons", "ByLeaderboardSeason",
        "ByConditionalPromoCode",
    };

    /// <summary>
    /// One Advanced quest: what it counts (<paramref name="Part"/>, such as ByBattle) with its set conditions, and how
    /// far it is. <paramref name="Goal"/> is the part's game object, for reading a condition the summary leaves out.
    /// </summary>
    internal sealed record AdvancedQuest(
        int QuestId,
        string State,
        string Part,
        long Collected,
        long Required,
        Dictionary<string, string> Conditions,
        [property: System.Text.Json.Serialization.JsonIgnore] object? Goal)
    {
        public bool IsOpen => State is "New" or "InProgress";

        public override string ToString() =>
            $"Advanced quest {QuestId} ({Part} {string.Join(", ", Conditions.Select(c => $"{c.Key}={c.Value}"))}; {Collected}/{Required})";
    }

    /// <summary>Today's Advanced quests, any state (main thread).</summary>
    public static List<AdvancedQuest> Today(object userWrapper)
    {
        var result = new List<AdvancedQuest>();
        var quests = GetRequired(userWrapper, "Quests");
        foreach (var state in Items(Get(GetRequired(quests, "QuestData"), "OpenedStates")))
        {
            var questId = Convert.ToInt32(Get(state, "QuestId"));
            var quest = Call(quests, "GetQuest", questId);
            if (quest == null || Get(quest, "CategoryId")?.ToString() != Category)
            {
                continue;
            }

            result.Add(Read(questId, state));
        }

        return result;
    }

    /// <summary>
    /// Reads one quest's state and goal from its QuestState: what it counts (the <c>By...</c> part of its first
    /// QuestCompletion), its set conditions and how far it is. Works for any quest category, Missions included.
    /// </summary>
    public static AdvancedQuest Read(int questId, object state)
    {
        var stateId = Get(state, "StateId")?.ToString() ?? "?";
        var completion = Items(Get(state, "Completions")).FirstOrDefault();
        string? part = null;
        object? goal = null;
        foreach (var name in completion == null ? Array.Empty<string>() : Parts)
        {
            if (Get(completion!, name) is { } value)
            {
                (part, goal) = (name, value);
                break;
            }
        }

        return new AdvancedQuest(
            questId,
            stateId,
            part ?? "?",
            goal == null ? 0 : Convert.ToInt64(Get(goal, "CountCollected") ?? 0L),
            goal == null ? 0 : Convert.ToInt64(Get(goal, "CountRequired") ?? 0L),
            goal == null ? new Dictionary<string, string>() : SetConditions(goal),
            goal);
    }

    /// <summary>The open Advanced quests that count battles in one Dungeon region from a stage number up.</summary>
    public static List<DungeonStageQuest> DungeonStageQuests(object userWrapper) =>
        Today(userWrapper)
            .Where(q => q.IsOpen && q.Part == "ByBattle"
                        && q.Conditions.ContainsKey("RegionTypeId")
                        && q.Conditions.TryGetValue("MinStageOrFloorNumber", out var min) && int.TryParse(min, out _))
            .Select(q => new DungeonStageQuest(q, q.Conditions["RegionTypeId"], int.Parse(q.Conditions["MinStageOrFloorNumber"])))
            .ToList();

    /// <summary>An open Advanced quest that counts battles on stage <paramref name="MinStage"/> or higher of a region.</summary>
    internal sealed record DungeonStageQuest(AdvancedQuest Quest, string Region, int MinStage);

    /// <summary>
    /// The open Advanced quests that count accessory upgrade attempts: ByAction with the action code UpgradeAccessory
    /// ("Make 4 Accessory upgrade attempts"; a failed upgrade counts too).
    /// </summary>
    public static List<AdvancedQuest> AccessoryUpgradeQuests(object userWrapper) =>
        Today(userWrapper)
            .Where(q => q.IsOpen && q.Part == "ByAction" && q.Conditions.GetValueOrDefault("Code") == "UpgradeAccessory")
            .ToList();

    /// <summary>The goal's conditions that are set: nullable fields with a value, flags that are true.</summary>
    private static Dictionary<string, string> SetConditions(object goal)
    {
        var conditions = new Dictionary<string, string>();
        foreach (var property in goal.GetType().GetProperties())
        {
            if (property.Name is "CountRequired" or "CountCollected" || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            // ByAction's action code is a plain enum, not a nullable condition
            if (property.Name == "Code" && property.PropertyType.IsEnum)
            {
                conditions["Code"] = property.GetValue(goal)?.ToString() ?? "";
                continue;
            }

            var type = property.PropertyType;
            var isNullable = type.IsGenericType && type.GetGenericTypeDefinition().FullName == "Il2CppSystem.Nullable`1";
            if (!isNullable)
            {
                continue;
            }

            try
            {
                if (NullableField(goal, property.Name) is { } value)
                {
                    conditions[property.Name] = value.ToString() ?? "";
                }
            }
            catch
            {
                // a condition that cannot be read is left out of the summary
            }
        }

        return conditions;
    }
}
