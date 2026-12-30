# ZeroEngine Combat

Consolidated combat suite: Combat and Turn-Based RPG.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.combat -->

# ZeroEngine.Combat

战斗系统框架包。

## 版本
- **当前版本** 4.2.0
- **依赖**: ZeroEngine.Core, ZeroEngine.Data，以及实际使用的 Physics、Physics2D、Audio、Animation、Particle System 内置模块。

保留 P6 已采用的 `ZeroEngine.Combat.Effects` 效果参数合同；本包定义参数，不依赖项目专属演出或补间插件。

## 4.2.0 · BattleRewardManager 确定性随机源与子类扩展钩子

- `ZeroEngine.RPG.BattleReward.IBattleRewardRandomSource` 与 `ItemDropEntry.RollDrop/GetRandomAmount` 确定性重载，支持外部注入可复现随机源脱离 `UnityEngine.Random`。
- `BattleRewardManager` 新增 `DefaultConfig`、`SetDefaultConfig`、`ResolveDefaultConfig()`、`RaiseRewardCalculated/RaiseRewardGranted/RaiseLevelUp/RaiseJobLevelUp` 受保护事件触发器、`Calculate/CalculateAndGrant(..., IBattleRewardRandomSource, ...)` 重载，并将 `DistributeExp`、`DistributeJP`、`ProcessDrops` 开放为 `protected virtual`；子类无需再通过 `FieldInfo` 反射访问私有字段或事件，`_rewardLookup` 也支持延迟初始化以安全适配 EditMode 测试与早于 `Awake` 的注册调用。

## 4.1.2 · 所有权账本事件发布零分配

- `DodgeOwnershipLedger`、`DamageImmunityLedger` 与 `SuperArmorLedger<TLevel>` 缓存按订阅变更失效的调用快照数组，消除稳态事件发布时的 `GetInvocationList()` 分配，同时保持既有的 FIFO、重入快照、周期代次抑制与异常聚合语义。

## 4.1.1 · 命中、目标与动作

- 2D 和 3D 光束共用表面判定、区段细分和端点结算。物理适配器各自处理原点遮挡和碰撞体查询。调用方仍应检查截断标志。
- 每个受击区独立绑定伤害管线。禁用时只清理自己拥有的来源，回调中换绑也不会清空新管线。不可见免疫仍阻止伤害。
- 目标筛选按原顺序遍历，评分在枚举时执行。部件的移动、平面旋转和空间旋转共享时间与帧进度计算，保留各自的插值规则。

## 2D 预制体检查

编辑器扩展依赖 `com.zerogamestudio.zeroengine.editor-ui` 1.5.0 及以上。安装 Dashboard 后，在编辑模式打开 `ZGS/工作台 → 战斗 → 2D 预制体检查`，点击「检查项目预制体」并在控制台查看结果。项目须提供 `IPrefabPhysics2DValidationAdapter`。使用 Git UPM 时，将 editor-ui 与 Combat 及其依赖固定到同一测试提交。

## 包含模块

