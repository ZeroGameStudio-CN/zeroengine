using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.StatSystem.Core;

namespace ZeroEngine.StatSystem
{
    /// <summary>
    /// 当前值增加类型（用于 CurrentStat）
    /// </summary>
    public enum IncreaseType
    {
        /// <summary>按固定值增加</summary>
        Flat,
        /// <summary>按百分比增加</summary>
        Percent
    }

    /// <summary>
    /// 带当前值的属性（如 HP、MP）
    /// MaxValue 由修饰器计算得出，CurrentValue 可独立变化
    /// </summary>
    [Serializable]
    public class CurrentStat : Stat
    {
        [SerializeField]
        private float _currentValue;

        private bool _roundValues = true;
        [NonSerialized] private StatValueRules valueRules;
        [NonSerialized] private List<StatModifierBaseline<StatModifier>> maximumBaselines;

        public StatValueRules GetValueRules() => valueRules ??= new StatValueRules(
            CaptureMaximum, RefreshRuleValue, grant => SetCurrent(_currentValue + grant));

        private StatMaximumRule CaptureMaximum()
        {
            NotifyModifiersChanged();
            var baseline = new StatModifierBaseline<StatModifier>(_modifiers);
            (maximumBaselines ??= new()).Add(baseline);
            Func<IReadOnlyList<StatModifierOperand>, float> evaluate = modifiers =>
                StatModifierOperand.EvaluateGrouped(BaseValue, modifiers, MinValue, base.MaxValue);
            return new StatMaximumRule(options => baseline.Project(_modifiers, options, SampleModifier,
                evaluate, evaluate, multiplicativeValuesAreFactors: true), () => maximumBaselines.Remove(baseline));
        }

        protected override Action<StatModifier> ModifierRemoved =>
            maximumBaselines?.Count > 0 ? RetireModifier : null;

        private void RetireModifier(StatModifier modifier)
        {
            foreach (var baseline in maximumBaselines) baseline.ModifierRemoved(modifier);
        }

        private void RefreshRuleValue()
        {
            PublishEffectiveValue(MaxValue);
            float before = _currentValue;
            SetCurrent(_currentValue);
            if (before == _currentValue) OnValueChange?.Invoke(_currentValue, MaxValue);
        }

        protected override float ProjectValue(float raw) => valueRules == null ? raw :
            StatCurrentValue.Clamp(valueRules.EffectiveMaximum(raw), MinValue, base.MaxValue);
        protected override void RefreshProjection() => valueRules?.ModifiersChanged();

        /// <summary>
        /// 当前值变化时触发 (currentValue, maxValue)
        /// </summary>
        public event Action<float, float> OnValueChange;

        /// <summary>
        /// 当前值归零时触发
        /// </summary>
        public event Action OnCurrentValueZero;

        /// <summary>
        /// 当前值（整数）
        /// </summary>
        public int CurrentValueInt => _roundValues ? Mathf.RoundToInt(_currentValue) : (int)_currentValue;

        /// <summary>
        /// 当前值（浮点）
        /// </summary>
        public float CurrentValue => _currentValue;

        /// <summary>
        /// 最大值（整数）- 覆盖基类
        /// </summary>
        public new int MaxValueInt => _roundValues ? Mathf.RoundToInt(Value) : (int)Value;

        /// <summary>
        /// 最大值（浮点，来自 Stat.Value）
        /// </summary>
        public new float MaxValue => Value;

        /// <summary>
        /// 当前值百分比 (0-1)
        /// </summary>
        public float Percent => MaxValue > 0 ? _currentValue / MaxValue : 0f;

        public CurrentStat() { }

        public CurrentStat(float maxValue, float currentValue = -1, bool round = true)
        {
            BaseValue = maxValue;
            _currentValue = currentValue < 0 ? maxValue : currentValue;
            _roundValues = round;
        }

