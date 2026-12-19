using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.StatSystem;
using ZeroEngine.BuffSystem.Runtime;

namespace ZeroEngine.BuffSystem
{
    /// <summary>
    /// Buff 运行时处理器，管理单个 Buff 实例的状态。
    /// 由 BuffReceiver 创建和管理，不应手动实例化。
    /// </summary>
    public class BuffHandler
    {
        /// <summary>
        /// Buff 的配置数据
        /// </summary>
        public BuffData Data { get; private set; }

        /// <summary>
        /// 当前层数
        /// </summary>
        public int CurrentStacks => _stacks.TotalStacks;

        /// <summary>
        /// 剩余持续时间（秒）
        /// </summary>
        public float RemainingTime { get; private set; }

        /// <summary>
        /// 当前生效的基础持续时间（若设置了实例覆写则取覆写值，否则取 BuffData.Duration）。
        /// </summary>
        public float EffectiveDuration => _durationOverride ?? (Data != null ? Data.Duration : 0f);

        /// <summary>
        /// 是否具有有限持续时间（兼容 2.7.0：原生有限 Buff 在 OverrideDuration(0) 后仍按有限倒计时在下一帧过期；
        /// 原生永久 Buff 在设置正数覆写时长后也进入有限倒计时）。
        /// </summary>
        public bool HasFiniteDuration =>
            (_durationOverride.HasValue && _durationOverride.Value > 0f)
            || (Data != null && Data.Duration > 0f);

        /// <summary>
        /// 当前生命周期累计已消耗时长加剩余时长，供倒计时展示与生命周期快照保持单调分母。
        /// </summary>
        public float TotalDuration => HasFiniteDuration ? _elapsedDuration + Math.Max(0f, RemainingTime) : 0f;

        /// <summary>
        /// 实例代数（由底层 BuffLifecycle 维护）。
        /// </summary>
        public int Generation => _lifecycle.Version;

        /// <summary>
        /// 持续时间变更修订号（仅在覆写、刷新、续期、替换或恢复改变到期时间时递增，普通倒计时不递增）。
        /// </summary>
        public int DurationRevision { get; private set; }

        /// <summary>
        /// Buff 是否已过期
        /// </summary>
        public bool IsExpired => _lifecycle.IsReleased;

        private readonly BuffStackState _stacks = new BuffStackState();
        private readonly BuffLifecycle _lifecycle = new BuffLifecycle();
        private float _tickTimer;
        private float _elapsedDuration;
        private IBuffStatTarget _targetStats;
        private float? _durationOverride;
        
        // Refactored: Track type with modifier to allow removal
        private struct AppliedModifier
        {
            public StatId StatId;
            public StatModifier Modifier;
        }
        private List<AppliedModifier> _appliedModifiers = new List<AppliedModifier>();

        /// <summary>
        /// Buff 过期时触发
        /// </summary>
        public event Action<BuffHandler> OnExpired;

        /// <summary>
        /// Buff Tick 时触发（用于周期性效果如 DOT/HOT）
        /// </summary>
        public event Action<BuffHandler> OnTick;

        /// <summary>
        /// 创建 Buff 处理器
        /// </summary>
        /// <param name="data">Buff 配置数据</param>
        /// <param name="targetStats">目标属性控制器（用于应用修饰器）</param>
        public BuffHandler(BuffData data, IBuffStatTarget targetStats)
        {
            Data = data;
            _targetStats = targetStats;
            RemainingTime = data.Duration;
        }

        /// <summary>
        /// 添加层数
        /// </summary>
        /// <param name="count">要添加的层数</param>
        public void AddStacks(int count) => AddStacksInternal(count, allowRefresh: true);

        internal void AddStacksWithoutDurationRefresh(int count) => AddStacksInternal(count, allowRefresh: false);

        private void AddStacksInternal(int count, bool allowRefresh)
        {
            if (IsExpired) return;

            var oldStacks = CurrentStacks;
            _stacks.SetSourceStackCount(string.Empty, Math.Min(unchecked(oldStacks + count), Data.MaxStacks));

            if (allowRefresh && Data.RefreshOnAddStack) RefreshDuration();

            UpdateStatModifiers(oldStacks, CurrentStacks);
        }

        /// <summary>
        /// 移除层数
        /// </summary>
        /// <param name="count">要移除的层数</param>
        public void RemoveStacks(int count)
        {
            if (IsExpired) return;

            var oldStacks = CurrentStacks;
            _stacks.SetSourceStackCount(string.Empty, unchecked(oldStacks - count));

            if (Data.RefreshOnRemoveStack) RefreshDuration();

            if (CurrentStacks <= 0)
            {
                Expire();
            }
            else
            {
                UpdateStatModifiers(oldStacks, CurrentStacks);
            }
        }

