#if RAID_INTEROP
extern alias UnityInterop;
#endif
using Il2CppInterop.Runtime;
using static Raider.Plugin.Game.Il2CppReflection;

namespace Raider.Plugin.Game;

/// <summary>
/// The game's open screens, found through their views (see docs/arena-ui-findings.md). Every screen and dialog is
/// a <c>Client.MVVM.Base.View.BaseView</c> MonoBehaviour whose <c>Context</c> is its view model. Main thread only.
/// </summary>
internal static class Screens
{
    private const string BaseViewTypeName = "Client.MVVM.Base.View.BaseView";

    /// <summary>One active view: its context's real class name, and the context cast to that class.</summary>
    public sealed record OpenView(string ContextType, object Context, object View, string Path);

    /// <summary>Every active view that has a context.</summary>
    public static List<OpenView> Active()
    {
#if RAID_INTEROP
        var baseViewType = GameAccess.FindGameType(BaseViewTypeName)
            ?? throw new GameMemberMissingException($"type {BaseViewTypeName}");
        var result = new List<OpenView>();
        foreach (var obj in UnityInterop::UnityEngine.Object.FindObjectsOfType(Il2CppType.From(baseViewType)))
        {
            if (obj == null)
            {
                continue;
            }

            var behaviour = (UnityInterop::UnityEngine.Behaviour)CastTo(obj, typeof(UnityInterop::UnityEngine.Behaviour));
            if (!behaviour.isActiveAndEnabled)
            {
                continue;
            }

            var view = CastTo(obj, baseViewType);
            if (Get(view, "Context") is { } context)
            {
                result.Add(new OpenView(RealTypeName(context), AsRealType(context), view, PathOf(behaviour.transform)));
            }
        }

        return result;
#else
        throw new InvalidOperationException("this plugin was built without Raid's interop assemblies");
#endif
    }

    /// <summary>The first open context whose class is <paramref name="fullTypeName"/>, or null.</summary>
    public static object? Find(List<OpenView> open, string fullTypeName) =>
        open.FirstOrDefault(v => v.ContextType == fullTypeName)?.Context;

    /// <summary>The value an MVVM property (BoolProperty, IntProperty, StringProperty, ...) holds.</summary>
    public static object? Value(object context, string propertyName) =>
        Get(context, propertyName) is { } property ? Get(property, "Value") : null;

#if RAID_INTEROP
    internal static string PathOf(UnityInterop::UnityEngine.Transform transform)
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
