using System;
using UnityEngine;
using ZeroEngine.Entity;

namespace ZeroEngine.Combat
{
    /// <summary>
    /// 生命值组件 - 实现 IHealth 接口的 MonoBehaviour
    /// </summary>
    public class HealthComponent : MonoBehaviour, IHealth
    {
        [Header("生命值配置")]
        [SerializeField] private float _maxHealth = 100f;
        [SerializeField] private float _currentHealth = 100f;
        [SerializeField] private bool _startAtFullHealth = true;

        [Header("状态")]
        [SerializeField] private bool _isInvulnerable;
        [SerializeField] private bool _isAlive = true;
        [SerializeField] private bool _allowRevive = true;

        [Header("伤害处理")]
        [SerializeField] private bool _allowOverkill = false;
        [SerializeField] private float _minDamage = 0f;

        /// <summary>关联的战斗单位</summary>
        private ICombatant _combatant;
        private readonly DeathLifecyclePipeline<DeathEventArgs> _deathPipeline =
            new DeathLifecyclePipeline<DeathEventArgs>();
        private uint _activationGeneration;
        private bool _hasTriggeredLootInActivation;
        private DeathLifecycleOutcome _lastDeathOutcome;
        private uint _deathInvocationSeq;
        private uint _activeDeathInvocation;
        private uint _lastDeathOutcomeInvocation;

        #region IHealth 实现

        public float CurrentHealth => _currentHealth;
        public float MaxHealth => _maxHealth;
        public float HealthPercent => _maxHealth > 0 ? _currentHealth / _maxHealth : 0f;
        public bool IsAlive => _isAlive;
        public bool IsFullHealth => Mathf.Approximately(_currentHealth, _maxHealth);

        public bool IsInvulnerable
        {
            get => _isInvulnerable;
            set => _isInvulnerable = value;
        }

        /// <summary>是否允许濒死拦截与复活（不可复活的剧情/终局目标置为 false）</summary>
        public bool AllowRevive
        {
            get => _allowRevive;
            set
            {
                _allowRevive = value;
                _deathPipeline.AllowRevive = value;
            }
        }

        public bool IsDying => _deathPipeline.IsDying;
        public uint ActivationGeneration => _activationGeneration;
        public int ConfirmedDeathCountInActivation => _deathPipeline.ConfirmedDeathCountInActivation;
        public bool HasTriggeredLootInActivation => _hasTriggeredLootInActivation;

        internal bool TryConsumeActivationLoot()
        {
            if (_hasTriggeredLootInActivation)
                return false;
            _hasTriggeredLootInActivation = true;
            return true;
        }

        public event Action<HealthChangeEventArgs> OnHealthChanged;
        public event Action<DamageEventArgs> OnDamageTaken;
        public event Action<HealEventArgs> OnHealed;
        public event Func<DeathEventArgs, bool> OnTryPreventDeath;
        public event Action<DeathEventArgs, DeathRecoveryToken> OnBeforeDeath;
        public event Action<DeathEventArgs> OnDeath;
        public event Action OnRevived;
        public event Action OnActivated;

        #endregion

        protected virtual void Awake()
        {
            _combatant = GetComponent<ICombatant>();

            if (_startAtFullHealth)
            {
                _currentHealth = _maxHealth;
            }

            _isAlive = _currentHealth > 0;
            AdvanceActivationGeneration();
        }

        protected virtual void OnEnable()
        {
            _deathPipeline.AllowRevive = _allowRevive;
            if (_activationGeneration == 0u && _isAlive && _currentHealth > 0f)
            {
                AdvanceActivationGeneration();
            }
        }

        /// <summary>
        /// 对象池复用时显式重置生命值与激活代次，允许新一轮完整死亡与掉落生命周期。
        /// </summary>
        public virtual void ResetForPoolReuse()
        {
            float previousHealth = _currentHealth;
            _currentHealth = _maxHealth;
            _isAlive = _currentHealth > 0f;
            AdvanceActivationGeneration();
            OnActivated?.Invoke();

            if (!Mathf.Approximately(previousHealth, _currentHealth))
            {
                var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Set);
                OnHealthChanged?.Invoke(changeArgs);
            }
        }

        private void AdvanceActivationGeneration()
        {
            unchecked { _activationGeneration++; }
            if (_activationGeneration == 0u) _activationGeneration = 1u;
            _hasTriggeredLootInActivation = false;
            _deathPipeline.AllowRevive = _allowRevive;
            _deathPipeline.ResetForActivation(_activationGeneration);
        }

        private bool IsReviveBlockedNow => !_allowRevive || _deathPipeline.IsReviveFrozenBlocked;

        /// <summary>
        /// 设置关联的战斗单位
        /// </summary>
        public void SetCombatant(ICombatant combatant)
        {
            _combatant = combatant;
        }