### Combat.Core 与 2D/3D 驱动（3.0.0–4.1.0）
- `ZeroEngine.Combat.Core`（纯 C#，`noEngineReferences: true`，零 Unity/Odin/网络 SDK 依赖）：
  - 4.1.0 增加可选的房间战斗调度。由宿主创建 `EncounterScheduler`，按组配置 `Off`、`Shadow` 或 `Enforced`，收集同帧出手意图并读取许可、等待指令与裁决记录。观察模式下，调用方应保留原有目标和准入决策。
  - `HazardLeaseRegistry` 记录脱离原状态后仍生效的危险区域。`TacticalChannel` 提供带有效期的战术信号和认领、提交、释放流程。宿主在离场时清理会话，按游戏时钟推进过期检查。
  - `ThreatTable<TTarget>.GetRankedCandidates` 将候选按嘲讽和威胁优先级追加到调用方列表，查询不修改仇恨表。
  - `AttackAttribution`、`AttackGeometry`、`AttackIdentity`（3.2.0 新增：显式分离施加者/归属主体/来源部件、命中几何与行为标识，用于多部件 Boss 反伤与联机命中归因）。
  - `DodgeOwnershipLedger`、`DamageImmunityLedger`、`SuperArmorLedger<TLevel>`（多来源所有权与周期挂靠自动失效账本）。
  - `DamagePipeline`（支持嵌套重入差值精确记账、护盾/血量结算、破坏物规则、免疫与闪避门控、不可变 `CombatHitReceipt` 权威回执，3.2.0 支持透传 `AttackAttribution`/`AttackGeometry`/`AttackIdentity`）。
  - `KnockBackStateMachine`（2D/3D 维度中立击退反应、连续衰减、空中保护计数、墙角滞空恢复、联机预测快照 `CapturePredictionSnapshot / RestorePredictionSnapshot`）。
  - `PoiseStateMachine`（独立或外接 `IPoiseVitalSink` 的韧性削减与破防回执）、`ParryWindowState`（按窗口版本去重的弹反匹配）、`HitboxActivationState` 与 `AttackAnticipationVolume`（2D/3D 攻击窗口、持续伤害节拍、预警体积；3.1.0 新增正交暂停状态 `SetSuspended` / `Suspend(owner)` / `Resume(owner)`（按 owner 幂等去重集合语义，非引用计数） / `ClearSuspensions` 与统一生效态 `IsEffectivelyActive = IsActive && !IsSuspended`，冻结/时停期间结束窗口或末次脉冲到期后解冻绝不误重开，2D/3D 驱动查询中途挂起/关窗/重开立即截断后续候选）。
  - 联机回执与快照：`CombatHitReceipt`、`CombatKnockBackReceipt`、`CombatPoiseReceipt`、`CombatParryReceipt`、`CombatActorSnapshot`。
- `ZeroEngine.Combat.Projectiles`（3.2.0 新增，纯 C#，`noEngineReferences: true`）：`ProjectileKernel`（弹道生命周期、命中/穿透/反弹/分叉状态机）、`BeamKernel`（持续光束裁剪、分叉/终止、表面/实体命中与周期脉冲判定）。
- `ZeroEngine.Combat.Physics2D`（`defineConstraints: ["ZEROENGINE_PHYSICS2D"]` 自动跟随 `com.unity.modules.physics2d` 门控）：`HurtboxDriver2D`、`ParryDriver2D`、`HitboxDriver2D`、`BeamSolver2D`、`ProjectileDriver2D`（3.2.0 新增，配合 `BeamSurfaceBlocker` 按配置层/阻挡策略裁剪光束）。
- `ZeroEngine.Combat.Physics3D`（`defineConstraints: ["ZEROENGINE_PHYSICS3D"]` 自动跟随 `com.unity.modules.physics` 门控）：`HurtboxDriver3D`、`ParryDriver3D`、`HitboxDriver3D`、`BeamSolver3D`、`ProjectileDriver3D`（保留既有 `ZeroEngine.Combat.DamageReceiver` 3D 兼容壳）。

### Combat (战斗核心)
- `CombatManager` - 战斗管理器
- `ICombatant` - 战斗单位接口
- `DamageType` - 伤害类型
- `DamageCalculator` - 伤害计算器
- `TargetSelector` - 目标选择器
- `ThreatTable` - 按调用次数衰减的现有仇恨入口
- `ThreatTable<TTarget>` - 按拥有者时钟衰减的仇恨与临时嘲讽
- `HealthComponent` - 生命值组件（2.4.0 接入 `ZeroEngine.Entity.DeathLifecyclePipeline`，提供 `AllowRevive` 开关、`OnTryPreventDeath`、`OnBeforeDeath` 与作用域恢复令牌 `RestoreHealthDuringDeath`）
- `DeathHandler` - 死亡处理器（2.4.0 默认 `_triggerLootOncePerActivation = true`，避免复活后二次击杀重复触发掉落）

### AbilitySystem (技能系统)
- `AbilityManager` - 技能管理器
- `AbilityDataSO` - 技能数据
- TCE 模式 (Trigger-Condition-Effect)

### Projectile (弹道系统)
- `ProjectileBase` - 弹道基类
- `ProjectilePool` - 弹道对象池

### Spawner (生成器)
- `SpawnerBase` - 生成器基类
- `WaveSpawner` - 波次生成器

