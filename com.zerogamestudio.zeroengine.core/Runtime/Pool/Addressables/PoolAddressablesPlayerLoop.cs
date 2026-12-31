using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.Pool.Addressables
{
    /// <summary>Idempotent Unity <see cref="PlayerLoop"/> driver for <c>Update</c> flush ticks and <c>PostLateUpdate</c> reload barriers.</summary>
    internal static class PoolAddressablesPlayerLoop
    {
        private struct PoolUpdateLoop { }
        private struct PoolPostLateUpdateLoop { }

        private readonly struct PendingPostLateItem
        {
            public readonly int MinFrame;
            public readonly Action Callback;
            public readonly TaskCompletionSource<bool> Waiter;
            public PendingPostLateItem(int minFrame, Action callback, TaskCompletionSource<bool> waiter)
            { MinFrame = minFrame; Callback = callback; Waiter = waiter; }
        }

        private static readonly List<Action> UpdateTicks = new(8);
        private static readonly List<PendingPostLateItem> PostLateItems = new(16);
        private static List<PendingPostLateItem> _postLateReadyScratch = new(16);
        private static bool _installed, _quitting, _hooksRegistered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration() { _installed = false; _quitting = false; UpdateTicks.Clear(); CancelPendingPostLateWaiters(); EnsureQuitHooks(); }

        private static void EnsureQuitHooks()
        {
            if (_hooksRegistered) return;
            _hooksRegistered = true;
            Application.quitting -= HandleQuitting; Application.quitting += HandleQuitting;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged; EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
#endif
        }

        private static void HandleQuitting() { _quitting = true; CancelPendingPostLateWaiters(); }
#if UNITY_EDITOR
        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode) HandleQuitting();
            else if (state == PlayModeStateChange.EnteredEditMode) { _quitting = false; _installed = false; UpdateTicks.Clear(); CancelPendingPostLateWaiters(); }
        }
#endif

        internal static void SimulateQuittingForTests(bool quitting) { _quitting = quitting; if (quitting) CancelPendingPostLateWaiters(); }

        private static void CancelPendingPostLateWaiters()
        {
            if (PostLateItems.Count == 0) return;
            var snapshot = PostLateItems.ToArray(); PostLateItems.Clear();
            for (int i = 0; i < snapshot.Length; i++)
                if (snapshot[i].Waiter != null) { try { snapshot[i].Waiter.TrySetResult(false); } catch (Exception ex) { Debug.LogException(ex); } }
        }

        public static void EnsureInstalled()
        {
            if (_installed || !Application.isPlaying) return;
            EnsureQuitHooks();
            var root = PlayerLoop.GetCurrentPlayerLoop();
            if (root.subSystemList == null) return;
            InjectIntoPhase(ref root, typeof(Update), typeof(PoolUpdateLoop), OnUpdate, appendAtEnd: false);
            InjectIntoPhase(ref root, typeof(PostLateUpdate), typeof(PoolPostLateUpdateLoop), OnPostLateUpdate, appendAtEnd: true);
            PlayerLoop.SetPlayerLoop(root);
            _installed = true;
        }

        public static void RegisterUpdateTick(Action tick) { if (tick != null && Application.isPlaying) { EnsureInstalled(); if (!UpdateTicks.Contains(tick)) UpdateTicks.Add(tick); } }
        public static void UnregisterUpdateTick(Action tick) => UpdateTicks.Remove(tick);
        public static void SchedulePostLateUpdate(int minFrame, Action callback) { if (callback != null && Application.isPlaying) { EnsureInstalled(); PostLateItems.Add(new PendingPostLateItem(minFrame, callback, null)); } }

        public static Task<bool> WaitForPostLateUpdateAsync(int minFrame)
        {
            if (!Application.isPlaying || _quitting) return Task.FromResult(false);
            EnsureInstalled();
            var tcs = new TaskCompletionSource<bool>();
            PostLateItems.Add(new PendingPostLateItem(minFrame, null, tcs));
            return tcs.Task;
        }

        private static void OnUpdate()
        {
            for (int i = UpdateTicks.Count - 1; i >= 0; i--)
                if (i < UpdateTicks.Count) { try { UpdateTicks[i](); } catch (Exception ex) { Debug.LogException(ex); } }
        }

        private static void OnPostLateUpdate()
        {
            if (PostLateItems.Count == 0) return;
            int frame = Time.frameCount, write = 0;
            var ready = _postLateReadyScratch ?? new List<PendingPostLateItem>(16);
            _postLateReadyScratch = null;
            ready.Clear();
            try
            {
                for (int i = 0; i < PostLateItems.Count; i++)
                    if (frame >= PostLateItems[i].MinFrame) ready.Add(PostLateItems[i]); else PostLateItems[write++] = PostLateItems[i];
                if (write < PostLateItems.Count) PostLateItems.RemoveRange(write, PostLateItems.Count - write);
                for (int i = 0; i < ready.Count; i++)
                {
                    if (ready[i].Callback != null) { try { ready[i].Callback(); } catch (Exception ex) { Debug.LogException(ex); } }
                    if (ready[i].Waiter != null) { try { ready[i].Waiter.TrySetResult(!_quitting); } catch (Exception ex) { Debug.LogException(ex); } }
                }
            }
            finally { ready.Clear(); if (_postLateReadyScratch == null) _postLateReadyScratch = ready; }
        }

        private static void InjectIntoPhase(ref PlayerLoopSystem root, Type phaseType, Type markerType, PlayerLoopSystem.UpdateFunction callback, bool appendAtEnd)
        {
            var systems = root.subSystemList;
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i].type != phaseType) continue;
                var sub = systems[i].subSystemList ?? Array.Empty<PlayerLoopSystem>();
                var list = new List<PlayerLoopSystem>(sub.Length + 1);
                for (int j = 0; j < sub.Length; j++) if (sub[j].type != markerType) list.Add(sub[j]);
                var entry = new PlayerLoopSystem { type = markerType, updateDelegate = callback };
                if (appendAtEnd) list.Add(entry); else list.Insert(0, entry);
                systems[i].subSystemList = list.ToArray();
                return;
            }
        }
    }
}
