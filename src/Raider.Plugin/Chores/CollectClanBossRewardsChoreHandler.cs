namespace Raider.Plugin.Chores;

using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Collect Clan boss rewards: takes every chest the Clan's bosses have left for the player, Clan Boss, Hydra and
/// Chimera alike.
/// <para>
/// Game side (the game calls a Clan an Alliance): <c>UserWrapper.Alliance.HasAlliance</c> says whether the player is
/// in one. Each of <c>Alliance.Bosses</c>, <c>Alliance.Hydras</c> and <c>Alliance.Chimeras</c> keeps the rewards
/// waiting per difficulty (<c>RewardsByBossId</c>, <c>RewardsByHydraDifficulty</c>,
/// <c>RewardsByChimeraDifficulty</c>), and <c>RewardsFor(difficulty)</c> lists the ones still to take. One command
/// takes one difficulty's chest: <c>TakeAllianceBossRewardCmd(AllianceBossTypeId)</c>,
/// <c>TakeAllianceHydraRewardCmd(AllianceHydraDifficultyLevel)</c>,
/// <c>TakeAllianceChimeraRewardCmd(AllianceChimeraDifficulty)</c>. Each is checked again right before it is issued.
/// </para>
/// </summary>
internal sealed class CollectClanBossRewardsChoreHandler : IChoreHandler
{
    private const string Commands = "Client.Model.Gameplay.Alliance.Commands.";

    private static readonly Enemy[] Enemies =
    {
        new("Clan Boss", "Bosses", "RewardsByBossId", Commands + "ClanBossRewards.TakeAllianceBossRewardCmd"),
        new("Hydra", "Hydras", "RewardsByHydraDifficulty", Commands + "HydraRewards.TakeAllianceHydraRewardCmd"),
        new("Chimera", "Chimeras", "RewardsByChimeraDifficulty", Commands + "ChimeraRewards.TakeAllianceChimeraRewardCmd"),
    };

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ChoreRun.ExecuteAsync("Collect Clan boss rewards", parameters, Plan);

    private static ChorePlan Plan(object userWrapper)
    {
        var alliance = GetRequired(userWrapper, "Alliance");
        if (!Convert.ToBoolean(Get(alliance, "HasAlliance")))
        {
            return ChorePlan.Nothing("NotInClan");
        }

        var commands = new List<PlannedCommand>();
        var found = new List<object>();
        foreach (var enemy in Enemies)
        {
            var wrapper = GetRequired(alliance, enemy.Wrapper);
            var difficulties = Difficulties(wrapper, enemy);
            found.Add(new
            {
                enemy = enemy.Name,
                anyRewardAvailable = Convert.ToBoolean(Call(wrapper, "AnyRewardAvailable")),
                difficulties = difficulties.Select(d => $"{d}={Waiting(wrapper, d)}")
            });
            foreach (var difficulty in difficulties)
            {
                var rewards = Waiting(wrapper, difficulty);
                if (rewards > 0)
                {
                    var item = new { enemy = enemy.Name, difficulty = difficulty.ToString(), rewards };
                    commands.Add(new PlannedCommand(enemy.Command, new[] { difficulty }, item, () => Recheck(enemy, difficulty)));
                }
            }
        }

        return commands.Count == 0
            ? ChorePlan.Nothing("NoClanBossRewards", found)
            : new ChorePlan(commands, "", found);
    }

    /// <summary>The difficulties the game keeps rewards for, as the game's own enum values.</summary>
    private static List<object> Difficulties(object wrapper, Enemy enemy) =>
        Items(Get(wrapper, enemy.RewardsByDifficulty))
            .Select(entry => Get(entry, "Key"))
            .OfType<object>()
            .ToList();

    /// <summary>How many rewards are still to take for one difficulty.</summary>
    private static int Waiting(object wrapper, object difficulty) =>
        Items(Call(wrapper, "RewardsFor", difficulty)).Count();

    /// <summary>Runs on the main thread right before each command: the chest must still be waiting.</summary>
    private static string? Recheck(Enemy enemy, object difficulty)
    {
        var wrapper = Raider.Plugin.Game.GameAccess.GetUserWrapper() is { } userWrapper
            ? Get(GetRequired(userWrapper, "Alliance"), enemy.Wrapper)
            : null;
        return wrapper != null && Waiting(wrapper, difficulty) > 0
            ? null
            : $"no {enemy.Name} {difficulty} reward left to take";
    }

    private sealed record Enemy(string Name, string Wrapper, string RewardsByDifficulty, string Command);
}