### MultiPart (多部件配置与编排)
- `ZeroEngine.Combat.MultiPart`（纯 C# 无引擎依赖内核）：`PartRosterRuntime`（部件槽位、分组存活/破坏计数、出生代次单次破坏事件账本、确定性洗牌与中断规则求值）、`ChoreographyRunner`（扁平多轨时钟编排、齐射/错峰/扫射弹幕、取消与完成状态机）、`PartMotionKernel`（3.2.0 新增：纯 C# 确定性部件轨迹/旋转/摇摆与联机连续状态快照求值）、`IChoreographyHost`、`CombatCue`（与特效/表现解耦的事件契约）。
- `ZeroEngine.Combat`（Unity 原生配置资产与表现驱动，零 Odin/DOTween 依赖）：`MultiPartRosterConfig`、`PartChoreographyAsset`、`BeamSurfaceBlocker`、`ICombatCueSource`、`PartVisualCueProfile`、`PartCueVisualRunner`（2.5.0 新增，2.5.1 修复宿主先销毁时的静态字典泄漏与同帧回池 Profile 复位：通用多部件事件驱动残影与光束源头锁定/星芒运行时，自托管于 `HideFlags.DontSave` 临时宿主并随宿主停用/销毁自动清理）。
- `ZeroEngine.Combat.Editor`：`MultiPartConfigValidator`（静态 Slot/Group/时序/条件校验）、`MultiPartRigValidator`（2.5.2 新增：Prefab 与运行态 Rig 绑定完整性、能力声明与最近归属 `Rigidbody2D.simulated` 物理可达性校验）、`MultiPartRosterConfigEditor` / `PartChoreographyAssetEditor`（3.2.0 新增：原生 Inspector 校验面板）、`EntityPhysics2DValidator` 与 `Physics2DPrefabAuditRunner`（2.6.0 新增：通用 2D 实体物理可达性校验、基于 `TypeCache` 自动发现的 `IPrefabPhysics2DValidationAdapter` 业务适配契约、全工程 Prefab 体检与工作台入口；2.6.1 补齐 `AllowInactivePrefabRoot` 与 `IsActiveRelativeToRoot(..., requireRootActive)`，使根物体以失活态落盘的对象池/过场 Prefab 也能完整校验子树碰撞体且仍拦住失活子节点）。

## 快速使用

```csharp
using ZeroEngine.Combat;

// 造成伤害
var damage = DamageData.Physical(50f, attacker);
target.TakeDamage(damage);

// 通过管理器
CombatManager.Instance.DealDamage(damage, target);

// 目标选择
var selector = new TargetSelector(config);
var target = selector.SelectTarget(candidates, origin);
```

时钟驱动的宿主为每个战斗单位持有一个 `ThreatTable<TTarget>`，传入游戏时间、目标可用性和嘲讽准入。取分数时保留候选顺序，可用 `HighestScoreTarget<T>` 逐一比较已经通过项目准入的目标。

`CooperationCoordinator` 统一接收进场、就绪、命中确认和结束回执。`TryGetSession` 返回会话快照。预算重置后，已释放预占的会话停止接收回执，并在更新或再次申请时回收。

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.rpg -->

# ZeroEngine.RPG

回合制 RPG 系统模块，提供多种回合制战斗框架和八方旅人风格的核心机制。

## 功能概览

### TurnBased - 回合制战斗框架
- **TurnManager** - 回合管理器，控制战斗流程
- **ITurnBasedCombatant** - 回合制战斗单位接口
- **ITurnOrderCalculator** - 行动顺序计算策略接口

### 支持的回合制变体
| 变体 | 说明 | 状态 |
|------|------|------|
| SpeedBased | 速度排序制 (八方旅人) | ✅ 已实现 |
| ATB | Active Time Battle (最终幻想) | ✅ 已实现 |
| CTB | Conditional Turn-Based (FFX) | ✅ 已实现 |
| ActionPoint | 行动点制 | ✅ 已实现 |

### Systems - 战斗子系统 (v2.2.0)
- **Boost** - BP 强化系统 (八方旅人) ✅
- **ShieldBreak** - 破盾系统 (八方旅人) ✅

### Systems - 战斗辅助系统 (v2.6.0)
- **Encounter** - 随机遭遇系统 ✅
- **BattleReward** - 战斗结算系统 ✅

## 快速开始

### 1. 实现战斗单位

