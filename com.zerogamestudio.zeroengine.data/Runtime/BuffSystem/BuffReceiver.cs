using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.BuffSystem.Runtime;
using ZeroEngine.StatSystem;

namespace ZeroEngine.BuffSystem
{
    /// <summary>
    /// Buff 事件参数 (v1.2.0+)
    /// </summary>
    public struct BuffEventArgs
    {
        public BuffHandler Buff;
        public BuffEventType EventType;
        public int OldStacks;
        public int NewStacks;
        public int StackDelta => NewStacks - OldStacks;

        public BuffEventArgs(BuffHandler buff, BuffEventType eventType, int oldStacks, int newStacks)
        {
            Buff = buff;
            EventType = eventType;
            OldStacks = oldStacks;
            NewStacks = newStacks;
        }
    }

    /// <summary>
    /// 管理实体上的所有 Buff
    /// </summary>
    public class BuffReceiver : MonoBehaviour
    {
        [SerializeField] private StatController _statController;

        private Dictionary<string, BuffHandler> _activeBuffs = new Dictionary<string, BuffHandler>();
        private List<BuffHandler> _tickList = new List<BuffHandler>();
        private readonly BuffGrantRegistry<string, object> _grants = new BuffGrantRegistry<string, object>(StringComparer.Ordinal);
        private readonly Dictionary<string, BuffData> _definitions = new Dictionary<string, BuffData>(StringComparer.Ordinal);
        private bool _transitioning;

        /// <summary>
        /// 当前激活的 Buff 列表
        /// </summary>
        public IReadOnlyDictionary<string, BuffHandler> ActiveBuffs => _activeBuffs;

        /// <summary>
        /// 当前周期代次（随 <see cref="BuffBoundary.NewCycle"/> / <see cref="BuffBoundary.Restore"/> / <see cref="BuffBoundary.HardReset"/> 递增）。
        /// </summary>
        public int CycleGeneration => _grants.CycleGeneration;

        /// <summary>
        /// 当前持久租约代次（仅随 <see cref="BuffBoundary.HardReset"/> 递增）。
        /// </summary>
        public int PersistentGeneration => _grants.PersistentGeneration;

        /// <summary>
        /// 底层纯 C# 授权与生命周期注册表。
        /// </summary>
        public BuffGrantRegistry<string, object> Grants => _grants;

        // v1.2.0+ 事件系统
        /// <summary>
        /// 任意 Buff 状态变化时触发
        /// </summary>
        public event Action<BuffEventArgs> OnBuffChanged;

        /// <summary>
        /// 新 Buff 施加时触发
        /// </summary>
        public event Action<BuffHandler> OnBuffApplied;

        /// <summary>
        /// Buff 被移除时触发（包括过期）
        /// </summary>
        public event Action<BuffHandler, BuffEventType> OnBuffRemoved;

        /// <summary>
        /// 添加 Buff
        /// </summary>
        public BuffHandler AddBuff(BuffData data, int stacks = 1) =>
            AddBuff(data, stacks, BuffGrantDurationSpec.Default);

