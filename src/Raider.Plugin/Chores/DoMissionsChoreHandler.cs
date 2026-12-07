namespace Raider.Plugin.Chores;

using static Raider.Plugin.Chores.ClaimChore;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Do Missions: claims the Missions (the game's progression missions, shown by chapter) that are done, and the
/// chapter reward once a whole chapter is. It also lists the open Missions, each with what it counts, so the kinds
/// Raider could work on can be read from a dry run.
/// <para>
/// Game side the Missions are "recommended quests": <c>UserWrapper.RecommendedQuests</c> splits them into sections
/// (<c>RecommendedQuestSectionId</c>: ArbiterSection, RamantuSection, Missions3Section), each a row of chapters
/// (<c>RecommendedQuestGroupId</c> Group1..Group10, <c>StaticData.GroupsBySection</c>), each with a chapter reward
/// (<c>GroupInfoFor(group).Reward</c>).
/// <list type="bullet">
/// <item>A Mission is a QuestState in <c>Quests.QuestData.OpenedStates</c> whose quest has <c>CategoryId</c>
/// Recommended, with its chapter in <c>RecommendedQuestGroupId</c>. A <c>Completed</c> one whose prize was not
/// given → <c>ClaimQuestRewardCmd(questId)</c>, as for the other quests.</item>
/// <item>A chapter whose Missions are all done (<c>IsCompleted(group)</c>) and that is still one of the player's
/// <c>RecommendedQuestsData.ActiveGroups</c>, not yet in <c>CompletedGroups</c> →
/// <c>ClaimRecommendedQuestsProgressRewardCmd(group)</c>. Read from Raid 11.95's interop; unverified live.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class DoMissionsChoreHandler : IChoreHandler
{
    private const string Category = "Recommended";
    private const string ClaimQuest = "Client.Model.Gameplay.Quests.Commands.ClaimQuestRewardCmd";
    private const string ClaimChapter = "Client.Model.Gameplay.Quests.Commands.ClaimRecommendedQuestsProgressRewardCmd";
    private const string GroupIdType = "SharedModel.Meta.Quests.RecommendedQuestGroupId";

    private static readonly ClaimSource[] Sources =
    {
        new("Missions", DoneMissions),
        new("Mission chapters", DoneChapters),
    };

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ClaimChore.ExecuteAsync("Do Missions", parameters, Sources, Overview);

    /// <summary>Every Mission the player has opened, as the game holds it (main thread).</summary>
    internal static List<(AdvancedQuests.AdvancedQuest Quest, string? Chapter, bool PrizeGiven)> Opened(object user)
    {
        var result = new List<(AdvancedQuests.AdvancedQuest, string?, bool)>();
        var quests = GetRequired(user, "Quests");
        foreach (var state in Items(Get(GetRequired(quests, "QuestData"), "OpenedStates")).ToList())
        {
            var questId = Convert.ToInt32(Get(state, "QuestId"));
            if (Call(quests, "GetQuest", questId) is not { } quest || Get(quest, "CategoryId")?.ToString() != Category)
            {
                continue;
            }

            var chapter = NullableField(state, "RecommendedQuestGroupId")?.ToString();
            result.Add((AdvancedQuests.Read(questId, state), chapter, Flag(state, "PrizeGiven")));
        }

        return result;
    }

    private static SourceFinding DoneMissions(object user) => SourceFinding.Ready(
        Opened(user)
            .Where(m => m.Quest.State == "Completed" && !m.PrizeGiven)
            .Select(m => new Claim(ClaimQuest, new object?[] { m.Quest.QuestId },
                new { mission = m.Quest.QuestId, chapter = m.Chapter },
                Recheck(u => MissionWaiting(u, m.Quest.QuestId), $"Mission {m.Quest.QuestId} is no longer waiting"))));

    private static bool MissionWaiting(object user, int questId) =>
        Opened(user).Any(m => m.Quest.QuestId == questId && m.Quest.State == "Completed" && !m.PrizeGiven);

    private static SourceFinding DoneChapters(object user) => SourceFinding.Ready(
        Chapters(user)
            .Where(c => c.RewardWaiting)
            .Select(c => new Claim(ClaimChapter, new object?[] { GameEnum(GroupIdType, c.Chapter) },
                new { section = c.Section, chapter = c.Chapter },
                Recheck(u => Chapters(u).Any(x => x.Chapter == c.Chapter && x.RewardWaiting),
                    $"the {c.Section} {c.Chapter} reward is no longer waiting"))));

    /// <summary>One chapter of Missions and where the player is with it.</summary>
    private sealed record MissionChapter(string Section, string Chapter, bool Available, bool Done, bool Active, bool Claimed)
    {
        public bool RewardWaiting => Available && Done && Active && !Claimed;
    }

    private static List<MissionChapter> Chapters(object user)
    {
        var missions = GetRequired(user, "RecommendedQuests");
        var staticData = StaticGet(missions, "StaticData") ?? throw new InvalidOperationException("Raid has no Missions data");
        var data = GetRequired(missions, "RecommendedQuestsData");
        var active = Items(Get(data, "ActiveGroups")).Select(g => g.ToString()).ToHashSet();
        var claimed = Items(Get(data, "CompletedGroups")).Select(g => g.ToString()).ToHashSet();

        var chapters = new List<MissionChapter>();
        var bySection = Get(staticData, "GroupsBySection");
        foreach (var section in Keys(bySection))
        {
            var available = Ask(missions, "IsSectionAvailable", section);
            var groups = Items(Call(bySection!, "get_Item", section)).ToList();
            foreach (var group in groups)
            {
                var name = group.ToString()!;
                chapters.Add(new MissionChapter(section.ToString()!, name, available,
                    Ask(missions, "IsCompleted", group), active.Contains(name), claimed.Contains(name)));
            }
        }

        return chapters;
    }

    /// <summary>Where the player is in each section, and each open Mission with what it counts (for a dry run).</summary>
    private static object Overview(object user)
    {
        var data = GetRequired(GetRequired(user, "RecommendedQuests"), "RecommendedQuestsData");
        return new
        {
            chapters = Chapters(user),
            lastCompletedChapter = NullableField(data, "LastCompletedGroup")?.ToString(),
            firstChapterSkippedAndRewardNotClaimed = Flag(data, "FirstGroupSkippedAndRewardWasNotClaimed"),
            missions = Opened(user).Select(m => new
            {
                m.Quest.QuestId,
                m.Chapter,
                m.Quest.State,
                m.PrizeGiven,
                m.Quest.Part,
                m.Quest.Collected,
                m.Quest.Required,
                m.Quest.Conditions,
            }).ToList(),
        };
    }
}