```csharp
using ZeroEngine.RPG.TurnBased;
using ZeroEngine.RPG.Systems;
using ZeroEngine.Combat;

public class MyBattleUnit : TurnBasedCombatantBase
{
    [SerializeField] private float _currentHealth = 100f;
    [SerializeField] private float _maxHealth = 100f;

    // BP 和护盾组件
    private BoostComponent _boost;
    private ShieldComponent _shield;

    public override bool IsAlive => _currentHealth > 0;

    void Awake()
    {
        _boost = GetComponent<BoostComponent>();
        _shield = GetComponent<ShieldComponent>();
    }

    public override DamageResult TakeDamage(DamageData damage)
    {
        _currentHealth -= damage.BaseDamage;
        return new DamageResult(damage.BaseDamage, false, false);
    }

    public override float ReceiveHeal(float amount, ICombatant source = null)
    {
        var healed = Mathf.Min(amount, _maxHealth - _currentHealth);
        _currentHealth += healed;
        return healed;
    }
}
```

### 2. 开始战斗

```csharp
using ZeroEngine.RPG.TurnBased;

// 获取参战单位
var playerUnits = FindObjectsOfType<MyBattleUnit>()
    .Where(u => u.IsPlayerControlled);
var enemyUnits = FindObjectsOfType<MyBattleUnit>()
    .Where(u => !u.IsPlayerControlled);

// 开始战斗
TurnManager.Instance.StartBattle(playerUnits, enemyUnits);
```

### 3. 处理玩家输入

```csharp
// 监听等待玩家输入事件
TurnManager.Instance.OnWaitingForPlayerInput += OnPlayerTurn;

private void OnPlayerTurn(ITurnBasedCombatant actor)
{
    // 显示 UI，等待玩家选择
    ShowBattleUI(actor);
}

// 提交玩家行动
public void OnAttackButtonClicked(ITurnBasedCombatant target)
{
    var action = BattleAction.Attack(
        TurnManager.Instance.CurrentActor,
        target,
        boostLevel: 0  // BP 强化等级
    );
    TurnManager.Instance.SubmitPlayerAction(action);
}
```

### 4. 监听战斗事件

```csharp
TurnManager.Instance.OnBattleStarted += args => Debug.Log("战斗开始");
TurnManager.Instance.OnBattleEnded += args => Debug.Log($"战斗结束: {args.Result}");
TurnManager.Instance.OnTurnStarted += args => Debug.Log($"回合 {args.TurnNumber} 开始");
TurnManager.Instance.OnActionExecuted += args => Debug.Log($"{args.Action.Actor.DisplayName} 执行了 {args.Action.ActionType}");
```

---

## Boost System (BP 强化)

八方旅人风格的 BP 强化系统。

### 核心常量
```csharp
BoostConstants.DEFAULT_MAX_BP = 5;           // 最大 BP
BoostConstants.DEFAULT_BP_PER_TURN = 1;      // 每回合恢复
BoostConstants.MAX_BOOST_LEVEL = 3;          // 单次最大消耗
BoostConstants.BOOST_MULTIPLIER_PER_POINT = 0.5f; // 每点 +50% 威力
```

### 使用方式

```csharp
using ZeroEngine.RPG.Systems;

// 获取 BP 组件
var boost = unit.GetComponent<BoostComponent>();

// 检查和消耗 BP
if (boost.HasEnoughBP(2))
{
    boost.ConsumeBP(2);  // 消耗 2 点 BP
}

// 回合开始恢复
boost.OnTurnStartBPRecovery();

// 监听 BP 变化
boost.OnBPChanged += (oldBP, newBP) => UpdateBPUI(newBP);
```

### 伤害加成

```csharp
using ZeroEngine.Combat;
using ZeroEngine.RPG.Systems;

// 创建带 Boost 的伤害
var damage = DamageData.Physical(100f, attacker)
    .WithBoost(boostLevel);  // 添加 Boost 等级

// 使用 BoostDamageProcessor 自动计算加成
// Boost Lv.1 = 1.5x, Lv.2 = 2.0x, Lv.3 = 2.5x
```

---

## ShieldBreak System (破盾系统)

八方旅人风格的弱点破盾系统。

### 核心常量
```csharp
ShieldConstants.DEFAULT_SHIELD_POINTS = 3;        // 默认护盾
ShieldConstants.BREAK_RECOVERY_TURNS = 1;         // 破盾恢复回合
ShieldConstants.BREAK_DAMAGE_MULTIPLIER = 1.5f;   // 破盾伤害 +50%
ShieldConstants.WEAKNESS_DAMAGE_MULTIPLIER = 1.2f; // 弱点伤害 +20%
```

