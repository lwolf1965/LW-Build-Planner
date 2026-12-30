using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace ClientPlugin.Game;

/// <summary>
/// Member lookup that never throws AmbiguousMatchException. Game classes re-declare members with "new"
/// (FunctionalBlockComponent.Definition hides CubeBlockComponent.Definition), and Type.GetProperty(name)
/// throws for those. These helpers walk from the most derived type up and return the first match.
/// Member looks are cached per (type, name), misses too: the walk runs once per type, not per call (hub review of
/// PR #42: reading a big blueprint looked members up for every block).
/// </summary>
internal static class Reflect
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static PropertyInfo Property(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
            foreach (var p in t.GetProperties(Flags))
                if (p.Name == name && p.GetIndexParameters().Length == 0)
                    return p;
        return null;
    }

    public static FieldInfo Field(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var f = t.GetField(name, Flags);
            if (f != null) return f;
        }
        return null;
    }

    private static readonly ConcurrentDictionary<(Type, string), MemberInfo> Members = new();

    /// <summary>Property first, then field. Cached; null when the type has neither.</summary>
    public static MemberInfo Member(Type type, string name) =>
        type == null ? null : Members.GetOrAdd((type, name), key => (MemberInfo)Property(key.Item1, key.Item2) ?? Field(key.Item1, key.Item2));

    public static object Get(MemberInfo member, object target) => member switch
    {
        PropertyInfo p => p.GetValue(target),
        FieldInfo f => f.GetValue(target),
        _ => null,
    };
}