        /// <summary>
        /// 添加 Buff，并按指定时长覆写与合并策略原子结算到期时间（在发布 Applied/Changed 事件之前完成）。
        /// 任意参数/策略/溢出校验都在修改活跃集合与层数之前完成，失败不残留半状态。
        /// </summary>
        public BuffHandler AddBuff(BuffData data, int stacks, BuffGrantDurationSpec durationSpec)
        {
            if (data == null) return null;

            bool isNewBuff = !_activeBuffs.TryGetValue(data.BuffId, out var handler);
            float incoming = durationSpec.HasDurationOverride ? durationSpec.DurationOverride : data.Duration;

            if (!durationSpec.IsDefault)
            {
                if (!float.IsFinite(incoming) || incoming < 0f)
                {
                    throw new ArgumentOutOfRangeException(nameof(durationSpec), "Resolved incoming Buff duration must be finite and non-negative.");
                }
            }

            if (!isNewBuff && durationSpec.Policy != BuffDurationPolicy.Default)
            {
                if (!handler.HasFiniteDuration || incoming <= 0f)
                {
                    throw new InvalidOperationException("Explicit BuffDurationPolicy requires a finite positive Buff duration and incoming duration.");
                }

                // Validate merge arithmetic (including overflow) once before mutating stacks or modifiers.
                BuffClock.ResolveDuration(Math.Max(0f, handler.RemainingTime), incoming, hasExisting: true, durationSpec.Policy);
            }

            if (isNewBuff)
            {
                var created = new BuffHandler(data, _statController);
                if (!durationSpec.IsDefault)
                {
                    created.ApplyDurationPolicy(durationSpec, hasExisting: false, settledIncomingDuration: incoming);
                }

                created.AddStacksWithoutDurationRefresh(stacks);
                created.OnExpired += OnBuffExpiredInternal;
                _activeBuffs.Add(data.BuffId, created);

                OnBuffApplied?.Invoke(created);
                OnBuffChanged?.Invoke(new BuffEventArgs(created, BuffEventType.Applied, 0, created.CurrentStacks));
                return created;
            }

            int oldStacks = handler.CurrentStacks;
            bool durationUpdated = false;

            if (durationSpec.Policy == BuffDurationPolicy.Default)
            {
                if (durationSpec.HasDurationOverride)
                {
                    bool willRefreshDuration = data.StackMode == BuffStackMode.Refresh
                        || (handler.Data != null && handler.Data.RefreshOnAddStack);
                    if (willRefreshDuration || handler.HasFiniteDuration)
                    {
                        handler.SetBaseDurationOverride(incoming);
                    }
                }

                // 根据 StackMode 处理
                switch (data.StackMode)
                {
                    case BuffStackMode.Stack:
                        handler.AddStacks(stacks);
                        break;

                    case BuffStackMode.Refresh:
                        handler.RefreshDuration();
                        durationUpdated = true;
                        break;

                    case BuffStackMode.Replace:
                        handler.ClearModifiers();
                        handler.ResetStacks();
                        handler.AddStacks(stacks);
                        break;
                }
            }
            else
            {
                switch (data.StackMode)
                {
                    case BuffStackMode.Stack:
                        handler.AddStacksWithoutDurationRefresh(stacks);
                        break;

                    case BuffStackMode.Refresh:
                        break;

                    case BuffStackMode.Replace:
                        handler.ClearModifiers();
                        handler.ResetStacks();
                        handler.AddStacksWithoutDurationRefresh(stacks);
                        break;
                }

                durationUpdated = handler.ApplyDurationPolicy(durationSpec, hasExisting: true, settledIncomingDuration: incoming);
            }

            int newStacks = handler.CurrentStacks;

            // 触发事件
            if (durationSpec.Policy != BuffDurationPolicy.Default)
            {
                if (newStacks > oldStacks)
                {
                    OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Stacked, oldStacks, newStacks));
                }
                else if (newStacks < oldStacks)
                {
                    OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Unstacked, oldStacks, newStacks));
                }
                else if (durationUpdated)
                {
                    OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Refreshed, oldStacks, newStacks));
                }
            }
            else if (data.StackMode == BuffStackMode.Refresh)
            {
                OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Refreshed, oldStacks, newStacks));
            }
            else if (newStacks > oldStacks)
            {
                OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Stacked, oldStacks, newStacks));
            }
            else if (newStacks < oldStacks)
            {
                OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Unstacked, oldStacks, newStacks));
            }

            return handler;
        }

        /// <summary>
        /// 以来源租约方式施加 Buff。返回幂等 <see cref="IBuffGrantLease"/>（实现 <see cref="IDisposable"/>），
        /// 可直接交由装备、职业、天赋或 TCE 效果在卸载时 <see cref="IDisposable.Dispose"/>。
        /// </summary>
        public IBuffGrantLease AcquireBuff(
            BuffData data,
            string source,
            int stacks = 1,
            object installationKey = null,
            object grantor = null)
        {
            if (data == null || string.IsNullOrEmpty(data.BuffId)) return null;

            int clampedStacks = Mathf.Max(1, stacks);
            _definitions[data.BuffId] = data;

            var lease = _grants.Acquire(
                new BuffGrantRequest<string, object>(
                    data.BuffId,
                    source,
                    grantor,
                    data.LifecycleMode,
                    clampedStacks,
                    installationKey),
                out bool isNewGrant,
                OnGrantReleased);

            if (data.LifecycleMode == BuffLifecycleMode.ConsumableCharge)
            {
                var chargeState = _grants.GetOrCreateChargeState(data.BuffId);
                if (!chargeState.Initialized)
                {
                    int granted = chargeState.GrantOnce(source, clampedStacks, Mathf.Max(1, data.MaxStacks));
                    if (granted > 0) BindVisibleChargeHandler(data, granted);
                }
                else if (chargeState.Stacks.TotalStacks > 0 && !_activeBuffs.ContainsKey(data.BuffId))
                {
                    BindVisibleChargeHandler(data, chargeState.Stacks.TotalStacks);
                }

                return lease;
            }

            int desiredStacks = ComputeDesiredLiveStacks(data);
            if (!_activeBuffs.TryGetValue(data.BuffId, out var handler))
            {
                if (desiredStacks > 0) AddBuff(data, desiredStacks);
                return lease;
            }

            if (data.StackMode == BuffStackMode.Refresh)
            {
                if (isNewGrant)
                {
                    handler.RefreshDuration();
                    OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Refreshed, handler.CurrentStacks, handler.CurrentStacks));
                }

                SyncHandlerStacks(data, handler, desiredStacks);
                return lease;
            }

            SyncHandlerStacks(data, handler, desiredStacks);
            return lease;
        }

        /// <summary>
        /// 消耗指定 <see cref="BuffLifecycleMode.ConsumableCharge"/> Buff 的可用次数。
        /// 次数耗尽至 0 时会卸载可见 Handler，同时保留本周期已发放且耗尽的事实。
        /// </summary>
        public bool TryConsumeCharge(string buffId, int count = 1)
        {
            if (string.IsNullOrEmpty(buffId) || count <= 0) return false;
            if (!_grants.TryGetChargeState(buffId, out var state) || !state.Initialized || state.Stacks.TotalStacks < count)
                return false;

            int removed = state.Stacks.RemoveStacks(null, count);
            if (removed <= 0) return false;

            if (_activeBuffs.TryGetValue(buffId, out var handler))
            {
                int remaining = state.Stacks.TotalStacks;
                if (remaining <= 0) RemoveBuffCompletely(buffId);
                else if (handler.CurrentStacks > remaining) RemoveBuff(buffId, handler.CurrentStacks - remaining);
            }

            return true;
        }

        /// <summary>
        /// 捕获指定消耗次数 Buff 的当前快照（含已耗尽的 0 层状态）。
        /// </summary>
        public BuffChargeSnapshot CaptureCharge(string buffId)
        {
            if (string.IsNullOrEmpty(buffId)) return null;
            return _grants.TryGetChargeState(buffId, out var state) ? state.Capture() : null;
        }

        /// <summary>
        /// 恢复指定消耗次数 Buff 的快照状态；若当前仍有存活来源且剩余层数大于 0 则同步可见 Handler。
        /// </summary>
        public void RestoreCharge(BuffData data, BuffChargeSnapshot snapshot)
        {
            if (data == null || string.IsNullOrEmpty(data.BuffId) || snapshot == null) return;

            _definitions[data.BuffId] = data;
            _grants.RestoreChargeState(data.BuffId, snapshot);

            int remaining = _grants.TryGetChargeState(data.BuffId, out var state) ? state.Stacks.TotalStacks : 0;
            if (remaining > 0 && _grants.HasActiveOwners(data.BuffId))
            {
                if (_activeBuffs.TryGetValue(data.BuffId, out var existing))
                    SyncHandlerStacks(data, existing, remaining);
                else
                    BindVisibleChargeHandler(data, remaining);
            }
            else if (_activeBuffs.ContainsKey(data.BuffId))
            {
                RemoveBuffCompletely(data.BuffId);
            }
        }

        /// <summary>
        /// 统一生命周期边界转换：自动处理普通 Buff 清理、常驻 Buff 保留、双代次递增与消耗次数重填。
        /// </summary>
        public void Transition(
            BuffBoundary boundary,
            BuffRefillPolicy refillPolicy = BuffRefillPolicy.MaxRequestedStacks)
        {
            if (_transitioning) return;
            _transitioning = true;
            try
            {
                var plan = _grants.Transition(boundary, refillPolicy: refillPolicy);
                if (plan.ClearedAllState)
                {
                    _tickList.Clear();
                    _tickList.AddRange(_activeBuffs.Values);
                    for (int i = 0; i < _tickList.Count; i++)
                    {
                        var handler = _tickList[i];
                        handler.OnExpired -= OnBuffExpiredInternal;
                        handler.ForceExpire();
                        RemoveBuffInternal(handler, BuffEventType.Removed);
                    }
                    _definitions.Clear();
                    return;
                }

                _tickList.Clear();
                _tickList.AddRange(_activeBuffs.Values);
                for (int i = 0; i < _tickList.Count; i++)
                {
                    var handler = _tickList[i];
                    if (handler.Data != null && handler.Data.LifecycleMode == BuffLifecycleMode.SourcePersistent)
                        continue;
                    handler.OnExpired -= OnBuffExpiredInternal;
                    handler.ForceExpire();
                    RemoveBuffInternal(handler, BuffEventType.Removed);
                }

                if (boundary != BuffBoundary.NewCycle) return;

                var refills = _grants.CollectRefillTargets(liveOnly: true, policy: refillPolicy);
                for (int i = 0; i < refills.Count; i++)
                {
                    var target = refills[i];
                    if (!_definitions.TryGetValue(target.BuffKey, out var def)
                        || def == null
                        || def.LifecycleMode != BuffLifecycleMode.ConsumableCharge)
                    {
                        continue;
                    }

                    var state = _grants.ReplaceChargeState(target.BuffKey);
                    int granted = state.GrantOnce(target.PrimarySource, target.RequestedStacks, Mathf.Max(1, def.MaxStacks));
                    if (granted > 0) BindVisibleChargeHandler(def, granted);
                }
            }
            finally
            {
                _transitioning = false;
            }
        }

        private void OnGrantReleased(BuffGrantReleaseResult<string, object> result)
        {
            if (!_activeBuffs.TryGetValue(result.BuffKey, out var handler)) return;

            if (result.Mode == BuffLifecycleMode.ConsumableCharge)
            {
                if (!result.AnyRemainingForBuff) RemoveBuffCompletely(result.BuffKey);
                return;
            }

            if (!result.AnyRemainingForBuff)
            {
                RemoveBuffCompletely(result.BuffKey);
                return;
            }

            int desired = ComputeDesiredLiveStacks(handler.Data);
            if (desired <= 0) RemoveBuffCompletely(result.BuffKey);
            else if (desired < handler.CurrentStacks) RemoveBuff(result.BuffKey, handler.CurrentStacks - desired);
        }

        private int ComputeDesiredLiveStacks(BuffData data)
        {
            var policy = data.StackMode == BuffStackMode.Stack
                ? BuffRefillPolicy.SumRequestedStacks
                : BuffRefillPolicy.MaxRequestedStacks;
            int liveRequested = _grants.GetLiveRequestedStacks(data.BuffId, policy);
            return Mathf.Min(Mathf.Max(1, data.MaxStacks), liveRequested);
        }

        private void BindVisibleChargeHandler(BuffData data, int stacks)
        {
            if (stacks <= 0) return;
            if (_activeBuffs.TryGetValue(data.BuffId, out var existing))
            {
                SyncHandlerStacks(data, existing, stacks);
                return;
            }

            var handler = new BuffHandler(data, _statController);
            handler.OnExpired += OnBuffExpiredInternal;
            _activeBuffs.Add(data.BuffId, handler);
            handler.AddStacks(stacks);
            OnBuffApplied?.Invoke(handler);
            OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Applied, 0, handler.CurrentStacks));
        }

        private void SyncHandlerStacks(BuffData data, BuffHandler handler, int desiredStacks)
        {
            int current = handler.CurrentStacks;
            if (desiredStacks == current) return;
            if (desiredStacks <= 0)
            {
                RemoveBuffCompletely(data.BuffId);
                return;
            }

            if (desiredStacks > current)
            {
                handler.AddStacks(desiredStacks - current);
                if (handler.CurrentStacks > current)
                    OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Stacked, current, handler.CurrentStacks));
            }
            else
            {
                RemoveBuff(data.BuffId, current - desiredStacks);
            }
        }

        /// <summary>
        /// 移除 Buff 层数
        /// </summary>
        public void RemoveBuff(string buffId, int stacks = 1)
        {
            if (_activeBuffs.TryGetValue(buffId, out var handler))
            {
                int oldStacks = handler.CurrentStacks;
                handler.RemoveStacks(stacks);
                int newStacks = handler.CurrentStacks;

                if (handler.IsExpired)
                {
                    RemoveBuffInternal(handler, BuffEventType.Removed);
                }
                else if (newStacks < oldStacks)
                {
                    OnBuffChanged?.Invoke(new BuffEventArgs(handler, BuffEventType.Unstacked, oldStacks, newStacks));
                }
            }
        }

        /// <summary>
        /// 移除所有 Buff 层数
        /// </summary>
        public void RemoveBuffCompletely(string buffId)
        {
            if (_activeBuffs.TryGetValue(buffId, out var handler))
            {
                int oldStacks = handler.CurrentStacks;
                handler.ForceExpire();
                RemoveBuffInternal(handler, BuffEventType.Removed);
            }
        }

        /// <summary>
        /// 移除所有 Buff
        /// </summary>
        public void RemoveAllBuffs()
        {
            _tickList.Clear();
            _tickList.AddRange(_activeBuffs.Values);

            foreach (var handler in _tickList)
            {
                handler.ForceExpire();
                RemoveBuffInternal(handler, BuffEventType.Removed);
            }
        }

        /// <summary>
        /// 检查是否拥有指定 Buff
        /// </summary>
        public bool HasBuff(string buffId) => _activeBuffs.ContainsKey(buffId);

        /// <summary>
        /// 获取指定 Buff
        /// </summary>
        public BuffHandler GetBuff(string buffId)
        {
            _activeBuffs.TryGetValue(buffId, out var handler);
            return handler;
        }

        /// <summary>
        /// 获取指定 Buff 的层数
        /// </summary>
        public int GetBuffStacks(string buffId)
        {
            if (_activeBuffs.TryGetValue(buffId, out var handler))
            {
                return handler.CurrentStacks;
            }
            return 0;
        }

        private void Update()
        {
            if (_activeBuffs.Count == 0) return;

            _tickList.Clear();
            _tickList.AddRange(_activeBuffs.Values);

            for (int i = 0; i < _tickList.Count; i++)
            {
                _tickList[i].Tick(Time.deltaTime);
            }
        }

        private void OnBuffExpiredInternal(BuffHandler handler)
        {
            RemoveBuffInternal(handler, BuffEventType.Expired);
        }

        private void RemoveBuffInternal(BuffHandler handler, BuffEventType reason)
        {
            if (_activeBuffs.ContainsKey(handler.Data.BuffId))
            {
                _activeBuffs.Remove(handler.Data.BuffId);
            }
            handler.OnExpired -= OnBuffExpiredInternal;

            OnBuffRemoved?.Invoke(handler, reason);
            OnBuffChanged?.Invoke(new BuffEventArgs(handler, reason, handler.CurrentStacks, 0));
        }

        private void Awake()
        {
            if (_statController == null) _statController = GetComponent<StatController>();
        }
    }
}