### 弱点类型

```csharp
// 物理弱点
WeaknessType.Sword    // 剑
WeaknessType.Spear    // 枪
WeaknessType.Dagger   // 短剑
WeaknessType.Axe      // 斧
WeaknessType.Bow      // 弓
WeaknessType.Staff    // 杖

// 魔法弱点
WeaknessType.Fire       // 火
WeaknessType.Ice        // 冰
WeaknessType.Lightning  // 雷
WeaknessType.Wind       // 风
WeaknessType.Light      // 光
WeaknessType.Dark       // 暗
```

### 使用方式

```csharp
using ZeroEngine.RPG.Systems;

// 获取护盾组件
var shield = enemy.GetComponent<ShieldComponent>();

// 配置弱点
shield.AddWeakness(WeaknessType.Sword);
shield.AddWeakness(WeaknessType.Fire);

// 检查弱点
if (shield.CheckWeakness(WeaknessType.Fire))
{
    shield.ProcessWeaknessHit(WeaknessType.Fire);  // 减少护盾并检查破盾
}

// 监听破盾
shield.OnBroken += () => PlayBreakAnimation();
shield.OnRecovered += () => PlayRecoverAnimation();

// 回合结束处理
shield.OnTurnEndShieldRecovery();
```

### 伤害加成

```csharp
using ZeroEngine.Combat;
using ZeroEngine.RPG.Systems;

// 创建带弱点类型的伤害
var damage = DamageData.Physical(100f, attacker)
    .WithAttackType(WeaknessType.Sword);

// 同时使用 Boost 和弱点
var damage = DamageData.Physical(100f, attacker)
    .WithBoostAndAttackType(boostLevel: 2, WeaknessType.Fire);

// ShieldDamageProcessor 自动计算:
// - 命中弱点: x1.2
// - 破盾状态: x1.5
// - 叠加: x1.8
```

---

## 核心类型

### BattlePhase - 战斗阶段
```csharp
public enum BattlePhase
{
    None,           // 未开始
    Initialization, // 初始化
    TurnStart,      // 回合开始
    PlayerCommand,  // 玩家输入
    EnemyAI,        // AI 决策
    ActionExecution,// 行动执行
    ActionResolution,// 行动结算
    TurnEnd,        // 回合结束
    BattleEnd       // 战斗结束
}
```

### BattleAction - 战斗行动
```csharp
// 创建不同类型的行动
var attack = BattleAction.Attack(actor, target, boostLevel);
var skill = BattleAction.Skill(actor, "fireball", targets, boostLevel);
var item = BattleAction.Item(actor, "potion", target);
var defend = BattleAction.Defend(actor);
var escape = BattleAction.Escape(actor);
```

### TurnBasedBattleContext - 战斗上下文
```csharp
var context = TurnManager.Instance.Context;

// 访问战斗状态
int turn = context.TurnCount;
var phase = context.CurrentPhase;
var actor = context.CurrentActor;

// 访问单位列表
var allAlive = context.AliveUnits;
var playerAlive = context.AlivePlayerUnits;
var enemyAlive = context.AliveEnemyUnits;

// 检查战斗结束
var result = context.CheckBattleEnd();
```

## 自定义行动顺序

```csharp
// 实现自定义计算器
public class MyTurnOrder : ITurnOrderCalculator
{
    public string StrategyName => "My Custom Order";

    public IEnumerable<ITurnBasedCombatant> CalculateOrder(
        IEnumerable<ITurnBasedCombatant> combatants,
        TurnBasedBattleContext context)
    {
        // 自定义排序逻辑
        return combatants.OrderBy(c => c.Speed);
    }

    // ... 实现其他方法
}

// 应用自定义计算器
TurnManager.Instance.SetOrderCalculator(new MyTurnOrder());
```

---

## 与 DamageCalculator 集成

```csharp
using ZeroEngine.Combat;
using ZeroEngine.RPG.Systems;

// 注册伤害处理器
DamageCalculator.Instance.RegisterProcessor(new BoostDamageProcessor());
DamageCalculator.Instance.RegisterProcessor(new ShieldDamageProcessor());

// 处理器优先级:
// - BoostDamageProcessor: 100 (先计算 BP 加成)
// - ShieldDamageProcessor: 200 (后计算弱点/破盾加成)
```

