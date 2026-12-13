using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>Opt-in scalar fields for project-owned event schemas. Never sends raw object graphs.</summary>
    public sealed class AnalyticsField
    {
        private enum FieldKind { Category, Number, Flag, OpaqueId }
        private readonly FieldKind kind;
        private readonly HashSet<string> allowed;
        public string Name { get; }
        public string Unit { get; }

        private AnalyticsField(string name, FieldKind kind, string unit = null, string[] values = null)
        {
            if (!IsKey(name) || Reserved.Contains(name))
                throw new ArgumentException("Expected a non-reserved analytics field.", nameof(name));
            Name = name;
            Unit = unit;
            this.kind = kind;
            if (kind == FieldKind.Number && !IsKey(unit))
                throw new ArgumentException("Numeric fields require an explicit unit.", nameof(unit));
            if (kind == FieldKind.Category)
            {
                if (values == null || values.Length == 0 || values.Length > 64)
                    throw new ArgumentException("Expected 1 to 64 category codes.", nameof(values));
                allowed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var value in values)
                    if (!IsKey(value) || value.Length > 48 || !allowed.Add(value))
                        throw new ArgumentException("Expected distinct category codes.", nameof(values));
            }
        }

        private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
        {
            "schema_version", "run_id", "run_start_version", "app_version", "event_id", "event_time",
            "session_id", "user_id", "device_id", "account_id", "session_event_sequence", "is_editor",
            "is_debug_run", "is_modded", "is_cheat_run", "email", "phone", "token", "password", "ip"
        };

        internal static bool IsKey(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64 || value[0] < 'a' || value[0] > 'z')
                return false;
            foreach (char c in value)
                if ((c < 'a' || c > 'z') && (c < '0' || c > '9') && c != '_')
                    return false;
            return true;
        }

        public static AnalyticsField Category(string name, params string[] codes) =>
            new(name, FieldKind.Category, values: codes);
        public static AnalyticsField Number(string name, string unit) => new(name, FieldKind.Number, unit);
        public static AnalyticsField Flag(string name) => new(name, FieldKind.Flag);

        /// <summary>Random non-personal attempt identifier, never an account or device key.</summary>
        public static AnalyticsField AttemptId(string name)
        {
            if (name == null || !name.EndsWith("_id", StringComparison.Ordinal))
                throw new ArgumentException("An attempt key must end in _id.", nameof(name));
            return new AnalyticsField(name, FieldKind.OpaqueId);
        }

        internal bool Accepts(object value) => kind switch
        {
            FieldKind.Category => value is string code && allowed.Contains(code),
            FieldKind.OpaqueId => value is string id && AnalyticsEventOptions.IsValidEventId(id),
            FieldKind.Flag => value is bool,
            FieldKind.Number => value is byte or sbyte or short or ushort or int or uint or long
                || value is float f && !float.IsInfinity(f) && !float.IsNaN(f)
                || value is double d && !double.IsInfinity(d) && !double.IsNaN(d),
            _ => false
        };
    }

    /// <summary>Declare once. No implicit tracking, provider, consent change or SDK initialization.</summary>
    public sealed class AnalyticsEventSchema
    {
        private readonly AnalyticsField[] fields;
        public string EventName { get; }
        public int Version { get; }
        public bool InRun { get; }

        public AnalyticsEventSchema(string eventName, int version, bool inRun, params AnalyticsField[] fields)
        {
            if (!AnalyticsField.IsKey(eventName)) throw new ArgumentException("Invalid event name.", nameof(eventName));
            if (version < 1 || version > 9999) throw new ArgumentOutOfRangeException(nameof(version));
            if (fields == null || fields.Length > 32) throw new ArgumentException("Expected 0 to 32 fields.", nameof(fields));
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in fields)
                if (field == null || !names.Add(field.Name))
                    throw new ArgumentException("Fields must be non-null and unique.", nameof(fields));
            EventName = eventName;
            Version = version;
            InRun = inRun;
            this.fields = (AnalyticsField[])fields.Clone();
        }

        /// <summary>Validate the complete observation before copying it. No storage or network access.</summary>
        public bool TryPrepare(IReadOnlyDictionary<string, object> values, AnalyticsRunContext? run,
            out Dictionary<string, object> payload)
        {
            payload = null;
            if (values == null || values.Count != fields.Length || run.HasValue != InRun)
                return false;
            var copy = new Dictionary<string, object>(fields.Length + 3, StringComparer.Ordinal);
            foreach (var pair in values)
                if (pair.Key == null || !copy.TryAdd(pair.Key, pair.Value)) return false;
            foreach (var field in fields)
                if (!copy.TryGetValue(field.Name, out object value) || !field.Accepts(value)) return false;
            copy.Add("schema_version", Version);
            if (run.HasValue && !run.Value.TryApplyTo(copy)) return false;
            payload = copy;
            return true;
        }

        /// <summary>Retry with the same event id and timestamp. The caller owns the normal consent gate.</summary>
        public bool TryLog(IReadOnlyDictionary<string, object> values, AnalyticsEventOptions options,
            AnalyticsRunContext? run = null, bool isDebugRun = false, bool isModded = false)
        {
            if (Application.isEditor || !AnalyticsService.IsInitialized || AnalyticsBootstrap.IsAutomationIsolated
                || !AnalyticsEventOptions.IsValidEventId(options.EventId) || options.OccurredAtUnixMs <= 0
                || !TryPrepare(values, run, out var payload)) return false;
            payload["is_debug_run"] = isDebugRun;
            payload["is_modded"] = isModded;
            return AnalyticsService.TryLogEvent(EventName, payload, options);
        }
    }
}
