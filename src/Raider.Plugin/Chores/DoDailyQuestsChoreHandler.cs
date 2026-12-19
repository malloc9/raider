namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Do Daily quests: reads today's Daily quests, claims the completed ones, and lists for each open one which Chore
/// does it, or that Raider cannot do it yet (see <see cref="DailyQuestCatalog"/>). It runs after the other Chores, so
/// whatever they did today already counts.
/// <para>
/// Game side: <c>UserWrapper.PeriodicQuests.PeriodicData.Groups</c>, the group whose <c>GroupId</c> is Daily. Each
/// UserPeriodicQuestStateData has its kind (<c>QuestStaticData.PrototypeId</c>), the points it needs
/// (<c>QuestStaticData.NeedCollectPoints</c>), its state (<c>QuestStateId</c>: New, Active, Completed, Closed) and
/// its progress (<c>QuestState.Completions</c>, a QuestCompletionPeriodic with <c>CurrentPoints</c>). A Completed
/// one is claimed with <c>ClaimPeriodicQuestRewardCmd(questId)</c>, then it is Closed.
/// </para>
/// </summary>
internal sealed class DoDailyQuestsChoreHandler : IChoreHandler
{
    private const string ClaimPeriodic = "Client.Model.Gameplay.Quests.Commands.ClaimPeriodicQuestRewardCmd";
    private const string CompleteTheOthers = "PerformPack";

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ChoreRun.ExecuteAsync("Do Daily quests", parameters, Plan);

    private static ChorePlan Plan(object userWrapper)
    {
        var quests = Today(userWrapper);
        if (quests.Count == 0)
        {
            return ChorePlan.Nothing("NoDailyQuests");
        }

        var details = new
        {
            done = quests.Count(q => q.Status == "Done"),
            total = quests.Count,
            notDoneYet = quests.Where(q => q.Status is "NotSolvedYet" or "UnknownKind").Select(q => q.Description),
            quests,
            // What each of today's Advanced quests counts, and how far it is; claimed by Claim quests
            advancedQuests = AdvancedQuestsReport(userWrapper)
        };
        var commands = quests
            .Where(q => q.State == "Completed")
            .Select(q => new PlannedCommand(ClaimPeriodic, new object?[] { q.QuestId },
                new { q.QuestId, q.Kind, q.Description }, () => Recheck(q.QuestId)))
            .ToList();

        // "Complete the other Daily quests" (PerformPack) completes only once every other one is claimed, so when
        // the claims above finish the rest, it is claimed right after them; its recheck skips it otherwise
        var pack = quests.FirstOrDefault(q => q.Kind == CompleteTheOthers && q.State is "New" or "Active");
        if (commands.Count > 0 && pack != null
            && quests.Where(q => q.QuestId != pack.QuestId).All(q => q.State is "Completed" or "Closed"))
        {
            commands.Add(new PlannedCommand(ClaimPeriodic, new object?[] { pack.QuestId },
                new { pack.QuestId, pack.Kind, pack.Description }, () => Recheck(pack.QuestId)));
        }

        return commands.Count == 0 ? ChorePlan.Nothing("NothingToClaim", details) : new ChorePlan(commands, "", details);
    }

    private static object AdvancedQuestsReport(object userWrapper)
    {
        try
        {
            return AdvancedQuests.Today(userWrapper).Select(q => q.ToString() + $" [{q.State}]").ToList();
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetBaseException().Message})";
        }
    }

    /// <summary>One of today's Daily quests, as reported back to Raider.</summary>
    internal sealed record DailyQuest(
        int QuestId,
        string Kind,
        string Description,
        string State,
        long Progress,
        int Needed,
        string Status,
        string[] DoneBy,
        int? ArtifactLevel = null);

    /// <summary>Today's Daily quests.</summary>
    internal static List<DailyQuest> Today(object userWrapper)
    {
        var result = new List<DailyQuest>();
        var periodicData = Get(GetRequired(userWrapper, "PeriodicQuests"), "PeriodicData");
        foreach (var group in Items(periodicData == null ? null : Get(periodicData, "Groups")))
        {
            if (Get(group, "GroupId")?.ToString() != "Daily")
            {
                continue;
            }

            foreach (var quest in Items(Get(group, "PeriodicQuestsData")))
            {
                var staticData = Get(quest, "QuestStaticData");
                var kind = staticData == null ? "?" : Get(staticData, "PrototypeId")?.ToString() ?? "?";
                var needed = staticData == null ? 0 : Convert.ToInt32(Get(staticData, "NeedCollectPoints"));
                var state = Get(quest, "QuestStateId")?.ToString() ?? "?";
                var entry = DailyQuestCatalog.For(kind);
                var artifactLevel = kind == DailyQuestCatalog.UpgradeArtifactToLevel ? ArtifactLevel(staticData) : null;
                var status = state switch
                {
                    "Closed" => "Done",
                    "Completed" => "Claimable",
                    _ when entry == null => "UnknownKind",
                    _ when !entry.Solved => "NotSolvedYet",
                    _ => "Open"
                };
                result.Add(new DailyQuest(
                    Convert.ToInt32(Get(quest, "QuestId")),
                    kind,
                    artifactLevel is { } level
                        ? $"Upgrade an artifact to level {level}"
                        : entry?.Description ?? $"{kind} (a kind of Daily quest Raider does not know yet)",
                    state,
                    Progress(quest),
                    needed,
                    status,
                    entry?.DoneBy ?? Array.Empty<string>(),
                    artifactLevel));
            }
        }

        return result;
    }

    /// <summary>
    /// The level an "Upgrade an artifact to a level" quest asks for (QuestStaticData.Filter.ArtifactLevel, an
    /// Il2CppSystem.Nullable&lt;int&gt;); null when the game does not say.
    /// </summary>
    private static int? ArtifactLevel(object? staticData)
    {
        try
        {
            var filter = staticData == null ? null : Get(staticData, "Filter");
            return filter != null && NullableField(filter, "ArtifactLevel") is { } level ? Convert.ToInt32(level) : null;
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Do Daily quests: could not read the level an artifact quest asks for: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The points a quest has collected so far (QuestState.Completions[i].Periodic.CurrentPoints); 0 when the game
    /// does not say.
    /// </summary>
    private static long Progress(object quest)
    {
        try
        {
            var questState = Get(quest, "QuestState");
            return Items(questState == null ? null : Get(questState, "Completions"))
                .Select(completion => Get(completion, "Periodic"))
                .OfType<object>()
                .Select(periodic => Convert.ToInt64(Get(periodic, "CurrentPoints") ?? 0L))
                .DefaultIfEmpty(0)
                .Max();
        }
        catch (Exception ex)
        {
            RaiderPlugin.Log.LogWarning($"Do Daily quests: could not read a quest's progress: {ex.Message}");
            return 0;
        }
    }

    /// <summary>Runs on the main thread right before each claim: the quest must still be completed and unclaimed.</summary>
    private static string? Recheck(int questId) =>
        GameAccess.GetUserWrapper() is { } userWrapper
        && Today(userWrapper).Any(q => q.QuestId == questId && q.State == "Completed")
            ? null
            : $"Daily quest {questId} is no longer waiting to be claimed";
}