---

## 依赖

- `com.zerogamestudio.zeroengine.core` (2.0.0)
- `com.zerogamestudio.zeroengine.data` (2.0.0)
- `com.zerogamestudio.zeroengine.combat` (2.0.0)

## 回合制变体详解

### ATB - Active Time Battle (最终幻想风格)

实时填充 ATB 槽，满了可以行动。

```csharp
using ZeroEngine.RPG.TurnBased.Variants;

var atb = new ATBTurnOrder();
atb.MaxATB = 100f;                    // ATB 槽最大值
atb.BaseChargeRate = 1f;              // 基础填充速度
atb.SpeedToChargeMultiplier = 0.1f;   // 速度转换系数
atb.Mode = ATBMode.Wait;              // 等待模式 (选择时暂停)

// 每帧更新 ATB
var newlyReady = atb.UpdateATB(allUnits, Time.deltaTime);

// 检查单位状态
float percent = atb.GetATBPercent(unit);
bool isReady = atb.IsReady(unit);
```

### CTB - Conditional Turn-Based (FFX 风格)

时间轴系统，行动决定下次行动的时机。

```csharp
using ZeroEngine.RPG.TurnBased.Variants;

var ctb = new CTBTurnOrder();
ctb.BaseActionDelay = 100;            // 基础延迟
ctb.SpeedDelayReduction = 0.5f;       // 速度减少延迟

// 获取时间轴预览
var timeline = ctb.GetTimelinePreview();
foreach (var (unit, tick) in timeline)
{
    Debug.Log($"{unit.DisplayName} 将在 tick {tick} 行动");
}

// 快速行动 (延迟减半)
action.CustomData = CTBActionData.Fast(0.5f);

// 慢速行动 (延迟翻倍)
action.CustomData = CTBActionData.Slow(2f);
```

### ActionPoint - 行动点制

每回合有行动点，不同行动消耗不同点数。

```csharp
using ZeroEngine.RPG.TurnBased.Variants;

var ap = new ActionPointTurnOrder();
ap.DefaultMaxAP = 100;                // 默认最大 AP
ap.SpeedToAPBonus = 1f;               // 速度转 AP 加成
ap.FullRestoreOnTurnStart = true;     // 回合开始完全恢复

// 默认行动消耗
// Attack: 30 AP, Skill: 50 AP, Item: 20 AP, Defend: 10 AP

// 检查可执行行动
var affordableActions = ap.GetAffordableActions(unit);
bool canAttack = ap.CanAffordAction(unit, BattleActionType.Attack);

// 自定义 AP 消耗
action.CustomData = APActionData.Create(25);  // 消耗 25 AP
action.CustomData = APActionData.Free();      // 免费行动
```

---

## 版本历史

### v2.6.0 (2026-01-07)
- Encounter System (随机遭遇系统)
  - `EncounterTableSO` - 遭遇表配置 (权重随机、等级过滤)
  - `EncounterManager` - 遭遇管理器 (步数判定、Boss 触发)
  - `EncounterTrigger` - 触发器组件 (4 种类型: StepBased/TimeBased/ZoneBased/Forced)
  - `EncounterEntry` / `EncounterResult` - 遭遇条目/结果数据
- BattleReward System (战斗结算系统)
  - `BattleRewardManager` - 战斗结算管理器 (计算+分配)
  - `BattleRewardConfigSO` - 结算配置 (5 种经验分配模式、等级差奖惩)
  - `EnemyRewardConfig` - 敌人奖励配置 (Exp/Gold/JP/掉落)
  - 精英/Boss 倍率、完美通关奖励
  - 支持 ISaveable 存档

### v2.3.0 (2026-01-07)
- TurnBased Variants (回合制变体)
  - `ATBTurnOrder` - ATB 系统 (最终幻想风格)
    - 实时 ATB 槽填充
    - Active/Wait/SemiActive 模式
    - 速度影响填充速度
  - `CTBTurnOrder` - CTB 系统 (FFX 风格)
    - 时间轴系统
    - 行动延迟机制
    - CTBActionData 延迟修正
  - `ActionPointTurnOrder` - 行动点制
    - 每回合 AP 预算
    - 不同行动不同消耗
    - 多次行动支持

