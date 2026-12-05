using System.Collections;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace Raider.Plugin.Game;

/// <summary>
/// Reads and calls Raid's interop proxies by member name (see ADR 0004).
/// <para>
/// Interop proxies expose IL2CPP fields as properties, so <see cref="Get"/> treats both alike. Every miss throws
/// <see cref="GameMemberMissingException"/> naming the member, so a game update that renames something shows up as
/// a clear Chore failure rather than a crash.
/// </para>
/// </summary>
internal static class Il2CppReflection
{
    private const BindingFlags AnyDeclared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static Type? _il2CppActionType;
    private static MethodInfo? _convertDelegate;
    private static MethodInfo? _cast;

    /// <summary>Reads a property or field, looking through base types.</summary>
    public static object? Get(object target, string name)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            var property = type.GetProperty(name, AnyDeclared);
            if (property != null && property.GetIndexParameters().Length == 0)
            {
                return Unwrap(() => property.GetValue(target));
            }

            var field = type.GetField(name, AnyDeclared);
            if (field != null)
            {
                return field.GetValue(target);
            }
        }

        throw new GameMemberMissingException($"{target.GetType().FullName}.{name}");
    }

    /// <summary>Reads a member that must not be null.</summary>
    public static object GetRequired(object target, string name) =>
        Get(target, name) ?? throw new GameStateException($"{target.GetType().Name}.{name} is null");

    public static T GetValue<T>(object target, string name) => (T)Convert.ChangeType(Get(target, name), typeof(T))!;

    /// <summary>Calls a method, picking the overload whose parameter types accept the arguments.</summary>
    public static object? Call(object target, string name, params object?[] args)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            foreach (var method in type.GetMethods(AnyDeclared))
            {
                if (method.Name == name && Accepts(method.GetParameters(), args))
                {
                    var actual = WithEmptyNullables(method.GetParameters(), args);
                    return Unwrap(() => method.Invoke(target, actual));
                }
            }
        }

        throw new GameMemberMissingException($"{target.GetType().FullName}.{name}({args.Length} args)");
    }

    /// <summary>Creates an instance of a game type with the constructor that accepts the arguments.</summary>
    public static object New(Type type, params object?[] args)
    {
        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            var parameters = constructor.GetParameters();
            // Interop proxies also have a (IntPtr pointer) constructor that wraps an existing object
            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(IntPtr))
            {
                continue;
            }

            if (Accepts(parameters, args))
            {
                var actual = WithEmptyNullables(parameters, args);
                return Unwrap(() => constructor.Invoke(actual))!;
            }
        }

        throw new GameMemberMissingException($"{type.FullName}..ctor({args.Length} args)");
    }

    /// <summary>
    /// Enumerates an IL2CPP collection: lists by index, anything else (dictionaries, key collections) through its
    /// IL2CPP enumerator. Dictionary entries come back as KeyValuePair proxies with Key and Value.
    /// </summary>
    public static IEnumerable<object> Items(object? collection)
    {
        if (collection == null)
        {
            yield break;
        }

        if (collection is IEnumerable managed and not string)
        {
            foreach (var item in managed)
            {
                if (item != null)
                {
                    yield return item;
                }
            }

            yield break;
        }

        var type = collection.GetType();
        // A dictionary keyed by int also has get_Item(int), but that takes a key, not a position,
        // so only real lists may be walked by index
        var isDictionary = type.GetMethod("ContainsKey") != null;
        var indexer = isDictionary ? null : type.GetMethod("get_Item", new[] { typeof(int) });
        if (indexer != null && type.GetProperty("Count") is { } countProperty)
        {
            var count = Convert.ToInt32(countProperty.GetValue(collection));
            for (var i = 0; i < count; i++)
            {
                var item = Unwrap(() => indexer.Invoke(collection, new object[] { i }));
                if (item != null)
                {
                    yield return item;
                }
            }

            yield break;
        }

        var enumerator = Call(collection, "GetEnumerator")
            ?? throw new GameStateException($"{type.Name}.GetEnumerator() returned null");

        // An IEnumerable<T> proxy hands back an IEnumerator<T> proxy, which only declares Current: MoveNext is on
        // the non-generic IEnumerator, so walk that and cast each item back to T
        Type? itemType = null;
        if (enumerator.GetType().GetMethod("MoveNext") == null)
        {
            var enumeratorType = enumerator.GetType();
            itemType = enumeratorType.IsGenericType ? enumeratorType.GetGenericArguments()[0] : null;
            enumerator = CastTo(enumerator, Type.GetType("Il2CppSystem.Collections.IEnumerator, Il2Cppmscorlib", throwOnError: true)!);
        }

        while (Convert.ToBoolean(Call(enumerator, "MoveNext")))
        {
            var current = Get(enumerator, "Current");
            if (current != null)
            {
                yield return itemType != null && typeof(Il2CppObjectBase).IsAssignableFrom(itemType)
                    ? CastTo(current, itemType)
                    : current;
            }
        }
    }

    /// <summary>Wraps a managed callback as an Il2CppSystem.Action the game can call.</summary>
    public static object ToIl2CppAction(Action action)
    {
        if (_convertDelegate == null)
        {
            _il2CppActionType = Type.GetType("Il2CppSystem.Action, Il2Cppmscorlib", throwOnError: true)!;
            _convertDelegate = typeof(DelegateSupport).GetMethod(nameof(DelegateSupport.ConvertDelegate))!
                .MakeGenericMethod(_il2CppActionType);
        }

        return Unwrap(() => _convertDelegate.Invoke(null, new object[] { action }))
            ?? throw new GameStateException("Could not convert a callback to Il2CppSystem.Action");
    }

    /// <summary>Whether an Il2CppSystem.Nullable proxy holds a value.</summary>
    public static bool HasValue(object? nullable) =>
        nullable != null && Convert.ToBoolean(Get(nullable, "hasValue"));

    private static bool Accepts(ParameterInfo[] parameters, object?[] args)
    {
        if (parameters.Length != args.Length)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            var parameterType = parameters[i].ParameterType;
            if (args[i] == null ? parameterType.IsValueType : !parameterType.IsInstanceOfType(args[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The object's real IL2CPP class, "Namespace.Name" (nested classes as "Outer+Inner"), read from its native
    /// pointer: a proxy typed as an interface or base class does not show it.
    /// </summary>
    public static string RealTypeName(object proxy)
    {
        if (proxy is not Il2CppObjectBase obj || obj.Pointer == IntPtr.Zero)
        {
            return proxy.GetType().FullName ?? "?";
        }

        var klass = IL2CPP.il2cpp_object_get_class(obj.Pointer);
        var name = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(klass)) ?? "?";
        for (var outer = IL2CPP.il2cpp_class_get_declaring_type(klass); outer != IntPtr.Zero;
             outer = IL2CPP.il2cpp_class_get_declaring_type(outer))
        {
            klass = outer;
            name = $"{System.Runtime.InteropServices.Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(outer))}+{name}";
        }

        var ns = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_namespace(klass));
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    /// <summary>
    /// The value of an Il2CppSystem.Nullable field of a game object (an int, an enum, a bool, a long or a double),
    /// read from the object's memory; null when the field is empty, missing, or of another type. Interop's own
    /// getter for such a field hands back a copy whose value is garbage (seen live on build 11.95: enum and int
    /// values came back as large negative numbers, then as zero through the game's ToString), so the bytes are read
    /// where IL2CPP put them: a Nullable&lt;T&gt; is laid out as { bool hasValue; T value }, value aligned to its size.
    /// </summary>
    public static object? NullableField(object target, string field)
    {
        if (target is not Il2CppObjectBase obj || obj.Pointer == IntPtr.Zero)
        {
            return null;
        }

        var property = target.GetType().GetProperty(field);
        var type = property?.PropertyType;
        if (type == null || !type.IsGenericType || type.GetGenericTypeDefinition().FullName != "Il2CppSystem.Nullable`1")
        {
            return null;
        }

        var valueType = type.GetGenericArguments()[0];
        var underlying = valueType.IsEnum ? Enum.GetUnderlyingType(valueType) : valueType;
        var size = underlying == typeof(bool) || underlying == typeof(byte) || underlying == typeof(sbyte) ? 1
            : underlying == typeof(short) || underlying == typeof(ushort) ? 2
            : underlying == typeof(int) || underlying == typeof(uint) || underlying == typeof(float) ? 4
            : underlying == typeof(long) || underlying == typeof(ulong) || underlying == typeof(double) ? 8
            : 0;
        if (size == 0)
        {
            return null;
        }

        var klass = IL2CPP.il2cpp_object_get_class(obj.Pointer);
        var fieldInfo = IntPtr.Zero;
        for (var k = klass; k != IntPtr.Zero && fieldInfo == IntPtr.Zero; k = IL2CPP.il2cpp_class_get_parent(k))
        {
            fieldInfo = IL2CPP.il2cpp_class_get_field_from_name(k, field);
            if (fieldInfo == IntPtr.Zero)
            {
                fieldInfo = IL2CPP.il2cpp_class_get_field_from_name(k, $"<{field}>k__BackingField");
            }
        }

        if (fieldInfo == IntPtr.Zero)
        {
            return null;
        }

        var at = obj.Pointer + (int)IL2CPP.il2cpp_field_get_offset(fieldInfo);
        if (System.Runtime.InteropServices.Marshal.ReadByte(at) == 0)
        {
            return null;
        }

        var valueAt = at + size;
        object raw = size switch
        {
            1 => System.Runtime.InteropServices.Marshal.ReadByte(valueAt),
            2 => System.Runtime.InteropServices.Marshal.ReadInt16(valueAt),
            4 => System.Runtime.InteropServices.Marshal.ReadInt32(valueAt),
            _ => System.Runtime.InteropServices.Marshal.ReadInt64(valueAt)
        };
        if (valueType.IsEnum)
        {
            return Enum.ToObject(valueType, raw);
        }

        if (underlying == typeof(bool))
        {
            return Convert.ToByte(raw) != 0;
        }

        if (underlying == typeof(float))
        {
            return BitConverter.Int32BitsToSingle((int)raw);
        }

        return underlying == typeof(double) ? BitConverter.Int64BitsToDouble((long)raw) : Convert.ChangeType(raw, underlying);
    }

    /// <summary>The proxy cast to its real class's interop type, so that class's own members can be used.</summary>
    public static object AsRealType(object proxy)
    {
        var type = GameAccess.FindGameType(RealTypeName(proxy));
        if (type is { IsGenericTypeDefinition: true })
        {
            // A generic class (such as HeroesSquadContext<HeroSlotContext>) needs its type arguments to be cast to
            type = ClosedGenericType(proxy, type);
        }

        return type == null || type.IsInstanceOfType(proxy) ? proxy : CastTo(proxy, type);
    }

    /// <summary>
    /// The interop type for a generic object, built from its IL2CPP type name ("Ns.Name&lt;Ns.Arg&gt;", one level of
    /// arguments); null when an argument's type cannot be found.
    /// </summary>
    private static Type? ClosedGenericType(object proxy, Type definition)
    {
        if (proxy is not Il2CppObjectBase obj)
        {
            return null;
        }

        var klass = IL2CPP.il2cpp_object_get_class(obj.Pointer);
        var fullName = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(
            IL2CPP.il2cpp_type_get_name(IL2CPP.il2cpp_class_get_type(klass))) ?? "";
        var open = fullName.IndexOf('<');
        if (open < 0 || !fullName.EndsWith(">"))
        {
            return null;
        }

        var arguments = fullName[(open + 1)..^1].Split(',').Select(a => a.Trim()).ToList();
        if (arguments.Count != definition.GetGenericArguments().Length || arguments.Any(a => a.Contains('<')))
        {
            return null;
        }

        var types = arguments.Select(a => GameAccess.FindGameType(a.Replace('/', '+'))).ToList();
        return types.Any(t => t == null) ? null : definition.MakeGenericType(types.ToArray()!);
    }

    /// <summary>Views an interop proxy as another IL2CPP type it implements (Il2CppObjectBase.Cast).</summary>
    public static object CastTo(object proxy, Type type)
    {
        _cast ??= typeof(Il2CppObjectBase).GetMethod(nameof(Il2CppObjectBase.Cast))!;
        return Unwrap(() => _cast.MakeGenericMethod(type).Invoke(proxy, null))
            ?? throw new GameStateException($"Could not view {proxy.GetType().Name} as {type.Name}");
    }

    /// <summary>
    /// A null argument for an Il2CppSystem.Nullable parameter becomes an empty Nullable: interop unboxes the proxy it
    /// is given and cannot pass a null one.
    /// </summary>
    private static object?[] WithEmptyNullables(ParameterInfo[] parameters, object?[] args)
    {
        object?[]? copy = null;
        for (var i = 0; i < parameters.Length; i++)
        {
            if (args[i] == null && IsIl2CppNullable(parameters[i].ParameterType))
            {
                copy ??= (object?[])args.Clone();
                copy[i] = Activator.CreateInstance(parameters[i].ParameterType);
            }
        }

        return copy ?? args;
    }

    private static bool IsIl2CppNullable(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition().FullName == "Il2CppSystem.Nullable`1";

    /// <summary>Reflection wraps the game's own exceptions; surface the IL2CPP one.</summary>
    private static object? Unwrap(Func<object?> invoke)
    {
        try
        {
            return invoke();
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw new GameCallException(ex.InnerException.Message, ex.InnerException);
        }
    }
}

/// <summary>A member Raider expects on a game type is not there, most likely after a game update.</summary>
internal sealed class GameMemberMissingException : Exception
{
    public GameMemberMissingException(string member)
        : base($"Raid has no {member} (the game may have been updated)")
    {
    }
}

/// <summary>The game's state is not what Raider expects (for example, a model object is missing).</summary>
internal sealed class GameStateException : Exception
{
    public GameStateException(string message) : base(message)
    {
    }
}

/// <summary>The game's own code threw while Raider called it.</summary>
internal sealed class GameCallException : Exception
{
    public GameCallException(string message, Exception inner) : base(message, inner)
    {
    }
}
