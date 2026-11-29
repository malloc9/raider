namespace Raider.Plugin.Chores;

using System.Text.Json;
using Raider.Plugin.Game;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Open Mystery shards: summons from 3 Mystery shards a day, or as many as the player has when fewer.
/// <para>
/// Game side: <c>UserWrapper.Shards.GetShard(ShardTypeId.Mystery)</c> (SharedModel.Meta.Shards.Shard) holds the
/// player's <c>Count</c>; <c>OpenShardsCmd(ShardTypeId, count)</c> opens them. One shard per command, like pressing
/// Summon x1 that many times; the shard count is read again on the main thread right before each one, and the game
/// itself refuses a summon it cannot do (for example a full champion roster).
/// </para>
/// <para>Parameter <c>count</c>: how many to open (default 3).</para>
/// </summary>
internal sealed class OpenMysteryShardsChoreHandler : IChoreHandler
{
    private const string Open = "Client.Model.Gameplay.Shards.Commands.OpenShardsCmd";
    private const string ShardTypeIdName = "SharedModel.Meta.Shards.ShardTypeId";
    private const int MysteryShard = 1;
    private const int DefaultCount = 3;

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters)
    {
        var wanted = Count(parameters) ?? DefaultCount;
        return ChoreRun.ExecuteAsync("Open Mystery shards", parameters, userWrapper => Plan(userWrapper, wanted));
    }

    private static ChorePlan Plan(object userWrapper, int wanted)
    {
        var have = MysteryShards(userWrapper);
        var opening = Math.Min(wanted, have);
        var details = new { mysteryShards = have, wanted, opening };
        if (opening <= 0)
        {
            return ChorePlan.Nothing(have <= 0 ? "NoMysteryShards" : "NoneWanted", details);
        }

        var typeId = Enum.ToObject(
            GameAccess.FindGameType(ShardTypeIdName) ?? throw new GameMemberMissingException($"type {ShardTypeIdName}"),
            MysteryShard);
        var commands = Enumerable.Range(1, opening)
            .Select(n => new PlannedCommand(Open, new object?[] { typeId, 1 }, new { shard = "Mystery", number = n }, Recheck))
            .ToList();
        return new ChorePlan(commands, "", details);
    }

    /// <summary>Runs on the main thread right before each summon: there must still be a Mystery shard to open.</summary>
    private static string? Recheck() =>
        GameAccess.GetUserWrapper() is { } userWrapper && MysteryShards(userWrapper) > 0
            ? null
            : "no Mystery shard left";

    private static int MysteryShards(object userWrapper)
    {
        var shards = GetRequired(userWrapper, "Shards");
        var typeId = Enum.ToObject(
            GameAccess.FindGameType(ShardTypeIdName) ?? throw new GameMemberMissingException($"type {ShardTypeIdName}"),
            MysteryShard);
        var shard = Call(shards, "GetShard", typeId);
        return shard == null ? 0 : Convert.ToInt32(Get(shard, "Count"));
    }

    private static int? Count(Dictionary<string, object>? parameters) =>
        parameters != null && parameters.TryGetValue("count", out var value)
            ? value switch
            {
                int i => i,
                long l => (int)l,
                JsonElement { ValueKind: JsonValueKind.Number } e => e.GetInt32(),
                _ => null
            }
            : null;
}