### v2.2.0 (2026-01-07)
- Boost System (BP 强化系统)
  - `IBoostable` 接口
  - `BoostComponent` 组件
  - `BoostDamageProcessor` 伤害处理器
  - `BoostConstants` 常量定义
- ShieldBreak System (破盾系统)
  - `IShieldable` 接口
  - `ShieldComponent` 组件
  - `ShieldDamageProcessor` 伤害处理器
  - `WeaknessType` 弱点类型枚举
  - `ShieldConstants` 常量定义

### v2.1.0 (2026-01-07)
- 初始版本
- TurnBased 回合制框架
- SpeedBased 行动顺序计算器 (八方旅人风格)

### 计划中
- v2.7.0: Procedural Gen (地牢生成)

---

## Encounter System (随机遭遇系统) - v2.6.0

八方旅人风格的随机遭遇系统，支持步数/时间/区域触发。

### 核心组件

| 类 | 用途 |
|-----|------|
| `EncounterTableSO` | 遭遇表配置 (权重随机、条件过滤) |
| `EncounterManager` | 遭遇管理器 (步数判定、Boss 触发) |
| `EncounterTrigger` | 触发器组件 (4 种触发类型) |
| `EncounterEntry` | 遭遇条目 (敌人列表、权重) |

### 触发器类型

```csharp
public enum EncounterTriggerType
{
    StepBased,  // 按步数触发 (RPG 地图移动)
    TimeBased,  // 按时间触发 (实时探索)
    ZoneBased,  // 进入区域触发 (Collider)
    Forced      // 强制触发 (Boss/剧情)
}
```

### 快速使用

```csharp
using ZeroEngine.RPG.Encounter;

// 设置遭遇表
EncounterManager.Instance.SetEncounterTable(forestTable);
EncounterManager.Instance.SetPlayerLevel(10);

// 处理步数 (每移动一步调用)
var result = EncounterManager.Instance.ProcessStep();
if (result.HasValue)
{
    StartBattle(result.Value.EnemyIds);
}

// 强制触发 Boss
var bossResult = EncounterManager.Instance.TriggerBossEncounter("boss_dragon");

// 使用驱虫剂 (减少遭遇)
EncounterManager.Instance.UseRepelItem(100);  // 100 步内不遭遇

// 监听遭遇事件
EncounterManager.Instance.OnEncounterTriggered += args => {
    Debug.Log($"遭遇: {args.Result.EnemyCount} 只敌人");
};
```

### 创建遭遇表

```csharp
// 在 Project 窗口右键 -> Create -> ZeroEngine/RPG/Encounter Table

// 配置示例:
encounterTable.BaseEncounterRate = 0.1f;  // 10% 基础遭遇率
encounterTable.RatePerStep = 0.02f;       // 每步增加 2%
encounterTable.MaxEncounterRate = 0.5f;   // 最高 50%
encounterTable.CooldownSteps = 3;         // 遭遇后 3 步内不再遭遇
encounterTable.EliteChance = 0.1f;        // 10% 精英遭遇
```

### 区域触发器

```csharp
// 挂载 EncounterTrigger 到区域 GameObject

// 配置
trigger.TriggerType = EncounterTriggerType.ZoneBased;
trigger.EncounterTable = forestTable;
trigger.AutoSetTableOnEnter = true;  // 进入时自动设置遭遇表

// 监听
trigger.OnEncounterReady += result => {
    // 处理遭遇
};
```

---

## BattleReward System (战斗结算系统) - v2.6.0

战斗结束后的经验/金币/JP 计算和分配系统。

### 核心组件

| 类 | 用途 |
|-----|------|
| `BattleRewardManager` | 战斗结算管理器 (计算+分配) |
| `BattleRewardConfigSO` | 结算配置 (分配模式、倍率) |
| `EnemyRewardConfig` | 单个敌人的奖励配置 |
| `BattleRewardResult` | 结算结果 (经验/金币/掉落) |

### 经验分配模式

```csharp
public enum ExpDistributionMode
{
    EqualSplit,         // 平均分配
    FullToAll,          // 每人获得完整经验
    DamageContribution, // 按伤害贡献
    KillBased,          // 按击杀分配
    SurvivorsOnly       // 只给存活者
}
```

