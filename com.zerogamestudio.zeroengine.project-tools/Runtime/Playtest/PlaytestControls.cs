using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Playtest
{
    /// <summary>
    /// Descriptor for a registered semantic UI control (replaces private-field reflection in packaged playtest runners).
    /// </summary>
    public sealed class PlaytestControlHandle
    {
        public string ControlId { get; }
        public string Role { get; }
        private readonly Func<bool> isAvailable;
        private readonly Func<bool> tryInvoke;
        private readonly Func<string> readText;
        private readonly Func<string, bool> trySetText;
        private readonly Func<object> getTarget;

        public PlaytestControlHandle(
            string controlId,
            string role,
            Func<bool> isAvailable = null,
            Func<bool> tryInvoke = null,
            Func<string> readText = null,
            Func<string, bool> trySetText = null,
            Func<object> getTarget = null)
        {
            if (string.IsNullOrWhiteSpace(controlId))
                throw new ArgumentException("controlId is required.", nameof(controlId));

            ControlId = controlId.Trim();
            Role = string.IsNullOrWhiteSpace(role) ? "control" : role.Trim();
            this.isAvailable = isAvailable;
            this.tryInvoke = tryInvoke;
            this.readText = readText;
            this.trySetText = trySetText;
            this.getTarget = getTarget;
        }

        public bool IsAvailable
        {
            get
            {
                try { return isAvailable == null || isAvailable(); }
                catch { return false; }
            }
        }

        public bool TryInvoke()
        {
            if (tryInvoke == null || !IsAvailable) return false;
            try { return tryInvoke(); }
            catch { return false; }
        }

        public bool TryReadText(out string value)
        {
            value = null;
            if (readText == null || !IsAvailable) return false;
            try
            {
                value = readText();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool TrySetText(string value)
        {
            if (trySetText == null || !IsAvailable) return false;
            try { return trySetText(value ?? string.Empty); }
            catch { return false; }
        }

        public object GetTarget()
        {
            try { return getTarget?.Invoke(); }
            catch { return null; }
        }
    }

    /// <summary>
    /// Thread-safe semantic UI control registry for reflection-free Playtest interaction.
    /// Panels register controls by stable semantic ID (e.g., "ui.start.new_game") during OnEnable
    /// and dispose the returned token during OnDisable/OnDestroy.
    /// </summary>
    public static class PlaytestControls
    {
        private static readonly object Sync = new();
        private static readonly Dictionary<string, List<PlaytestControlHandle>> Registry = new(StringComparer.Ordinal);

        public static IDisposable Register(PlaytestControlHandle handle)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            lock (Sync)
            {
                if (!Registry.TryGetValue(handle.ControlId, out var list))
                {
                    list = new List<PlaytestControlHandle>();
                    Registry[handle.ControlId] = list;
                }
                list.Add(handle);
            }

            return new RegistrationToken(handle);
        }

        public static IDisposable RegisterAction(
            string controlId,
            Func<bool> isAvailable,
            Func<bool> tryInvoke,
            Func<object> getTarget = null,
            string role = "button")
        {
            return Register(new PlaytestControlHandle(
                controlId,
                role,
                isAvailable: isAvailable,
                tryInvoke: tryInvoke,
                getTarget: getTarget));
        }

        public static IDisposable RegisterTextInput(
            string controlId,
            Func<bool> isAvailable,
            Func<string> readText,
            Func<string, bool> trySetText,
            Func<object> getTarget = null,
            string role = "input")
        {
            return Register(new PlaytestControlHandle(
                controlId,
                role,
                isAvailable: isAvailable,
                readText: readText,
                trySetText: trySetText,
                getTarget: getTarget));
        }

        public static bool TryGet(string controlId, out PlaytestControlHandle handle)
        {
            handle = null;
            if (string.IsNullOrWhiteSpace(controlId)) return false;
            lock (Sync)
            {
                if (!Registry.TryGetValue(controlId.Trim(), out var list) || list.Count == 0)
                    return false;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i].IsAvailable)
                    {
                        handle = list[i];
                        return true;
                    }
                }
                handle = list[list.Count - 1];
                return true;
            }
        }

        public static bool IsAvailable(string controlId) =>
            TryGet(controlId, out var handle) && handle.IsAvailable;

        public static bool TryInvoke(string controlId) =>
            TryGet(controlId, out var handle) && handle.TryInvoke();

        public static bool TrySetText(string controlId, string value) =>
            TryGet(controlId, out var handle) && handle.TrySetText(value);

        public static bool TryReadText(string controlId, out string value)
        {
            value = null;
            return TryGet(controlId, out var handle) && handle.TryReadText(out value);
        }

        public static IReadOnlyList<string> ListRegisteredIds()
        {
            lock (Sync)
            {
                return Registry.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Registry.Clear();
            }
        }

        private static void Unregister(PlaytestControlHandle handle)
        {
            if (handle == null) return;
            lock (Sync)
            {
                if (!Registry.TryGetValue(handle.ControlId, out var list))
                    return;
                list.Remove(handle);
                if (list.Count == 0)
                    Registry.Remove(handle.ControlId);
            }
        }

        private sealed class RegistrationToken : IDisposable
        {
            private PlaytestControlHandle handle;
            public RegistrationToken(PlaytestControlHandle handle) => this.handle = handle;
            public void Dispose()
            {
                var h = handle;
                handle = null;
                if (h != null) Unregister(h);
            }
        }
    }
}