        /// <summary>
        /// 每帧更新，由 BuffReceiver 调用
        /// </summary>
        /// <param name="deltaTime">帧间隔时间</param>
        public void Tick(float deltaTime)
        {
            if (IsExpired) return;

            if (HasFiniteDuration)
            {
                if (deltaTime > 0f && float.IsFinite(deltaTime))
                {
                    float remainingBeforeTick = Math.Max(0f, RemainingTime);
                    _elapsedDuration += Math.Min(deltaTime, remainingBeforeTick);
                }

                RemainingTime = BuffClock.AdvanceDuration(RemainingTime, deltaTime);
                if (RemainingTime <= 0)
                {
                    HandleExpire();
                }
            }
            
            if (BuffClock.TryAdvanceTick(deltaTime, ref _tickTimer, Data.TickInterval))
            {
                OnTick?.Invoke(this);
            }
        }

        /// <summary>
        /// 按施放点覆盖本实例的持续时长，并立即刷新剩余时间。
        /// </summary>
        public void OverrideDuration(float duration)
        {
            float previousRemaining = RemainingTime;
            _durationOverride = duration;
            RemainingTime = duration;
            if (!previousRemaining.Equals(RemainingTime))
            {
                unchecked { DurationRevision++; }
            }
        }

        /// <summary>
        /// 仅更新基础覆写时长而不立刻改写当前剩余时间，供 Default 策略沿用宿主刷新规则时使用。
        /// </summary>
        internal void SetBaseDurationOverride(float duration)
        {
            if (!float.IsFinite(duration) || duration <= 0f)
                throw new ArgumentOutOfRangeException(nameof(duration), "Base duration override must be finite and positive.");
            _durationOverride = duration;
        }

        /// <summary>
        /// 对单倒计时 Buff 实例应用时长覆写与合并策略。
        /// 返回 true 表示本次调用实际改变了剩余时间或生效基础时长；
        /// <see cref="DurationRevision"/> 仅在剩余到期时间实际变化时递增。
        /// </summary>
        public bool ApplyDurationPolicy(
            BuffGrantDurationSpec spec,
            bool hasExisting,
            float? settledIncomingDuration = null)
        {
            if (IsExpired) return false;

            float incoming = settledIncomingDuration ?? (spec.HasDurationOverride ? spec.DurationOverride : (Data != null ? Data.Duration : 0f));
            if (!float.IsFinite(incoming) || incoming < 0f)
                throw new ArgumentOutOfRangeException(nameof(settledIncomingDuration), "Incoming duration must be finite and non-negative.");

            if (!hasExisting)
            {
                float? previousOverride = _durationOverride;
                if (spec.HasDurationOverride || settledIncomingDuration.HasValue)
                {
                    _durationOverride = incoming > 0f ? incoming : (float?)null;
                }

                float previousRemaining = RemainingTime;
                RemainingTime = incoming;
                _elapsedDuration = 0f;
                bool remainingChanged = !previousRemaining.Equals(RemainingTime);
                bool baseChanged = previousOverride != _durationOverride;
                if (remainingChanged) unchecked { DurationRevision++; }
                return remainingChanged || baseChanged;
            }

            if (spec.Policy == BuffDurationPolicy.Default)
            {
                if (spec.HasDurationOverride || settledIncomingDuration.HasValue)
                {
                    float? nextOverride = incoming > 0f ? incoming : (float?)null;
                    if (nextOverride.HasValue && !HasFiniteDuration)
                    {
                        return false;
                    }

                    if (_durationOverride != nextOverride)
                    {
                        _durationOverride = nextOverride;
                        return true;
                    }
                }
                return false;
            }

            if (!HasFiniteDuration || incoming <= 0f)
            {
                throw new InvalidOperationException("Explicit BuffDurationPolicy requires a finite positive Buff duration and incoming duration.");
            }

            float resolved = BuffClock.ResolveDuration(
                Math.Max(0f, RemainingTime),
                incoming,
                hasExisting: true,
                spec.Policy);

            bool remainingUpdated = !resolved.Equals(RemainingTime);
            bool baseUpdated = false;
            if (spec.Policy == BuffDurationPolicy.Replace && (spec.HasDurationOverride || settledIncomingDuration.HasValue))
            {
                float? nextOverride = incoming;
                if (_durationOverride != nextOverride)
                {
                    _durationOverride = nextOverride;
                    baseUpdated = true;
                }
            }

            if (remainingUpdated)
            {
                RemainingTime = resolved;
                unchecked { DurationRevision++; }
            }

            return remainingUpdated || baseUpdated;
        }

