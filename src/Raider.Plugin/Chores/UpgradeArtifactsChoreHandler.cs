namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Upgrade artifacts, a step of Do Daily quests: when today's Daily quests ask for an artifact upgraded to a level
/// (UpgradeArtifactsToSpecificLevel, the level in the quest's filter) and the quest is still open, upgrades an
/// artifact no champion wears, one level at a time, until it reaches that level, and another while the quest wants
/// more; then, when they ask for artifact upgrades (UpgradeArtifacts), upgrades one until that quest is completed;
/// then, when an open Advanced quest asks for accessory upgrade attempts
/// (<see cref="AdvancedQuests.AccessoryUpgradeQuests"/>), does the same with an accessory no champion wears. At most
/// 10 upgrades a Run in all, or 20 while working on the to-level quest. Upgrades cost silver (an upgrade can fail
/// and still cost it, as in the game).
/// <para>
/// Which artifact: see <see cref="ArtifactUpgradePlanner"/>. Always one in the inventory that no champion wears
/// (<c>Free()</c>), the cheapest first; the same one is upgraded again while it can be.
/// </para>
/// <para>
/// Game side: <c>UserWrapper.Artifacts</c> (EquipmentWrapper): <c>Free()</c> lists unworn artifacts (Artifact:
/// <c>Id</c>, <c>Level</c>, <c>RankId</c>, <c>RarityId</c>, <c>IsArtifact</c>), <c>Location(id)</c> where it is.
/// <c>UpgradeArtifactCmd(UpgradeArtifactRequestDto { ArtifactId, ArtifactLocation })</c> upgrades it by one level.
/// </para>
/// <para>Parameters: <c>dryRun</c>, <c>maxUpgrades</c> (default 10), <c>maxLevelUpgrades</c> (default 20).</para>
/// </summary>
internal sealed class UpgradeArtifactsChoreHandler : IChoreHandler
{
    private const string ChoreName = "Upgrade artifacts";
    private const string Upgrade = "Client.Model.Gameplay.Artifacts.Commands.UpgradeArtifactCmd";
    private const string RequestType = "SharedModel.Meta.Artifacts.Dtos.UpgradeArtifactRequestDto";
    private const string ResourceTypeIdName = "SharedModel.Meta.Account.ResourceTypeId";
    private const string QuestKind = "UpgradeArtifacts";
    private const int MaxLevel = ArtifactUpgradePlanner.MaxLevel;
    private const int DefaultMaxUpgrades = 10;
    private const int DefaultMaxLevelUpgrades = 20;

    public async Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        var log = RaiderPlugin.Log;
        if (!GameAccess.IsInGame())
        {
            return new ChoreHandlerResult(false, "No player is logged in to the game yet");
        }

