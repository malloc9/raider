#if RAID_INTEROP
extern alias UnityInterop;
#endif
using Il2CppInterop.Runtime;
using static Raider.Plugin.Game.Il2CppReflection;

namespace Raider.Plugin.Game;

/// <summary>
/// Reports which of the game's screens are open, read-only (GET /raider/ui-probe).
/// <para>
/// Every screen and dialog is a <c>Client.MVVM.Base.View.BaseView</c> MonoBehaviour holding its view model as
/// <c>Context</c>; the active views' context types say what the player sees (for example
/// <c>ArenaDialog.ArenaBattleTabContext</c> while the Classic Arena list is open).
/// </para>
/// </summary>
internal static class UiProbe
{
    private const string BaseViewTypeName = "Client.MVVM.Base.View.BaseView";

    /// <summary>Runs on the main thread.</summary>
    public static object Describe(string? contextFilter)
    {
#if RAID_INTEROP
        var baseViewType = GameAccess.FindGameType(BaseViewTypeName)
            ?? throw new GameMemberMissingException($"type {BaseViewTypeName}");
        var found = UnityInterop::UnityEngine.Object.FindObjectsOfType(Il2CppType.From(baseViewType));
        var views = new List<(string context, string view, string path, bool active, object? contextObject)>();
        foreach (var obj in found)
        {
            if (obj == null)
            {
                continue;
            }

            var behaviour = (UnityInterop::UnityEngine.Behaviour)CastTo(obj, typeof(UnityInterop::UnityEngine.Behaviour));
            var view = CastTo(obj, baseViewType);
            var context = Get(view, "Context");
            views.Add((
                context == null ? "(none)" : Il2CppTypeName(context),
                Il2CppTypeName(obj),
                PathOf(behaviour.transform),
                behaviour.isActiveAndEnabled,
                context));
        }

        var active = views.Where(v => v.active).ToList();
        return new
        {
            totalViews = views.Count,
            activeViews = active.Count,
            // What is open: each active context type once, with how many views show it
            activeContexts = active
                .GroupBy(v => v.context)
                .OrderBy(g => g.Key)
                .Select(g => new { context = g.Key, views = g.Count() })
                .ToList(),
            // With ?context=<part of a type name>: those views in detail, active or not
            matching = string.IsNullOrEmpty(contextFilter)
                ? null
                : views.Where(v => v.context.Contains(contextFilter, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(v => v.context)
                    .Select(g => new
                    {
                        context = g.Key,
                        // Each view's own fields: list items (quests, opponents) differ from one view to the next
                        views = g.Select(v => new
                        {
                            v.view,
                            v.path,
                            v.active,
                            fields = v.contextObject is { } c ? Fields(c) : null
                        }).Take(30).ToList()
                    })
                    .Take(20)
                    .ToList()
        };
#else
        throw new InvalidOperationException("this plugin was built without Raid's interop assemblies");
#endif
    }

    private static string Il2CppTypeName(object proxy) => RealTypeName(proxy);

    /// <summary>The context's own fields and properties with a short value each, for finding what to drive.</summary>
    private static Dictionary<string, string> Fields(object context)
    {
        var result = new Dictionary<string, string>();
        object real;
        try
        {
            real = AsRealType(context);
        }
        catch (Exception ex)
        {
            return new Dictionary<string, string> { ["(cast)"] = ex.GetBaseException().Message };
        }

        const System.Reflection.BindingFlags declared = System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.DeclaredOnly;
        for (var type = real.GetType(); type != null && type.Name != "Object" && result.Count < 80; type = type.BaseType)
        {
            foreach (var property in type.GetProperties(declared))
            {
                if (property.GetIndexParameters().Length > 0 || result.ContainsKey(property.Name))
                {
                    continue;
                }

                result[property.Name] = Short(() => property.GetValue(real));
            }

            foreach (var method in type.GetMethods(declared).Where(m => m.GetParameters().Length == 0 && !m.IsSpecialName))
            {
                result.TryAdd($"{method.Name}()", "method");
            }
        }

        return result;
    }

    private static string Short(Func<object?> read)
    {
        try
        {
            var value = read();
            if (value == null)
            {
                return "null";
            }

            // MVVM properties (BoolProperty, IntProperty, StringProperty, ...) hold their value in Value
            var valueProperty = value.GetType().GetProperty("Value");
            if (valueProperty != null && valueProperty.GetIndexParameters().Length == 0)
            {
                var inner = valueProperty.GetValue(value);
                return $"{RealTypeName(value)} = {inner}";
            }

            if (value is string or ValueType)
            {
                return value.ToString() ?? "";
            }

            var count = value.GetType().GetProperty("Count")?.GetValue(value);
            return count != null ? $"{RealTypeName(value)} (Count {count})" : RealTypeName(value);
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetBaseException().Message})";
        }
    }

#if RAID_INTEROP
    private static string PathOf(UnityInterop::UnityEngine.Transform transform)
    {
        var parts = new List<string>();
        for (var t = transform; t != null && parts.Count < 8; t = t.parent)
        {
            parts.Add(t.name);
        }

        parts.Reverse();
        return string.Join("/", parts);
    }
#endif
}