        /// <summary>
        /// 刷新持续时间 (v1.2.0+)
        /// </summary>
        public void RefreshDuration()
        {
            float next = EffectiveDuration;
            bool changed = !RemainingTime.Equals(next);
            RemainingTime = next;
            if (changed) unchecked { DurationRevision++; }
        }

        /// <summary>
        /// 重置层数为 0（但不过期，用于 Replace 模式）(v1.2.0+)
        /// </summary>
        public void ResetStacks()
        {
            if (IsExpired) return;
            UpdateStatModifiers(CurrentStacks, 0);
            _stacks.Clear();
        }

        /// <summary>
        /// 强制过期 (v1.2.0+)
        /// </summary>
        public void ForceExpire()
        {
            Expire();
        }

        /// <summary>
        /// 从存档数据恢复剩余时长和层数，不触发堆叠生命周期副作用。
        /// </summary>
        public void RestoreState(float remainingTime, int stacks)
        {
            if (IsExpired) return;

            if (stacks < 0)
            {
                Debug.LogWarning($"BuffHandler.RestoreState received negative stacks ({stacks}) for buff '{Data?.BuffId}'; clamping to 0.");
            }

            bool remainingChanged = !RemainingTime.Equals(remainingTime);
            RemainingTime = remainingTime;
            _elapsedDuration = 0f;
            if (remainingChanged) unchecked { DurationRevision++; }
            var oldStacks = CurrentStacks;
            _stacks.SetSourceStackCount(string.Empty, Mathf.Clamp(stacks, 0, Data.MaxStacks));
            UpdateStatModifiers(oldStacks, CurrentStacks);
        }

        private void HandleExpire()
        {
            if (Data.ExpireMode == BuffExpireMode.RemoveAllStacks)
            {
                Expire();
            }
            else if (Data.ExpireMode == BuffExpireMode.RemoveOneStack)
            {
                RemoveStacks(1);
                if (!IsExpired) RefreshDuration();
            }
        }

        private void Expire()
        {
            if (IsExpired) return;
            _lifecycle.Release();
            _stacks.Clear();
            
            ClearModifiers();
            
            OnExpired?.Invoke(this);
        }

        private void UpdateStatModifiers(int oldStacks, int newStacks)
        {
            if (_targetStats == null) return;
            if (Data.StatModifiers == null || Data.StatModifiers.Count == 0) return;

            int delta = newStacks - oldStacks;
            if (delta == 0) return;

            if (delta > 0)
            {
                // Add modifiers for each new stack
                for (int i = 0; i < delta; i++)
                {
                    foreach (var modConfig in Data.StatModifiers)
                    {
                        var mod = new StatModifier(modConfig.Value, modConfig.ModType, (int)modConfig.ModType, this);
                        var statId = ResolveStatId(modConfig);
                        _targetStats.AddModifier(statId, mod);
                        
                        _appliedModifiers.Add(new AppliedModifier 
                        { 
                            StatId = statId,
                            Modifier = mod 
                        });
                    }
                }
            }
            else
            {
                // Remove modifiers for each removed stack
                // We remove from the end to be efficient
                int removeStacks = -delta;
                int modifiersPerStack = Data.StatModifiers.Count;
                int totalToRemove = removeStacks * modifiersPerStack;
                
                for (int i = 0; i < totalToRemove; i++)
                {
                    if (_appliedModifiers.Count > 0)
                    {
                        var lastIndex = _appliedModifiers.Count - 1;
                        var entry = _appliedModifiers[lastIndex];
                        
                        _targetStats.RemoveModifier(entry.StatId, entry.Modifier);
                        _appliedModifiers.RemoveAt(lastIndex);
                    }
                }
            }
        }

        /// <summary>
        /// 清除所有已应用的属性修饰器
        /// </summary>
        public void ClearModifiers()
        {
            if (_targetStats == null) return;

            foreach (var entry in _appliedModifiers)
            {
                _targetStats.RemoveModifier(entry.StatId, entry.Modifier);
            }
            _appliedModifiers.Clear();
        }

        private static StatId ResolveStatId(BuffStatModifierConfig config)
        {
            if (!config.StatId.IsEmpty)
            {
                return config.StatId;
            }

            return config.StatType == StatType.None
                ? new StatId(string.Empty)
                : new StatId(config.StatType.ToString());
        }
    }
}
