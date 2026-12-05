namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Upgrade artifacts, a step of Do Daily quests: when today's Daily quests ask for artifact upgrades
/// (UpgradeArtifacts) and the quest is still open, upgrades an artifact no champion wears, one level at a time,
/// until the quest is completed; then, when an open Advanced quest asks for accessory upgrade attempts
/// (<see cref="AdvancedQuests.AccessoryUpgradeQuests"/>), does the same with an accessory no champion wears. At most
/// 10 upgrades a Run in all. Upgrades cost silver (an upgrade can fail and still cost it, as in the game).
/// <para>
/// Which artifact: one in the inventory that no champion wears (<c>Free()</c>), not an accessory (or only an
/// accessory, for the Advanced quest), below the maximum level (16): the lowest rank first, then the lowest rarity, then the lowest level, so the upgrades are as cheap as
/// they come. The same artifact is upgraded again while it can be.
/// </para>
/// <para>
/// Game side: <c>UserWrapper.Artifacts</c> (EquipmentWrapper): <c>Free()</c> lists unworn artifacts (Artifact:
/// <c>Id</c>, <c>Level</c>, <c>RankId</c>, <c>RarityId</c>, <c>IsArtifact</c>), <c>Location(id)</c> where it is.
/// <c>UpgradeArtifactCmd(UpgradeArtifactRequestDto { ArtifactId, ArtifactLocation })</c> upgrades it by one level.
/// </para>
/// <para>Parameters: <c>dryRun</c>, <c>maxUpgrades</c> (default 10).</para>
/// </summary>
internal sealed class UpgradeArtifactsChoreHandler : IChoreHandler
{
    private const string ChoreName = "Upgrade artifacts";
    private const string Upgrade = "Client.Model.Gameplay.Artifacts.Commands.UpgradeArtifactCmd";
    private const string RequestType = "SharedModel.Meta.Artifacts.Dtos.UpgradeArtifactRequestDto";
    private const string ResourceTypeIdName = "SharedModel.Meta.Account.ResourceTypeId";
    private const string QuestKind = "UpgradeArtifacts";
    private const int MaxLevel = 16;
    private const int DefaultMaxUpgrades = 10;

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

                if (upgrades.Count >= maxUpgrades)
                {
                    stopped = $"made the {maxUpgrades} upgrade(s) allowed";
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
        var quest = DoDailyQuestsChoreHandler.Today(userWrapper)
            .FirstOrDefault(q => q.Kind == QuestKind && q.State is "New" or "Active");
        // The Daily artifact quest first; the Advanced accessory quest once it is done
        var accessoryQuest = quest == null ? AdvancedQuests.AccessoryUpgradeQuests(userWrapper).FirstOrDefault() : null;
        if (quest == null && accessoryQuest == null)
        {
            return new PlanInfo { Nothing = "NoUpgradeQuest" };
        }

        var wantArtifact = quest != null;
        var candidates = Items(Call(GetRequired(userWrapper, "Artifacts"), "Free"))
            .Where(a => Convert.ToBoolean(Get(a, "IsArtifact")) == wantArtifact)
            .Select(a => new ArtifactInfo(
                Convert.ToInt32(Get(a, "Id")),
                Get(a, "KindId")?.ToString() ?? "?",
                Convert.ToInt32(Get(a, "RankId")),
                Get(a, "RarityId")?.ToString() ?? "?",
                Convert.ToInt32(Get(a, "RarityId")),
                Convert.ToInt32(Get(a, "Level"))))
            .Where(a => a.Level < MaxLevel)
            .ToList();
        var artifact = candidates.FirstOrDefault(a => a.Id == keepId)
            ?? candidates.OrderBy(a => a.Rank).ThenBy(a => a.RarityValue).ThenBy(a => a.Level).ThenBy(a => a.Id).FirstOrDefault();
        return new PlanInfo
        {
            Nothing = artifact == null ? (wantArtifact ? "NoFreeArtifact" : "NoFreeAccessory") : null,
            Quest = quest != null
                ? $"Daily: {quest.Progress}/{quest.Needed}"
                : $"Advanced, accessory upgrades: {accessoryQuest!.Collected}/{accessoryQuest.Required}",
            Artifact = artifact,
            FreeArtifacts = candidates.Count,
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
        public string? Quest { get; init; }
        public ArtifactInfo? Artifact { get; init; }
        public string? ArtifactName => Artifact?.ToString();
        public int FreeArtifacts { get; init; }
        public long Silver { get; init; }
    }

    private sealed record ArtifactInfo(int Id, string Kind, int Rank, string Rarity, int RarityValue, int Level)
    {
        public override string ToString() => $"{Rank}-star {Rarity} {Kind} #{Id} (level {Level})";
    }
}