### 快速使用

```csharp
using ZeroEngine.RPG.BattleReward;

// 创建击败敌人信息
var defeatedEnemies = new List<DefeatedEnemyInfo>
{
    new DefeatedEnemyInfo
    {
        EnemyId = "goblin",
        Level = 5,
        IsElite = false,
        IsBoss = false
    },
    new DefeatedEnemyInfo
    {
        EnemyId = "goblin_chief",
        Level = 8,
        IsElite = true,
        IsBoss = false
    }
};

// 队伍成员
var partyMembers = new List<string> { "hero", "mage", "warrior" };

// 计算奖励
var result = BattleRewardManager.Instance.Calculate(
    defeatedEnemies,
    partyMembers,
    averagePartyLevel: 6,
    noDamageClear: false,
    fullClear: true
);

// 查看结果
Debug.Log($"总经验: {result.TotalExp}");
Debug.Log($"总金币: {result.TotalGold}");
Debug.Log($"总JP: {result.TotalJP}");

// 发放奖励 (调用外部系统)
BattleRewardManager.Instance.GrantReward(result);

// 或一键计算并发放
var result = BattleRewardManager.Instance.CalculateAndGrant(
    defeatedEnemies, partyMembers, 6, false, true
);
```

### 配置奖励

```csharp
// 在 Project 窗口右键 -> Create -> ZeroEngine/RPG/Battle Reward Config

// 配置示例:
config.ExpMode = ExpDistributionMode.FullToAll;
config.ApplyLevelPenalty = true;       // 等级差惩罚
config.LevelPenaltyPerLevel = 0.1f;    // 每级差减少 10%
config.MinExpRatio = 0.1f;             // 最低 10%
config.ApplyLevelBonus = true;         // 等级差奖励
config.LevelBonusPerLevel = 0.15f;     // 每级差增加 15%
config.MaxExpRatio = 2f;               // 最高 200%

// 精英/Boss 倍率
config.EliteExpMultiplier = 2f;        // 精英经验 x2
config.BossExpMultiplier = 5f;         // Boss 经验 x5

// 完美通关奖励
config.NoDamageExpBonus = 1.5f;        // 无伤 +50% 经验
config.FullClearGoldBonus = 1.2f;      // 全歼 +20% 金币
```

### 注册敌人奖励

```csharp
// 注册敌人奖励配置
BattleRewardManager.Instance.RegisterEnemyReward(new EnemyRewardConfig
{
    EnemyId = "dragon",
    BaseExp = 1000,
    BaseGold = 500,
    BaseJP = 50,
    ExpLevelScaling = 0.15f,
    LootTableId = "dragon_loot"
});
```

### 监听事件

```csharp
// 奖励计算完成
BattleRewardManager.Instance.OnRewardCalculated += result => {
    ShowRewardPreview(result);
};

// 奖励发放完成
BattleRewardManager.Instance.OnRewardGranted += result => {
    ShowRewardAnimation(result);
};

// 角色升级
BattleRewardManager.Instance.OnLevelUp += info => {
    Debug.Log($"{info.MemberId} 升级! {info.OldLevel} -> {info.NewLevel}");
};

// 职业升级
BattleRewardManager.Instance.OnJobLevelUp += info => {
    Debug.Log($"{info.MemberId} 的 {info.JobType} 升级!");
};
```

### 自定义发放逻辑

继承 `BattleRewardManager` 并重写发放方法:

```csharp
public class MyBattleRewardManager : BattleRewardManager
{
    protected override LevelUpInfo? GrantExpToMember(string memberId, int exp)
    {
        var member = PartyManager.Instance?.GetMember(memberId);
        if (member == null) return null;

        int oldLevel = member.Level;
        member.AddExp(exp);

        if (member.Level > oldLevel)
        {
            return new LevelUpInfo
            {
                MemberId = memberId,
                OldLevel = oldLevel,
                NewLevel = member.Level
            };
        }
        return null;
    }

    protected override void GrantGold(int amount)
    {
        CurrencyManager.Instance?.AddCurrency("Gold", amount);
    }

    protected override void GrantItem(string itemId, int amount)
    {
        InventoryManager.Instance?.AddItem(itemId, amount);
    }
}
```

---
