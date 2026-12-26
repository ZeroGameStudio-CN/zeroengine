using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Combat
{
    /// <summary>
    /// 仇恨表 — 每个战斗单位持有一个实例
    /// 记录对该单位产生仇恨的所有来源及其仇恨值
    ///
    /// 设计原则：
    /// - 纯数据，不依赖 MonoBehaviour，可独立单元测试
    /// - 用 string SourceId 做 key，避免对象引用带来的 GC 和序列化问题
    /// - 支持嘲讽（硬设仇恨）、减仇（乘法）、死亡转移等高级机制
    /// </summary>
    public class ThreatTable
    {
        private readonly ThreatTable<string> _threats = new();
        private readonly List<KeyValuePair<string, float>> _sortBuffer = new();
        private bool _dirty = true;

        /// <summary>
        /// 当前仇恨来源数量
        /// </summary>
        public int Count => _threats.Count;
        /// <summary>
        /// 仇恨表是否为空
        /// </summary>
        public bool IsEmpty => _threats.Count == 0;

        /// <summary>
        /// 增加仇恨值（累加）
        /// </summary>
        /// <param name="sourceId">仇恨来源 ID</param>
        /// <param name="amount">仇恨增量（正值）</param>
        public void AddThreat(string sourceId, float amount)
        {
            if (!string.IsNullOrEmpty(sourceId) && _threats.TryAddThreat(sourceId, amount, 0f))
                _dirty = true;
        }

        /// <summary>
        /// 硬设仇恨值（嘲讽技能用 — 直接覆盖为指定值）
        /// </summary>
        public void SetThreat(string sourceId, float amount)
        {
            if (string.IsNullOrEmpty(sourceId) || !float.IsFinite(amount)) return;
            _threats.SetRawThreat(sourceId, Math.Max(0f, amount));
            _dirty = true;
        }

        /// <summary>
        /// 乘法修改仇恨（减仇/增仇技能用）
        /// 例如：MultiplyThreat("id", 0.5f) 将仇恨减半
        /// </summary>
        public void MultiplyThreat(string sourceId, float multiplier)
        {
            if (_threats.MultiplyRawThreat(sourceId, multiplier)) _dirty = true;
        }

        /// <summary>
        /// 对所有仇恨来源乘以系数（全体减仇/增仇）
        /// </summary>
        public void MultiplyAll(float multiplier)
        {
            if (IsEmpty) return;
            _threats.ScaleRawThreats(multiplier, 0f, inclusive: true);
            _dirty = true;
        }

        /// <summary>
        /// 获取指定来源的仇恨值
        /// </summary>
        public float GetThreat(string sourceId) => _threats.GetRawThreat(sourceId);

        /// <summary>
        /// 获取仇恨最高的来源 ID 和对应的仇恨值
        /// </summary>
        public string GetHighestThreatId() => GetHighestThreat().id;

        public (string id, float threat) GetHighestThreat() => _threats.GetHighestRawThreat();

        /// <summary>
        /// 获取按仇恨值降序排列的列表
        /// 复用内部缓冲区避免每帧 GC
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, float>> GetSorted()
        {
            if (_dirty)
            {
                _sortBuffer.Clear();
                _threats.CopyRawThreatsTo(_sortBuffer);
                _sortBuffer.Sort((a, b) => b.Value.CompareTo(a.Value));
                _dirty = false;
            }
            return _sortBuffer;
        }

        /// <summary>
        /// 获取前 N 个仇恨目标
        /// </summary>
        public void GetTopN(int n, List<string> result)
        {
            result.Clear();
            var sorted = GetSorted();
            int count = Math.Min(n, sorted.Count);
            for (int i = 0; i < count; i++)
                result.Add(sorted[i].Key);
        }

        /// <summary>
        /// 检查是否存在指定来源的仇恨
        /// </summary>
        public bool HasThreatFrom(string sourceId) => _threats.Contains(sourceId);

        /// <summary>
        /// 每 tick 调用：衰减所有仇恨并清理低值条目
        /// </summary>
        /// <param name="modifier">仇恨系数配置</param>
        public void Tick(ThreatModifier modifier)
        {
            if (IsEmpty) return;
            modifier ??= ThreatModifier.Default;
            _threats.ScaleRawThreats(modifier.DecayRate, modifier.PruneThreshold, inclusive: false);
            _dirty = true;
        }

        /// <summary>
        /// 死亡时仇恨转移：将自身仇恨表按比例转移到接收者
        /// 典型场景：坦克死亡后仇恨转移给副坦
        /// </summary>
        /// <param name="receiver">接收仇恨的单位的 ThreatTable</param>
        /// <param name="ratio">转移比例 (0-1)</param>
        public void TransferTo(ThreatTable receiver, float ratio)
        {
            if (receiver == null || ratio <= 0) return;
            if (_threats.TransferRawThreatsTo(receiver._threats, ratio)) receiver._dirty = true;
        }

        /// <summary>
        /// 移除指定来源的仇恨（来源死亡时调用）
        /// </summary>
        public void RemoveSource(string sourceId)
        {
            if (_threats.Remove(sourceId)) _dirty = true;
        }

        /// <summary>
        /// 清空仇恨表
        /// </summary>
        public void Clear()
        {
            _threats.Clear();
            _sortBuffer.Clear();
            _dirty = true;
        }

        /// <summary>
        /// 便捷方法：记录一次伤害行为产生的仇恨
        /// </summary>
        /// <param name="sourceId">攻击者 ID</param>
        /// <param name="damage">实际伤害值</param>
        /// <param name="isSkill">是否为技能</param>
        /// <param name="modifier">仇恨系数</param>
        public void RecordDamage(string sourceId, float damage, bool isSkill, ThreatModifier modifier)
        {
            modifier ??= ThreatModifier.Default;
            float threat = damage * modifier.DamageMul;
            if (isSkill) threat += damage * modifier.SkillBonusMul;
            AddThreat(sourceId, threat);
        }

        /// <summary>
        /// 便捷方法：记录一次治疗行为产生的仇恨
        /// 治疗仇恨均摊给调用方提供的敌方列表（由外部决定分摊逻辑）
        /// </summary>
        /// <param name="healerSourceId">治疗者 ID</param>
        /// <param name="healAmount">治疗量</param>
        /// <param name="modifier">仇恨系数</param>
        /// <returns>总仇恨量（由调用方分摊到各个敌方单位的 ThreatTable）</returns>
        public static float CalcHealThreat(float healAmount, ThreatModifier modifier)
        {
            modifier ??= ThreatModifier.Default;
            return healAmount * modifier.HealMul;
        }
    }

    public enum ThreatDecayMode
    {
        None,
        AbsolutePerSecond,
        PercentPerSecond
    }

    /// <summary>Threat decay and pruning on an owning combatant's gameplay clock.</summary>
    public readonly struct ThreatDecayPolicy
    {
        public ThreatDecayMode Mode { get; }
        public float Rate { get; }
        public float PruneThreshold { get; }

        public ThreatDecayPolicy(ThreatDecayMode mode, float rate, float pruneThreshold)
        {
            Mode = mode;
            Rate = rate;
            PruneThreshold = pruneThreshold;
        }

        internal float Evaluate(float value, float elapsed) => Mode switch
        {
            ThreatDecayMode.AbsolutePerSecond => value - Rate * elapsed,
            ThreatDecayMode.PercentPerSecond => value * Mathf.Pow(1f - Rate, elapsed),
            _ => value
        };
    }

    /// <summary>
    /// A threat table owned by one combatant. Time-based callers supply the owner's time and
    /// eligibility predicates. Predicates must not change the table during a query.
    /// </summary>
    public sealed class ThreatTable<TTarget>
    {
        private struct Entry
        {
            public float Value;
            public float LastTouched;
            public float TauntUntil;
            public float TauntPriority;
        }

        private static readonly IComparer<(TTarget Target, float Threat, bool IsTaunted, float TauntPriority)> RankedCandidateComparer =
            Comparer<(TTarget Target, float Threat, bool IsTaunted, float TauntPriority)>.Create((a, b) =>
            {
                int cmp = b.IsTaunted.CompareTo(a.IsTaunted);
                if (cmp != 0) return cmp;
                if (a.IsTaunted)
                {
                    cmp = b.TauntPriority.CompareTo(a.TauntPriority);
                    if (cmp != 0) return cmp;
                }
                return b.Threat.CompareTo(a.Threat);
            });

        private readonly Dictionary<TTarget, Entry> _entries = new();
        private readonly List<TTarget> _scratch = new();

        public int Count => _entries.Count;

        /// <summary>Add to the stored value and refresh its timestamp, as in legacy POB.</summary>
        public void AddThreat(TTarget target, float amount, float now) => TryAddThreat(target, amount, now);

        internal bool TryAddThreat(TTarget target, float amount, float now)
        {
            if (target is null || !IsFinitePositive(amount) || !float.IsFinite(now)) return false;
            _entries.TryGetValue(target, out var entry);
            float updated = entry.Value + amount;
            if (!float.IsFinite(updated)) return false;
            entry.Value = updated;
            entry.LastTouched = now;
            _entries[target] = entry;
            return true;
        }

        /// <summary>Inspect ordinary decayed threat without touching timestamps or pruning.</summary>
        public float PeekThreat(TTarget target, float now, in ThreatDecayPolicy policy)
        {
            if (target is null || !float.IsFinite(now) || !_entries.TryGetValue(target, out var entry)) return 0f;
            float value = policy.Evaluate(entry.Value, now - entry.LastTouched);
            return float.IsFinite(value) ? Mathf.Max(0f, value) : 0f;
        }

        /// <summary>
        /// Side-effect-free ranked candidate query preserving active taunt priority without mutating
        /// timestamps or pruning entries. Used by multi-target encounter schedulers to balance pressure.
        /// </summary>
        public int GetRankedCandidates(
            float now,
            in ThreatDecayPolicy policy,
            Func<TTarget, bool> isAvailable,
            Func<TTarget, bool> isTauntEligible,
            List<(TTarget Target, float Threat, bool IsTaunted, float TauntPriority)> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (!float.IsFinite(now) || _entries.Count == 0) return 0;

            int startCount = destination.Count;
            foreach (var pair in _entries)
            {
                var entry = pair.Value;
                bool isTaunted = entry.TauntUntil > now && isTauntEligible(pair.Key);
                float threat = policy.Evaluate(entry.Value, now - entry.LastTouched);
                if (!float.IsFinite(threat)) threat = 0f;
                if (!isTaunted && (threat <= policy.PruneThreshold || !isAvailable(pair.Key)))
                    continue;
                destination.Add((pair.Key, Mathf.Max(0f, threat), isTaunted, isTaunted ? entry.TauntPriority : 0f));
            }

            int added = destination.Count - startCount;
            if (added > 1) destination.Sort(startCount, added, RankedCandidateComparer);
            return added;
        }

        /// <summary>Refresh temporary priority while preserving ordinary threat.</summary>
        public bool ApplyTaunt(TTarget target, float priority, float duration, float now)
        {
            if (target is null || !IsFinitePositive(priority) || !IsFinitePositive(duration) || !float.IsFinite(now)) return false;
            float until = now + duration;
            if (float.IsNaN(until) || float.IsInfinity(until)) return false;
            if (!_entries.TryGetValue(target, out var entry)) entry.LastTouched = now;
            entry.TauntUntil = until;
            entry.TauntPriority = priority;
            _entries[target] = entry;
            return true;
        }

        public bool TryGetTauntTarget(float now, Func<TTarget, bool> isEligible, out TTarget target)
        {
            target = default;
            if (!float.IsFinite(now)) return false;
            _scratch.Clear();
            var choice = new HighestScoreTarget<TTarget>(float.NegativeInfinity);
            foreach (var pair in _entries)
            {
                var entry = pair.Value;
                if (entry.TauntUntil <= now) continue;
                if (!isEligible(pair.Key))
                {
                    _scratch.Add(pair.Key);
                    continue;
                }
                choice.Consider(pair.Key, entry.TauntPriority);
            }

            foreach (var invalidTarget in _scratch)
            {
                var entry = _entries[invalidTarget];
                entry.TauntUntil = 0f;
                _entries[invalidTarget] = entry;
            }
            _scratch.Clear();
            target = choice.Target;
            return choice.HasTarget;
        }

        /// <summary>Use a valid taunt first, otherwise the highest available ordinary threat.</summary>
        public bool TryGetTopThreat(float now, in ThreatDecayPolicy policy, Func<TTarget, bool> isAvailable,
            Func<TTarget, bool> isTauntEligible, out TTarget target)
        {
            target = default;
            if (!float.IsFinite(now)) return false;
            if (TryGetTauntTarget(now, isTauntEligible, out target)) return true;

            var choice = new HighestScoreTarget<TTarget>(float.NegativeInfinity);
            _scratch.Clear();
            foreach (var pair in _entries)
            {
                var entry = pair.Value;
                float threat = policy.Evaluate(entry.Value, now - entry.LastTouched);
                if ((threat <= policy.PruneThreshold && entry.TauntUntil <= now) || !isAvailable(pair.Key))
                {
                    _scratch.Add(pair.Key);
                    continue;
                }
                if (float.IsFinite(threat)) choice.Consider(pair.Key, threat);
            }
            foreach (var key in _scratch) _entries.Remove(key);
            _scratch.Clear();
            target = choice.Target;
            return choice.HasTarget;
        }

        /// <summary>Apply elapsed decay and discard unavailable or expired low-threat targets.</summary>
        public void Maintain(float now, in ThreatDecayPolicy policy, Func<TTarget, bool> isAvailable)
        {
            if (!float.IsFinite(now)) return;
            CopyKeys();
            foreach (var key in _scratch)
            {
                var entry = _entries[key];
                float value = policy.Evaluate(entry.Value, now - entry.LastTouched);
                if (!float.IsFinite(value)) continue;
                entry.Value = value;
                entry.LastTouched = now;
                if ((entry.Value <= policy.PruneThreshold && entry.TauntUntil <= now) || !isAvailable(key))
                    _entries.Remove(key);
                else
                    _entries[key] = entry;
            }
            _scratch.Clear();
        }

        public bool Remove(TTarget target) => _entries.Remove(target);

        public void Clear() => _entries.Clear();

        internal bool Contains(TTarget target) => _entries.ContainsKey(target);

        internal float GetRawThreat(TTarget target) => _entries.TryGetValue(target, out var entry) ? entry.Value : 0f;

        internal void SetRawThreat(TTarget target, float value)
        {
            _entries.TryGetValue(target, out var entry);
            entry.Value = value;
            _entries[target] = entry;
        }

        internal bool MultiplyRawThreat(TTarget target, float multiplier)
        {
            if (!float.IsFinite(multiplier) || !_entries.TryGetValue(target, out var entry)) return false;
            float value = entry.Value * multiplier;
            if (!float.IsFinite(value)) return false;
            entry.Value = value;
            if (entry.Value <= 0f) _entries.Remove(target);
            else _entries[target] = entry;
            return true;
        }

        internal void ScaleRawThreats(float rate, float threshold, bool inclusive)
        {
            if (!float.IsFinite(rate) || !float.IsFinite(threshold)) return;
            CopyKeys();
            foreach (var target in _scratch)
            {
                var entry = _entries[target];
                float value = entry.Value * rate;
                if (!float.IsFinite(value)) continue;
                entry.Value = value;
                if (inclusive ? entry.Value <= threshold : entry.Value < threshold) _entries.Remove(target);
                else _entries[target] = entry;
            }
            _scratch.Clear();
        }

        internal (TTarget target, float value) GetHighestRawThreat()
        {
            if (Count == 0) return (default, 0f);
            var choice = new HighestScoreTarget<TTarget>(float.MinValue);
            foreach (var pair in _entries) choice.Consider(pair.Key, pair.Value.Value);
            return (choice.Target, choice.Score);
        }

        internal void CopyRawThreatsTo(List<KeyValuePair<TTarget, float>> target)
        {
            foreach (var pair in _entries)
                target.Add(new KeyValuePair<TTarget, float>(pair.Key, pair.Value.Value));
        }

        internal bool TransferRawThreatsTo(ThreatTable<TTarget> receiver, float ratio)
        {
            if (!IsFinitePositive(ratio)) return false;
            bool changed = false;
            CopyKeys();
            foreach (var key in _scratch)
            {
                float transfer = _entries[key].Value * ratio;
                if (receiver.TryAddThreat(key, transfer, 0f))
                    changed = true;
            }
            _scratch.Clear();
            return changed;
        }

        private void CopyKeys()
        {
            _scratch.Clear();
            _scratch.AddRange(_entries.Keys);
        }

        private static bool IsFinitePositive(float value) => value > 0f && !float.IsInfinity(value);
    }
}
