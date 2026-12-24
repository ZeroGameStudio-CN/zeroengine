# ZeroEngine.Combat

战斗系统框架包。

## 版本
- **当前版本**: 3.2.0
- **依赖**: ZeroEngine.Core, ZeroEngine.Data，以及实际使用的 Physics、Physics2D、Audio、Animation、Particle System 内置模块。

保留 P6 已采用的 `ZeroEngine.Combat.Effects` 效果参数合同；本包定义参数，不依赖项目专属演出或补间插件。

## 2D 预制体检查

编辑器扩展依赖 `com.zerogamestudio.zeroengine.editor-ui` 1.5.0 及以上。安装 Dashboard 后，在编辑模式打开 `ZGS/工作台 → 战斗 → 2D 预制体检查`，点击「检查项目预制体」并在控制台查看结果。项目须提供 `IPrefabPhysics2DValidationAdapter`。使用 Git UPM 时，将 editor-ui 与 Combat 及其依赖固定到同一测试提交。

## 包含模块

### Combat.Core 与 2D/3D 驱动（3.0.0–3.2.0）
- `ZeroEngine.Combat.Core`（纯 C#，`noEngineReferences: true`，零 Unity/Odin/网络 SDK 依赖）：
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
