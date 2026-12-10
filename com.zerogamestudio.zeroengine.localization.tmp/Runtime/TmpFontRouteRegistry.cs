using System;
using UnityEngine;

namespace ZeroEngine.Localization.Tmp
{
    public static class TmpFontRouteRegistry
    {
        private static object _owner;
        private static TmpFontLocaleConfig _current;

        public static event Action ConfigChanged;

        public static TmpFontLocaleConfig Current => _current;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            ResetState();
        }

        public static bool TryRegister(object owner, TmpFontLocaleConfig config)
        {
            if (owner == null || config == null)
            {
                return false;
            }

            if (_owner != null && !ReferenceEquals(_owner, owner))
            {
                return false;
            }

            bool changed = !ReferenceEquals(_owner, owner) || _current != config;
            _owner = owner;
            _current = config;
            if (changed)
            {
                ConfigChanged?.Invoke();
            }

            return true;
        }

        public static void Unregister(object owner)
        {
            if (owner == null || !ReferenceEquals(_owner, owner))
            {
                return;
            }

            _owner = null;
            _current = null;
            ConfigChanged?.Invoke();
        }

#if UNITY_INCLUDE_TESTS
        public static void ResetForTests()
        {
            ResetState();
        }
#endif

        private static void ResetState()
        {
            _owner = null;
            _current = null;
            ConfigChanged = null;
        }
    }
}
