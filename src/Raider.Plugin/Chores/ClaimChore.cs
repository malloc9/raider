namespace Raider.Plugin.Chores;

using Raider.Plugin.Game;

/// <summary>
/// Runs a Claim Chore: plans its sources with <see cref="ClaimPlanner"/> and takes the rewards through
/// <see cref="ChoreRun"/>, which issues them one at a time and goes on past a claim the game rejects or does not
/// answer. A source that could not be read is logged and listed in the result's details (<c>sources</c>).
/// </summary>
internal static class ClaimChore
{
    public static Task<ChoreHandlerResult> ExecuteAsync(
        string choreName,
        Dictionary<string, object>? parameters,
        IReadOnlyList<ClaimSource> sources,
        Func<object, object?>? overview = null) =>
        ChoreRun.ExecuteAsync(choreName, parameters, userWrapper => Plan(choreName, userWrapper, sources, overview));

    /// <param name="overview">More for the result's details, read before anything is claimed; one that cannot be read
    /// is reported as such and claims nothing less.</param>
    private static ChorePlan Plan(string choreName, object userWrapper, IReadOnlyList<ClaimSource> sources, Func<object, object?>? overview)
    {
        var plan = ClaimPlanner.Plan(userWrapper, sources);
        object? seen = null;
        if (overview != null)
        {
            try
            {
                seen = overview(userWrapper);
            }
            catch (Exception ex)
            {
                seen = new { unreadable = ex.GetBaseException().Message };
            }
        }

        foreach (var source in plan.Unreadable)
        {
            RaiderPlugin.Log.LogWarning($"{choreName}: could not read {source.Source}: {source.Reason}");
        }

        object details = overview == null ? new { sources = plan.Sources } : new { sources = plan.Sources, overview = seen };
        if (plan.Error != null)
        {
            return ChorePlan.Failed(plan.Error, details);
        }

        return plan.Claims.Count == 0
            ? ChorePlan.Nothing("NothingToClaim", details)
            : new ChorePlan(
                plan.Claims.Select(c => new PlannedCommand(c.Claim.CommandType, c.Claim.Args,
                    new { source = c.Source, reward = c.Claim.Item }, c.Claim.Recheck,
                    KnownRejection: c.Claim.KnownRejection)).ToList(),
                "",
                details);
    }

    /// <summary>The player's current state, for a recheck; null when the game has none (it is skipped then).</summary>
    public static object? CurrentUser() => GameAccess.GetUserWrapper();

    /// <summary>A recheck that reads the current state and asks <paramref name="stillReady"/>.</summary>
    public static Func<string?> Recheck(Func<object, bool> stillReady, string goneReason) => () =>
        CurrentUser() is { } user
            ? stillReady(user) ? null : goneReason
            : "no logged-in player state";

    /// <summary>Calls a game method that answers yes or no.</summary>
    public static bool Ask(object target, string method, params object?[] args) =>
        Convert.ToBoolean(Il2CppReflection.Call(target, method, args));

    /// <summary>Reads a yes-or-no property or field of a game object.</summary>
    public static bool Flag(object target, string name) => Convert.ToBoolean(Il2CppReflection.Get(target, name));

    /// <summary>
    /// Runs one of the game's own Assert* checks (the ones its commands validate with): true when it passes, false when
    /// the game refuses. A missing member still throws, so a game update shows up as an unreadable source.
    /// </summary>
    public static bool GameAllows(Action check)
    {
        try
        {
            check();
            return true;
        }
        catch (GameCallException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a static property of a game object's type (or a base type), such as a competition's <c>StaticData</c>,
    /// which <see cref="Il2CppReflection.Get"/> (instance members only) does not see.
    /// </summary>
    public static object? StaticGet(object instance, string name)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.DeclaredOnly;
        for (var type = instance.GetType(); type != null; type = type.BaseType)
        {
            if (type.GetProperty(name, flags) is { } property && property.GetIndexParameters().Length == 0)
            {
                try
                {
                    return property.GetValue(null);
                }
                catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
                {
                    throw new GameCallException(ex.InnerException.Message, ex.InnerException);
                }
            }
        }

        throw new GameMemberMissingException($"static {instance.GetType().FullName}.{name}");
    }

    /// <summary>
    /// The keys of a game collection of key/value pairs, copied out first: some of the game's collections are lazy
    /// and break ("Collection was modified") if the game is asked anything while they are being walked.
    /// </summary>
    public static List<object> Keys(object? collection) =>
        Il2CppReflection.Items(collection).Select(entry => Il2CppReflection.Get(entry, "Key")).OfType<object>().ToList();

    /// <summary>A value of one of the game's enums, by name.</summary>
    public static object GameEnum(string typeName, string name) =>
        Enum.Parse(GameAccess.FindGameType(typeName) ?? throw new GameMemberMissingException($"type {typeName}"), name);

    /// <summary>An Il2CppSystem List&lt;int&gt; for a command argument.</summary>
    public static object Il2CppIntList(IEnumerable<int> values)
    {
        var listType = Type.GetType("Il2CppSystem.Collections.Generic.List`1, Il2Cppmscorlib", throwOnError: true)!
            .MakeGenericType(typeof(int));
        var list = Activator.CreateInstance(listType)!;
        var add = listType.GetMethod("Add", new[] { typeof(int) })
                  ?? throw new GameMemberMissingException("Il2CppSystem List<int>.Add");
        foreach (var value in values)
        {
            add.Invoke(list, new object[] { value });
        }

        return list;
    }
}