        try
        {
            var plan = await MainThread.RunAsync(() => Plan(null));
            if (plan.Nothing != null)
            {
                log.LogInfo($"{ChoreName}: nothing to do ({plan.Nothing})");
                return new ChoreHandlerResult(true, null, new { outcome = "NothingToDo", reason = plan.Nothing, gemsCollected = 0, details = plan });
            }

            if (Flag(parameters, "dryRun"))
            {
                return new ChoreHandlerResult(true, null, new { outcome = "DryRun", gemsCollected = 0, details = plan });
            }

            var maxUpgrades = Number(parameters, "maxUpgrades") ?? DefaultMaxUpgrades;
            var maxLevelUpgrades = Number(parameters, "maxLevelUpgrades") ?? DefaultMaxLevelUpgrades;
            var artifactId = plan.Artifact!.Id;
            var silverBefore = plan.Silver;
            var upgrades = new List<string>();
            string? stopped = null;
            while (true)
            {
                var now = await MainThread.RunAsync(() => Plan(artifactId));
                if (now.Nothing == "NoUpgradeQuest")
                {
                    stopped = "the artifact and accessory upgrade quests are done";
                    break;
                }

                // Reaching a quest's level can take more upgrades than the other quests are allowed
                var allowed = now.Goal == UpgradeGoal.ToLevel ? maxLevelUpgrades : maxUpgrades;
                if (upgrades.Count >= allowed)
                {
                    stopped = $"made the {allowed} upgrade(s) allowed";
                    break;
                }

                if (now.Artifact == null)
                {
                    stopped = "no artifact left to upgrade";
                    break;
                }

                var artifact = now.Artifact;
                artifactId = artifact.Id;
                var args = await MainThread.RunAsync(() => new object?[] { Request(artifact.Id) });
                var result = await GameCommands.RunAsync(Upgrade, args, TimeSpan.FromSeconds(30), () => Recheck(artifact.Id));
                if (result.Status != CommandStatus.Ok)
                {
                    stopped = $"upgrading {artifact} failed: {result.Error}";
                    break;
                }

                var levelNow = await MainThread.RunAsync(() => LevelOf(artifact.Id));
                upgrades.Add(levelNow > artifact.Level ? $"{artifact} -> level {levelNow}" : $"{artifact}: the upgrade failed (as it can in the game)");
                log.LogInfo($"{ChoreName}: {upgrades[^1]}");
            }

            var silverAfter = await MainThread.RunAsync(Silver);
            if (upgrades.Count == 0)
            {
                return new ChoreHandlerResult(false, $"{ChoreName}: {stopped}", new { artifact = plan.Artifact.ToString() });
            }

            return new ChoreHandlerResult(true, null, new
            {
                outcome = "Success",
                stopped,
                upgrades,
                silverSpent = silverBefore - silverAfter,
                gemsCollected = 0
            });
        }
        catch (Exception ex)
        {
            log.LogError($"{ChoreName} failed: {ex}");
            return new ChoreHandlerResult(false, $"{ChoreName} failed: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>
    /// The artifact to upgrade (main thread); <paramref name="keepId"/> keeps the one already being upgraded while it
    /// can still be.
    /// </summary>
    private static PlanInfo Plan(int? keepId)
    {
        var userWrapper = GameAccess.GetUserWrapper() ?? throw new GameStateException("no logged-in player state");
        var today = DoDailyQuestsChoreHandler.Today(userWrapper).Where(q => q.State is "New" or "Active").ToList();
        // A to-level quest whose level the game does not say is left alone (Do Daily quests lists it as open)
        var toLevel = today.FirstOrDefault(q => q.Kind == DailyQuestCatalog.UpgradeArtifactToLevel && q.ArtifactLevel != null);
        var upgrades = today.FirstOrDefault(q => q.Kind == QuestKind);
        // The Daily artifact quests first; the Advanced accessory quest once they are done
        var accessoryQuest = toLevel == null && upgrades == null
            ? AdvancedQuests.AccessoryUpgradeQuests(userWrapper).FirstOrDefault()
            : null;

        var free = Items(Call(GetRequired(userWrapper, "Artifacts"), "Free"))
            .Select(a => new ArtifactInfo(
                Convert.ToInt32(Get(a, "Id")),
                Convert.ToBoolean(Get(a, "IsArtifact")),
                Get(a, "KindId")?.ToString() ?? "?",
                Convert.ToInt32(Get(a, "RankId")),
                Get(a, "RarityId")?.ToString() ?? "?",
                Convert.ToInt32(Get(a, "RarityId")),
                Convert.ToInt32(Get(a, "Level"))))
            .ToList();
        var choice = ArtifactUpgradePlanner.Choose(
            new UpgradeQuests(toLevel?.ArtifactLevel, upgrades != null, accessoryQuest != null),
            free.Select(a => a.Candidate), keepId);
        if (choice.Goal == null)
        {
            return new PlanInfo { Nothing = choice.Nothing, FreeArtifacts = free.Count };
        }

        return new PlanInfo
        {
            Goal = choice.Goal,
            Quest = choice.Goal switch
            {
                UpgradeGoal.ToLevel => $"Daily, an artifact to level {toLevel!.ArtifactLevel}: {toLevel.Progress}/{toLevel.Needed}",
                UpgradeGoal.Upgrades => $"Daily, artifact upgrades: {upgrades!.Progress}/{upgrades.Needed}",
                _ => $"Advanced, accessory upgrades: {accessoryQuest!.Collected}/{accessoryQuest.Required}"
            },
            Artifact = free.First(a => a.Id == choice.Artifact!.Id),
            FreeArtifacts = free.Count,
            Silver = Silver()
        };
    }

    /// <summary>UpgradeArtifactRequestDto for one artifact where it is (main thread).</summary>
    private static object Request(int artifactId)
    {
        var type = GameAccess.FindGameType(RequestType) ?? throw new GameMemberMissingException($"type {RequestType}");
        var request = New(type);
        (type.GetProperty("ArtifactId") ?? throw new GameMemberMissingException($"{RequestType}.ArtifactId")).SetValue(request, artifactId);
        var location = Call(GetRequired(GameAccess.GetUserWrapper()!, "Artifacts"), "Location", artifactId);
        (type.GetProperty("ArtifactLocation") ?? throw new GameMemberMissingException($"{RequestType}.ArtifactLocation")).SetValue(request, location);
        return request;
    }

    /// <summary>Right before each upgrade (main thread): the artifact still unworn and below the maximum level.</summary>
    private static string? Recheck(int artifactId)
    {
        var artifacts = GetRequired(GameAccess.GetUserWrapper()!, "Artifacts");
        var free = Items(Call(artifacts, "Free")).FirstOrDefault(a => Convert.ToInt32(Get(a, "Id")) == artifactId);
        if (free == null)
        {
            return $"artifact {artifactId} is worn by a champion now, or gone";
        }

        return Convert.ToInt32(Get(free, "Level")) < MaxLevel ? null : $"artifact {artifactId} is at its maximum level";
    }

    private static int LevelOf(int artifactId) =>
        Call(GetRequired(GameAccess.GetUserWrapper()!, "Artifacts"), "One", artifactId) is { } artifact
            ? Convert.ToInt32(Get(artifact, "Level"))
            : -1;

    private static long Silver()
    {
        var account = GetRequired(GameAccess.GetUserWrapper()!, "Account");
        var silver = Enum.Parse(
            GameAccess.FindGameType(ResourceTypeIdName) ?? throw new GameMemberMissingException($"type {ResourceTypeIdName}"),
            "Silver");
        return (long)Convert.ToDouble(Call(account, "ResourceCount", silver));
    }

    private static bool Flag(Dictionary<string, object>? parameters, string name) =>
        parameters != null && parameters.TryGetValue(name, out var value)
        && value switch { bool b => b, JsonElement { ValueKind: JsonValueKind.True } => true, _ => false };

    private static int? Number(Dictionary<string, object>? parameters, string name) =>
        parameters != null && parameters.TryGetValue(name, out var value)
            ? value switch
            {
                int i => i,
                long l => (int)l,
                JsonElement { ValueKind: JsonValueKind.Number } e => e.GetInt32(),
                _ => null
            }
            : null;

    private sealed class PlanInfo
    {
        public string? Nothing { get; init; }
        public UpgradeGoal? Goal { get; init; }
        public string? Quest { get; init; }
        public ArtifactInfo? Artifact { get; init; }
        public string? ArtifactName => Artifact?.ToString();
        public int FreeArtifacts { get; init; }
        public long Silver { get; init; }
    }

    private sealed record ArtifactInfo(int Id, bool IsArtifact, string Kind, int Rank, string Rarity, int RarityValue, int Level)
    {
        public UpgradeCandidate Candidate => new(Id, IsArtifact, Rank, RarityValue, Level);

        public override string ToString() => $"{Rank}-star {Rarity} {Kind} #{Id} (level {Level})";
    }
}
