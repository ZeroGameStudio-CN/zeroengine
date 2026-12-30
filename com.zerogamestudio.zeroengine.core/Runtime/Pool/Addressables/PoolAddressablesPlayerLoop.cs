using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace ZeroEngine.Pool.Addressables
{
    /// <summary>
    /// Idempotent Unity <see cref="PlayerLoop"/> driver providing <see cref="Update"/> flush ticks (before
    /// <see cref="PostLateUpdate"/>) and <see cref="PostLateUpdate"/> delivery-pin / reload-barrier callbacks
    /// with zero external async-framework dependency.
    /// </summary>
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
        private static readonly List<PendingPostLateItem> PostLateReadyScratch = new(16);
        private static bool _installed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            _installed = false;
            UpdateTicks.Clear();
            for (int i = 0; i < PostLateItems.Count; i++) PostLateItems[i].Waiter?.TrySetResult(false);
            PostLateItems.Clear();
            PostLateReadyScratch.Clear();
        }

        public static void EnsureInstalled()
        {
            if (_installed || !Application.isPlaying) return;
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

        public static Task WaitForPostLateUpdateAsync(int minFrame)
        {
            if (!Application.isPlaying) return Task.CompletedTask;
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
            var ready = PostLateReadyScratch;
            ready.Clear();
            for (int i = 0; i < PostLateItems.Count; i++)
            {
                var item = PostLateItems[i];
                if (frame >= item.MinFrame) ready.Add(item); else PostLateItems[write++] = item;
            }
            if (write < PostLateItems.Count) PostLateItems.RemoveRange(write, PostLateItems.Count - write);
            try
            {
                for (int i = 0; i < ready.Count; i++)
                {
                    if (ready[i].Callback != null) { try { ready[i].Callback(); } catch (Exception ex) { Debug.LogException(ex); } }
                    ready[i].Waiter?.TrySetResult(true);
                }
            }
            finally { ready.Clear(); }
        }

        private static void InjectIntoPhase(ref PlayerLoopSystem root, Type phaseType, Type markerType,
            PlayerLoopSystem.UpdateFunction callback, bool appendAtEnd)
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