        /// <summary>
        /// 受到伤害
        /// </summary>
        public virtual DamageResult TakeDamage(DamageData damage)
        {
            if (!_isAlive)
            {
                return new DamageResult(damage, 0f);
            }

            // 无敌检查
            if (_isInvulnerable && !damage.HasFlag(DamageFlags.IgnoreInvulnerable))
            {
                return DamageResult.Immune(damage);
            }

            float previousHealth = _currentHealth;
            float actualDamage = Mathf.Max(damage.BaseDamage, _minDamage);

            // 计算实际扣除的生命值
            float healthDelta = _allowOverkill ? actualDamage : Mathf.Min(actualDamage, _currentHealth);
            _currentHealth = Mathf.Max(0, _currentHealth - actualDamage);

            bool lethalAttempt = previousHealth > 0 && _currentHealth <= 0;

            var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Damage);
            OnHealthChanged?.Invoke(changeArgs);

            if (lethalAttempt)
            {
                var candidateResult = new DamageResult(damage, healthDelta, isKill: true);
                uint prevInvocation = _activeDeathInvocation;
                uint thisInvocation = unchecked(++_deathInvocationSeq);
                if (thisInvocation == 0u) thisInvocation = ++_deathInvocationSeq;
                _activeDeathInvocation = thisInvocation;
                _lastDeathOutcome = DeathLifecycleOutcome.AlreadyDying;
                try
                {
                    HandleDeath(damage.Source, candidateResult);
                }
                finally
                {
                    _activeDeathInvocation = prevInvocation;
                }

                bool confirmedKill = _lastDeathOutcomeInvocation == thisInvocation
                    ? _lastDeathOutcome == DeathLifecycleOutcome.ConfirmedDeath
                    : !_isAlive;
                var finalResult = new DamageResult(damage, healthDelta, isKill: confirmedKill);
                OnDamageTaken?.Invoke(new DamageEventArgs(damage.Source, _combatant, finalResult));
                return finalResult;
            }

