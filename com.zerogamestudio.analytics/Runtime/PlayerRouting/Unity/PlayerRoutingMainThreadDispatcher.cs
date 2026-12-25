using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Scripting;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.PlayerRouting.Unity
{
    /// <summary>
    /// Tracks Unity main-thread affinity, coordinates deterministic main-thread cleanup of
    /// in-flight HTTP requests on app exit / PlayMode exit / assembly reload (including when
    /// Domain Reload is disabled), and drives zero-GC active watchdog ticks.
    /// </summary>
    [Preserve]
#if UNITY_EDITOR
    [InitializeOnLoad]
#endif
    public static class PlayerRoutingMainThreadDispatcher
    {
        private static readonly object Gate = new object();
        private static readonly HashSet<Action> TeardownCallbacks = new HashSet<Action>();
        private static readonly List<Action<double>> ActiveWatchers = new List<Action<double>>();
        private static readonly List<Action<double>> TickBuffer = new List<Action<double>>();

        private static int _mainThreadId;
        private static SynchronizationContext _mainContext;
        private static bool _hooksRegistered;
        private static bool _shuttingDown;
        private static long _generation = 1;

#if UNITY_EDITOR
        static PlayerRoutingMainThreadDispatcher()
        {
            InitializeOnMainThreadInternal();
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            InvokeAllTeardownCallbacks();
            lock (Gate)
            {
                _shuttingDown = false;
                _generation++;
                ActiveWatchers.Clear();
            }

            InitializeOnMainThreadInternal();
        }

        public static void EnsureInitializedOnMainThread()
        {
            InitializeOnMainThreadInternal();
        }

        public static long Generation
        {
            get
            {
                lock (Gate)
                {
                    return _generation;
                }
            }
        }

        public static bool IsMainThread
        {
            get
            {
                int id;
                lock (Gate)
                {
                    id = _mainThreadId;
                }

                return id != 0 && Environment.CurrentManagedThreadId == id;
            }
        }

        public static bool IsShuttingDown
        {
            get
            {
                lock (Gate)
                {
                    return _shuttingDown;
                }
            }
        }

        public static bool TryPostToMainThread(Action action)
        {
            if (action == null)
            {
                return false;
            }

            if (IsMainThread)
            {
                action();
                return true;
            }

            SynchronizationContext ctx;
            lock (Gate)
            {
                ctx = _mainContext;
            }

            if (ctx == null)
            {
                return false;
            }

            try
            {
                ctx.Post(static state => ((Action)state)(), action);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool RegisterTeardown(Action callback)
        {
            if (callback == null)
            {
                return false;
            }

            lock (Gate)
            {
                if (_shuttingDown)
                {
                    return false;
                }

                TeardownCallbacks.Add(callback);
                return true;
            }
        }

        public static void UnregisterTeardown(Action callback)
        {
            if (callback == null)
            {
                return;
            }

            lock (Gate)
            {
                TeardownCallbacks.Remove(callback);
            }
        }

        internal static void RegisterWatchdogTick(Action<double> tick)
        {
            if (tick == null)
            {
                return;
            }

            lock (Gate)
            {
                if (!ActiveWatchers.Contains(tick))
                {
                    ActiveWatchers.Add(tick);
                }
            }
        }

        internal static void UnregisterWatchdogTick(Action<double> tick)
        {
            if (tick == null)
            {
                return;
            }

            lock (Gate)
            {
                ActiveWatchers.Remove(tick);
            }
        }

        internal static void TickActiveWatchers(double nowRealtimeSeconds)
        {
            TickBuffer.Clear();
            lock (Gate)
            {
                if (ActiveWatchers.Count == 0)
                {
                    return;
                }

                for (int i = 0; i < ActiveWatchers.Count; i++)
                {
                    TickBuffer.Add(ActiveWatchers[i]);
                }
            }

            for (int i = 0; i < TickBuffer.Count; i++)
            {
                try
                {
                    TickBuffer[i](nowRealtimeSeconds);
                }
                catch (Exception)
                {
                }
            }

            TickBuffer.Clear();
        }

        private static void InitializeOnMainThreadInternal()
        {
            lock (Gate)
            {
                _mainThreadId = Environment.CurrentManagedThreadId;
                SynchronizationContext ctx = SynchronizationContext.Current;
                if (ctx != null)
                {
                    _mainContext = ctx;
                }

                if (_hooksRegistered)
                {
                    return;
                }

                _hooksRegistered = true;
            }

            Application.quitting -= HandleQuitting;
            Application.quitting += HandleQuitting;
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= HandleBeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += HandleBeforeAssemblyReload;
            EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
            EditorApplication.update -= HandleEditorUpdate;
            EditorApplication.update += HandleEditorUpdate;
#endif
        }

        private static void HandleQuitting()
        {
            lock (Gate)
            {
                _shuttingDown = true;
                ActiveWatchers.Clear();
            }

            InvokeAllTeardownCallbacks();
        }

#if UNITY_EDITOR
        private static void HandleEditorUpdate()
        {
            if (!Application.isPlaying)
            {
                TickActiveWatchers(Time.realtimeSinceStartupAsDouble);
            }
        }

        private static void HandleBeforeAssemblyReload()
        {
            lock (Gate)
            {
                _shuttingDown = true;
                ActiveWatchers.Clear();
            }

            InvokeAllTeardownCallbacks();
        }

        private static void HandlePlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
            {
                lock (Gate)
                {
                    ActiveWatchers.Clear();
                }

                InvokeAllTeardownCallbacks();
            }
            else if (state == PlayModeStateChange.EnteredEditMode || state == PlayModeStateChange.EnteredPlayMode)
            {
                lock (Gate)
                {
                    _shuttingDown = false;
                    _generation++;
                }

                InitializeOnMainThreadInternal();
            }
        }
#endif

        private static void InvokeAllTeardownCallbacks()
        {
            Action[] snapshot;
            lock (Gate)
            {
                if (TeardownCallbacks.Count == 0)
                {
                    return;
                }

                snapshot = new Action[TeardownCallbacks.Count];
                TeardownCallbacks.CopyTo(snapshot);
                TeardownCallbacks.Clear();
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i]();
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
