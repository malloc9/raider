namespace Raider.Plugin.Chores;

/// <summary>The upgrade quest an artifact upgrade works on.</summary>
internal enum UpgradeGoal
{
    /// <summary>The Daily quest for artifacts upgraded to a level (UpgradeArtifactsToSpecificLevel).</summary>
    ToLevel,

    /// <summary>The Daily quest for artifact upgrades (UpgradeArtifacts).</summary>
    Upgrades,

    /// <summary>The Advanced quest for accessory upgrade attempts.</summary>
    AccessoryUpgrades
}

/// <summary>An artifact or accessory no champion wears.</summary>
internal sealed record UpgradeCandidate(int Id, bool IsArtifact, int Rank, int Rarity, int Level);

/// <summary>
/// The open upgrade quests: <paramref name="ToLevel"/> is the level the Daily quest asks an artifact to reach, null
/// when that quest is not open today.
/// </summary>
internal sealed record UpgradeQuests(int? ToLevel, bool Upgrades, bool AccessoryUpgrades);

/// <summary>What to upgrade next, or why nothing (<see cref="Nothing"/>).</summary>
internal sealed record UpgradeChoice(UpgradeGoal? Goal, UpgradeCandidate? Artifact, string? Nothing);

/// <summary>
/// Which open upgrade quest Upgrade artifacts works on, and with which unworn artifact. Pure: no game access, so it
/// is unit-tested.
/// <para>
/// The quests in order: an artifact upgraded to a level first (its upgrades count for the upgrades quest too), then
/// artifact upgrades, then accessory upgrade attempts. A quest with nothing to upgrade for it is passed over.
/// </para>
/// <para>
/// To a level: an artifact (not an accessory) below that level, the lowest rank, then rarity, then the highest level
/// first, so as few and as cheap upgrades as can be reach it; one already at the level would not count. The other
/// quests: the lowest rank, then rarity, then level, never one at the maximum level. The artifact being upgraded
/// (<c>keepId</c>) is kept while it still fits.
/// </para>
/// </summary>
internal static class ArtifactUpgradePlanner
{
    public const int MaxLevel = 16;

    public static UpgradeChoice Choose(UpgradeQuests quests, IEnumerable<UpgradeCandidate> free, int? keepId)
    {
        var all = free.ToList();
        string? firstNothing = null;
        foreach (var goal in Open(quests))
        {
            var candidates = goal switch
            {
                UpgradeGoal.ToLevel => all
                    .Where(a => a.IsArtifact && a.Level < quests.ToLevel!.Value)
                    .OrderBy(a => a.Rank).ThenBy(a => a.Rarity).ThenByDescending(a => a.Level).ThenBy(a => a.Id),
                _ => all
                    .Where(a => a.IsArtifact == (goal != UpgradeGoal.AccessoryUpgrades) && a.Level < MaxLevel)
                    .OrderBy(a => a.Rank).ThenBy(a => a.Rarity).ThenBy(a => a.Level).ThenBy(a => a.Id)
            };
            var list = candidates.ToList();
            var artifact = list.FirstOrDefault(a => a.Id == keepId) ?? list.FirstOrDefault();
            if (artifact != null)
            {
                return new UpgradeChoice(goal, artifact, null);
            }

            firstNothing ??= goal switch
            {
                UpgradeGoal.ToLevel => "NoFreeArtifactBelowLevel",
                UpgradeGoal.Upgrades => "NoFreeArtifact",
                _ => "NoFreeAccessory"
            };
        }

        return new UpgradeChoice(null, null, firstNothing ?? "NoUpgradeQuest");
    }

    private static IEnumerable<UpgradeGoal> Open(UpgradeQuests quests)
    {
        if (quests.ToLevel != null)
        {
            yield return UpgradeGoal.ToLevel;
        }

        if (quests.Upgrades)
        {
            yield return UpgradeGoal.Upgrades;
        }

        if (quests.AccessoryUpgrades)
        {
            yield return UpgradeGoal.AccessoryUpgrades;
        }
    }
}
