using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.Leaderboards.Unity
{
    /// <summary>
    /// Tracks Unity main-thread affinity and coordinates deterministic main-thread cleanup of in-flight
    /// catalog requests on application exit, PlayMode exit, and Editor assembly reload (including when
    /// Domain Reload is disabled).
    /// </summary>
#if UNITY_EDITOR
    [InitializeOnLoad]
#endif
    public static class UnityCatalogMainThreadDispatcher
    {
        private static readonly object Gate = new();
        private static readonly HashSet<Action> TeardownCallbacks = new();

        private static int mainThreadId;
        private static SynchronizationContext mainContext;
        private static bool hooksRegistered;
        private static bool shuttingDown;

#if UNITY_EDITOR
        static UnityCatalogMainThreadDispatcher()
        {
            InitializeOnMainThreadInternal();
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            // Cleanly reset when Domain Reload is disabled in Enter Play Mode Options.
            InvokeAllTeardownCallbacks();
            lock (Gate)
            {
                shuttingDown = false;
            }
            InitializeOnMainThreadInternal();
        }

        public static void EnsureInitializedOnMainThread()
        {
            InitializeOnMainThreadInternal();
        }

        public static bool IsMainThread
        {
            get
            {
                int id;
                lock (Gate) id = mainThreadId;
                return id != 0 && Environment.CurrentManagedThreadId == id;
            }
        }

        public static bool IsShuttingDown
        {
            get { lock (Gate) return shuttingDown; }
        }

        public static bool TryPostToMainThread(Action action)
        {
            if (action == null) return false;
            if (IsMainThread)
            {
                action();
                return true;
            }
            SynchronizationContext ctx;
            lock (Gate) ctx = mainContext;
            if (ctx == null) return false;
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

        internal static bool RegisterTeardown(Action callback)
        {
            if (callback == null) return false;
            lock (Gate)
            {
                if (shuttingDown) return false;
                TeardownCallbacks.Add(callback);
                return true;
            }
        }

        internal static void UnregisterTeardown(Action callback)
        {
            if (callback == null) return;
            lock (Gate) TeardownCallbacks.Remove(callback);
        }

        private static void InitializeOnMainThreadInternal()
        {
            lock (Gate)
            {
                mainThreadId = Environment.CurrentManagedThreadId;
                var ctx = SynchronizationContext.Current;
                if (ctx != null)
                    mainContext = ctx;
                if (hooksRegistered) return;
                hooksRegistered = true;
            }

            Application.quitting -= HandleQuitting;
            Application.quitting += HandleQuitting;
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= HandleBeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += HandleBeforeAssemblyReload;
            EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
#endif
        }

        private static void HandleQuitting()
        {
            lock (Gate) shuttingDown = true;
            InvokeAllTeardownCallbacks();
        }

#if UNITY_EDITOR
        private static void HandleBeforeAssemblyReload()
        {
            lock (Gate) shuttingDown = true;
            InvokeAllTeardownCallbacks();
        }

        private static void HandlePlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
            {
                InvokeAllTeardownCallbacks();
            }
            else if (state == PlayModeStateChange.EnteredEditMode || state == PlayModeStateChange.EnteredPlayMode)
            {
                lock (Gate) shuttingDown = false;
                InitializeOnMainThreadInternal();
            }
        }
#endif

        private static void InvokeAllTeardownCallbacks()
        {
            Action[] snapshot;
            lock (Gate)
            {
                if (TeardownCallbacks.Count == 0) return;
                snapshot = new Action[TeardownCallbacks.Count];
                TeardownCallbacks.CopyTo(snapshot);
                TeardownCallbacks.Clear();
            }
            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i](); }
                catch (Exception) { }
            }
        }
    }
}
