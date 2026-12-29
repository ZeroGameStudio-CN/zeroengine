using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ZeroEngine.Console.Unity
{
    /// <summary>
    /// Converts Unity structs and arbitrary command result payloads into cycle-safe, plain JSON-serializable
    /// primitives, dictionaries, and arrays for external CLI tools and AI agents.
    /// </summary>
    public static class ConsoleDataProjection
    {
        private const int MaxDepth = 8;
        private const int MaxCollectionItems = 256;

        public static object ToSerializable(object value) => ToSerializable(value, out _);

        public static object ToSerializable(object value, out bool truncated)
        {
            truncated = false;
            if (value == null)
            {
                return null;
            }

            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            return Project(value, 0, visited, ref truncated);
        }

        private static object Project(object value, int depth, HashSet<object> visited, ref bool truncated)
        {
            if (value == null) return null;
            if (depth > MaxDepth)
            {
                truncated = true;
                return value.ToString();
            }

            switch (value)
            {
                case string s:
                    return s;
                case bool b:
                    return b;
                case byte or sbyte or short or ushort or int or uint or long or ulong or decimal:
                    return value;
                case float f:
                    return float.IsNaN(f) || float.IsInfinity(f) ? f.ToString(System.Globalization.CultureInfo.InvariantCulture) : (object)f;
                case double d:
                    return double.IsNaN(d) || double.IsInfinity(d) ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : (object)d;
                case char c:
                    return c.ToString();
                case Enum e:
                    return e.ToString();
                case DateTime dt:
                    return dt.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                case DateTimeOffset dto:
                    return dto.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                case TimeSpan ts:
                    return ts.TotalSeconds;
                case Guid g:
                    return g.ToString();
                case Vector2 v2:
                    return new Dictionary<string, object>(2) { ["x"] = SafeFloat(v2.x), ["y"] = SafeFloat(v2.y) };
                case Vector3 v3:
                    return new Dictionary<string, object>(3) { ["x"] = SafeFloat(v3.x), ["y"] = SafeFloat(v3.y), ["z"] = SafeFloat(v3.z) };
                case Vector4 v4:
                    return new Dictionary<string, object>(4) { ["x"] = SafeFloat(v4.x), ["y"] = SafeFloat(v4.y), ["z"] = SafeFloat(v4.z), ["w"] = SafeFloat(v4.w) };
                case Vector2Int v2i:
                    return new Dictionary<string, object>(2) { ["x"] = v2i.x, ["y"] = v2i.y };
                case Vector3Int v3i:
                    return new Dictionary<string, object>(3) { ["x"] = v3i.x, ["y"] = v3i.y, ["z"] = v3i.z };
                case Quaternion q:
                    return new Dictionary<string, object>(4) { ["x"] = SafeFloat(q.x), ["y"] = SafeFloat(q.y), ["z"] = SafeFloat(q.z), ["w"] = SafeFloat(q.w) };
                case Color color:
                    return new Dictionary<string, object>(4) { ["r"] = SafeFloat(color.r), ["g"] = SafeFloat(color.g), ["b"] = SafeFloat(color.b), ["a"] = SafeFloat(color.a) };
                case Color32 c32:
                    return new Dictionary<string, object>(4) { ["r"] = c32.r, ["g"] = c32.g, ["b"] = c32.b, ["a"] = c32.a };
                case Rect rect:
                    return new Dictionary<string, object>(4) { ["x"] = SafeFloat(rect.x), ["y"] = SafeFloat(rect.y), ["width"] = SafeFloat(rect.width), ["height"] = SafeFloat(rect.height) };
                case Bounds bounds:
                    return new Dictionary<string, object>(2)
                    {
                        ["center"] = Project(bounds.center, depth + 1, visited, ref truncated),
                        ["size"] = Project(bounds.size, depth + 1, visited, ref truncated)
                    };
                case UnityEngine.Object unityObject:
                    return unityObject == null
                        ? null
                        : new Dictionary<string, object>(2)
                        {
                            ["type"] = unityObject.GetType().Name,
                            ["name"] = unityObject.name
                        };
            }

            var type = value.GetType();
            if (!type.IsValueType && !visited.Add(value))
            {
                return "<cycle:" + type.Name + ">";
            }

            try
            {
                if (value is IDictionary dictionary)
                {
                    var map = new Dictionary<string, object>();
                    int count = 0;
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        if (count++ >= MaxCollectionItems) { truncated = true; break; }
                        var key = entry.Key?.ToString() ?? string.Empty;
                        map[key] = Project(entry.Value, depth + 1, visited, ref truncated);
                    }

                    return map;
                }

                if (value is IEnumerable enumerable)
                {
                    var list = new List<object>();
                    int count = 0;
                    foreach (var item in enumerable)
                    {
                        if (count++ >= MaxCollectionItems) { truncated = true; break; }
                        list.Add(Project(item, depth + 1, visited, ref truncated));
                    }

                    return list;
                }

                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public);
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    if (field.IsStatic || field.IsNotSerialized) continue;
                    result[field.Name] = Project(field.GetValue(value), depth + 1, visited, ref truncated);
                }

                var props = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                for (int i = 0; i < props.Length; i++)
                {
                    var prop = props[i];
                    if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
                    if (result.ContainsKey(prop.Name)) continue;
                    try
                    {
                        result[prop.Name] = Project(prop.GetValue(value, null), depth + 1, visited, ref truncated);
                    }
                    catch (Exception)
                    {
                        // Skip computed properties that throw during diagnostic projection.
                    }
                }

                return result.Count > 0 ? (object)result : value.ToString();
            }
            finally
            {
                if (!type.IsValueType)
                {
                    visited.Remove(value);
                }
            }
        }

        private static object SafeFloat(float value)
            => float.IsNaN(value) || float.IsInfinity(value)
                ? value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : (object)value;

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }
}