        /// <summary>
        /// 初始化当前值属性
        /// </summary>
        /// <param name="maxValue">最大值</param>
        /// <param name="currentValue">当前值（-1 表示满值）</param>
        /// <param name="round">是否取整</param>
        public void InitCurrent(float maxValue, float currentValue = -1, bool round = true)
        {
            BaseValue = maxValue;
            _roundValues = round;
            NotifyModifiersChanged();
            float initial = currentValue < 0 ? maxValue : Mathf.Clamp(currentValue, 0, maxValue);
            if (valueRules?.IsActive == true) WriteCurrent(initial, StatCurrentWriteKind.Restore);
            else _currentValue = initial;
        }

        /// <summary>
        /// 设置当前值
        /// </summary>
        public void SetCurrent(float value) => WriteCurrent(value, StatCurrentWriteKind.Delta);

        private void WriteCurrent(float value, StatCurrentWriteKind kind)
        {
            float oldValue = _currentValue;
            _currentValue = Mathf.Clamp(valueRules?.ResolveCurrent(value, oldValue, kind) ?? value, 0, MaxValue);

            if (Math.Abs(oldValue - _currentValue) > 0.0001f)
            {
                OnValueChange?.Invoke(_currentValue, MaxValue);

                if (_currentValue <= 0 && oldValue > 0)
                {
                    OnCurrentValueZero?.Invoke();
                }
            }
        }

        /// <summary>
        /// 增加当前值（负数表示减少）
        /// </summary>
        public void IncreaseCurrent(float delta)
        {
            if (valueRules?.TryRedirectGain(delta) == true) return;
            SetCurrent(_currentValue + delta);
        }

        /// <summary>Restore a gameplay state to a target value, subject to current-value rules.</summary>
        public void RestoreCurrent(float value)
        {
            if (valueRules?.TryRedirectGain(value - _currentValue, StatCurrentWriteKind.Restore) == true) return;
            WriteCurrent(value, StatCurrentWriteKind.Restore);
        }

        public override void AddModifier(StatModifier modifier)
        {
            base.AddModifier(modifier);
            if (valueRules?.HasMaximumRedirect == true) _ = MaxValue;
        }

        /// <summary>
        /// 添加修饰器（可选择是否同步调整当前值）
        /// </summary>
        /// <param name="modifier">修饰器</param>
        /// <param name="source">来源</param>
        /// <param name="increaseType">当前值调整方式</param>
        public void AddModifier(StatModifier modifier, object source, IncreaseType increaseType = IncreaseType.Flat)
        {
            float oldMax = MaxValue;
            modifier.Source = source;
            base.AddModifier(modifier);
            float newMax = MaxValue;

            float previous = _currentValue;
            float proposed = StatCurrentValue.AdjustLegacyMaximum(
                previous, oldMax, newMax, increaseType == IncreaseType.Percent);
            _currentValue = valueRules == null ? proposed :
                Mathf.Clamp(valueRules.ResolveCurrent(proposed, previous, StatCurrentWriteKind.Delta), 0, newMax);
            OnValueChange?.Invoke(_currentValue, newMax);
        }

        /// <summary>
        /// 移除修饰器
        /// </summary>
        public override bool RemoveModifier(StatModifier mod)
        {
            float oldMax = MaxValue;
            bool removed = base.RemoveModifier(mod);

            if (removed)
            {
                float newMax = MaxValue;
                _currentValue = Mathf.Clamp(valueRules?.ResolveCurrent(_currentValue, _currentValue,
                    StatCurrentWriteKind.Delta) ?? _currentValue, 0, newMax);
                OnValueChange?.Invoke(_currentValue, newMax);
            }

            return removed;
        }

        /// <summary>
        /// 恢复到满值
        /// </summary>
        public override void RemoveAllModifiersFromSource(object source)
        {
            base.RemoveAllModifiersFromSource(source);
            if (valueRules?.IsActive != true) return;
            RefreshRuleValue();
        }

        public void RestoreToFull()
        {
            if (valueRules?.TryRedirectGain(MaxValue) == true) return;
            SetCurrent(MaxValue);
        }

        /// <summary>
        /// 清除事件监听
        /// </summary>
        public override void ClearEventListeners()
        {
            base.ClearEventListeners();
            OnValueChange = null;
            OnCurrentValueZero = null;
        }
    }
}