            var result = new DamageResult(damage, healthDelta, isKill: false);
            OnDamageTaken?.Invoke(new DamageEventArgs(damage.Source, _combatant, result));
            return result;
        }

        /// <summary>
        /// 接受治疗
        /// </summary>
        public virtual float Heal(float amount, ICombatant source = null)
        {
            if (!_isAlive || amount <= 0)
            {
                return 0f;
            }

            float previousHealth = _currentHealth;
            float actualHeal = Mathf.Min(amount, _maxHealth - _currentHealth);

            _currentHealth = Mathf.Min(_currentHealth + amount, _maxHealth);
            actualHeal = _currentHealth - previousHealth;

            if (actualHeal > 0)
            {
                var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Heal);
                OnHealthChanged?.Invoke(changeArgs);

                var healArgs = new HealEventArgs(source, _combatant, amount, actualHeal);
                OnHealed?.Invoke(healArgs);
            }

            return actualHeal;
        }

        /// <summary>
        /// 设置生命值
        /// </summary>
        public virtual void SetHealth(float health)
        {
            float clamped = Mathf.Clamp(health, 0, _maxHealth);
            if ((!_isAlive || _deathPipeline.IsDying) && IsReviveBlockedNow && clamped > 0f)
                return;

            float previousHealth = _currentHealth;
            _currentHealth = clamped;

            if (!Mathf.Approximately(previousHealth, _currentHealth))
            {
                bool wasAlive = _isAlive;
                _isAlive = _currentHealth > 0;

                if (!wasAlive && _isAlive)
                {
                    _deathPipeline.ResetForNextLife();
                }

                var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Set);
                OnHealthChanged?.Invoke(changeArgs);

                // 设置为 0 时触发死亡
                if (wasAlive && !_isAlive)
                {
                    var fakeResult = new DamageResult(default, previousHealth, isKill: true);
                    HandleDeath(null, fakeResult);
                }
                // 从 0 恢复时触发复活
                else if (!wasAlive && _isAlive)
                {
                    OnRevived?.Invoke();
                }
            }
        }

        /// <summary>
        /// 设置最大生命值
        /// </summary>
        public virtual void SetMaxHealth(float maxHealth, bool healToFull = false)
        {
            _maxHealth = Mathf.Max(1f, maxHealth);

            float previousHealth = _currentHealth;
            bool wasAlive = _isAlive;

            if (healToFull)
            {
                if ((!_isAlive || _deathPipeline.IsDying) && IsReviveBlockedNow)
                {
                    _currentHealth = 0f;
                }
                else
                {
                    _currentHealth = _maxHealth;
                    if (!wasAlive && _currentHealth > 0f)
                    {
                        _isAlive = true;
                        _deathPipeline.ResetForNextLife();
                    }
                }
            }
            else
            {
                _currentHealth = Mathf.Min(_currentHealth, _maxHealth);
            }

            if (!Mathf.Approximately(previousHealth, _currentHealth))
            {
                var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.MaxHealthChanged);
                OnHealthChanged?.Invoke(changeArgs);

                if (!wasAlive && _isAlive)
                {
                    OnRevived?.Invoke();
                }
            }
        }

        /// <summary>
        /// 恢复满血
        /// </summary>
        public virtual void RestoreToFull()
        {
            if (!_isAlive || _deathPipeline.IsDying)
            {
                if (!IsReviveBlockedNow && !_isAlive)
                {
                    Revive(1f);
                }
                return;
            }

            float previousHealth = _currentHealth;
            _currentHealth = _maxHealth;

            if (!Mathf.Approximately(previousHealth, _currentHealth))
            {
                var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Heal);
                OnHealthChanged?.Invoke(changeArgs);
            }
        }

        /// <summary>
        /// 在同步濒死窗口内凭有效 <see cref="DeathRecoveryToken"/> 恢复生命以中止死亡。
        /// </summary>
        public bool RestoreHealthDuringDeath(float amount, DeathRecoveryToken recoveryToken)
        {
            if (IsReviveBlockedNow || amount <= 0f || !_deathPipeline.CanRestore(recoveryToken, this))
                return false;

            float previousHealth = _currentHealth;
            _currentHealth = Mathf.Clamp(_currentHealth + amount, 0f, _maxHealth);
            if (_currentHealth <= 0f)
                return false;

            _isAlive = true;
            var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Revive);
            OnHealthChanged?.Invoke(changeArgs);
            OnRevived?.Invoke();
            return true;
        }

        /// <summary>
        /// 复活（开启当前激活周期内的新生命，后续再次致死仍正常派发 OnDeath）。
        /// </summary>
        public virtual void Revive(float healthPercent = 1f)
        {
            if (_isAlive || IsReviveBlockedNow) return;

            float restored = _maxHealth * Mathf.Clamp01(healthPercent);
            if (restored <= 0f) return;

            float previousHealth = _currentHealth;
            _currentHealth = restored;
            _isAlive = true;
            _deathPipeline.ResetForNextLife();

            var changeArgs = new HealthChangeEventArgs(previousHealth, _currentHealth, _maxHealth, HealthChangeType.Revive);
            OnHealthChanged?.Invoke(changeArgs);

            OnRevived?.Invoke();
        }

        /// <summary>
        /// 处理死亡（保留原有 protected virtual void 签名以兼容现有派生类）。
        /// </summary>
        protected virtual void HandleDeath(ICombatant killer, DamageResult fatalDamage)
        {
            _lastDeathOutcome = ExecuteDeathPipeline(killer, fatalDamage);
            _lastDeathOutcomeInvocation = _activeDeathInvocation;
        }

        private DeathLifecycleOutcome ExecuteDeathPipeline(ICombatant killer, DamageResult fatalDamage)
        {
            _deathPipeline.AllowRevive = _allowRevive;
            var deathArgs = new DeathEventArgs(_combatant, killer, fatalDamage);

            var outcome = _deathPipeline.Execute(
                context: deathArgs,
                recoveryTarget: this,
                triggerDeathEvents: true,
                tryPreventDeath: InvokeTryPreventDeath,
                invokeBeforeDeath: (args, token) => OnBeforeDeath?.Invoke(args, token),
                isAliveAfterBeforeDeath: _ => _currentHealth > 0f,
                onConfirmedDeath: args =>
                {
                    _isAlive = false;
                    OnDeath?.Invoke(args);
                },
                canOpenRecoveryWindow: _ => _currentHealth <= 0f);

            if (outcome == DeathLifecycleOutcome.Prevented)
            {
                if (_currentHealth <= 0f)
                {
                    float previousHealth = _currentHealth;
                    _currentHealth = Mathf.Min(1f, _maxHealth);
                    _isAlive = _currentHealth > 0f;
                    OnHealthChanged?.Invoke(new HealthChangeEventArgs(
                        previousHealth, _currentHealth, _maxHealth, HealthChangeType.Revive));
                }
                else
                {
                    _isAlive = true;
                }
            }
            else if (outcome == DeathLifecycleOutcome.RecoveredBeforeDeath)
            {
                _isAlive = _currentHealth > 0f;
            }

            return outcome;
        }

        private bool InvokeTryPreventDeath(DeathEventArgs args)
        {
            if (OnTryPreventDeath == null) return false;
            foreach (Func<DeathEventArgs, bool> handler in OnTryPreventDeath.GetInvocationList())
            {
                if (handler.Invoke(args))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 应用百分比伤害
        /// </summary>
        public DamageResult TakePercentDamage(float percent, ICombatant source = null, DamageType damageType = DamageType.True)
        {
            float damage = _maxHealth * Mathf.Clamp01(percent);
            var damageData = new DamageData
            {
                BaseDamage = damage,
                DamageType = damageType,
                Source = source,
                SourceType = DamageSourceType.Effect
            };
            return TakeDamage(damageData);
        }

        /// <summary>
        /// 应用百分比治疗
        /// </summary>
        public float HealPercent(float percent, ICombatant source = null)
        {
            float amount = _maxHealth * Mathf.Clamp01(percent);
            return Heal(amount, source);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            _maxHealth = Mathf.Max(1f, _maxHealth);
            _currentHealth = Mathf.Clamp(_currentHealth, 0, _maxHealth);
        }
#endif
    }
}
