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

    /// <summary>
    /// Whether a battle is going on or its result screen is open (main thread): the battle HUD, or any of the game's
    /// BattleFinish dialogs. Chores that fight only start from outside a battle.
    /// </summary>
    public static bool InBattle() =>
        Active().Any(v => v.ContextType == "ECS.ViewModel.BattleHUDContext"
                          || v.ContextType.StartsWith("Client.ViewModel.Contextes.BattleFinishDialog.", StringComparison.Ordinal));

    /// <summary>The first open context whose class is <paramref name="fullTypeName"/>, or null.</summary>
    public static object? Find(List<OpenView> open, string fullTypeName) =>
        open.FirstOrDefault(v => v.ContextType == fullTypeName)?.Context;

    /// <summary>
    /// Opens a screen the way the game's own buttons and quest shortcuts do:
    /// <c>AppViewModel.Instance.Routing.Open(ViewKey, null)</c>. <paramref name="viewKey"/> is a
    /// <c>Client.ViewModel.DTO.ViewKey</c> name, such as "ArenaDialog". Some dialogs need their <c>State</c> to show
    /// anything (the Clan Boss list opens empty without one).
    /// </summary>
    public static void Open(string viewKey, object? state = null)
    {
        const System.Reflection.BindingFlags anyStatic = System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var appViewModelType = GameAccess.FindGameType("Client.ViewModel.AppViewModel")
            ?? throw new GameMemberMissingException("type Client.ViewModel.AppViewModel");
        var holder = (GameAccess.FindGameType("Client.App.SingleInstance`1")
                ?? throw new GameMemberMissingException("type Client.App.SingleInstance`1"))
            .MakeGenericType(appViewModelType);
        // Routing is a static property of AppViewModel in some builds and an instance one in others
        var routing = appViewModelType.GetProperty("Routing", anyStatic | System.Reflection.BindingFlags.FlattenHierarchy)?.GetValue(null);
        if (routing == null)
        {
            var instance = (holder.GetProperty("Instance", anyStatic) ?? holder.GetProperty("_instance", anyStatic))
                ?.GetValue(null) ?? throw new GameStateException("the game's AppViewModel is not there yet");
            routing = GetRequired(instance, "Routing");
        }

        var keyType = GameAccess.FindGameType("Client.ViewModel.DTO.ViewKey")
            ?? throw new GameMemberMissingException("type Client.ViewModel.DTO.ViewKey");
        Call(routing, "Open", Enum.Parse(keyType, viewKey), state);
    }

    /// <summary>The game's message box (errors such as "opponent already defeated", confirmations).</summary>
    public const string MessageBoxType = "Client.ViewModel.Contextes.Generic.MessageBox.MessageBoxContext";

    /// <summary>Reads a game message box, then presses its first button (or closes it); returns its text.</summary>
    public static string DismissMessageBox(object box)
    {
        var title = Value(box, "_titleText")?.ToString();
        var message = Value(box, "_mainMessage")?.ToString();
        var button = Items(Get(box, "_buttons")).FirstOrDefault();
        if (button != null)
        {
            Call(AsRealType(button), "OnClick");
        }
        else
        {
            Call(box, "Close");
        }

        return string.Join(": ", new[] { title, message }.Where(t => !string.IsNullOrWhiteSpace(t)));
    }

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
