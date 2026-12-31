# ZeroEngine.Core

ZeroEngine 框架的核心基础设施包。

## 版本
- **当前版本**: 2.24.0
- **最小 Unity**: 6000.6+
- **基础依赖**: `com.unity.modules.jsonserialize`、uGUI 和 UI 引擎模块；`BuildDistribution` 使用 `JsonUtility`，`UIUtils` 与 `ZeroTween` 的 Canvas／Graphic／EventSystem 合同直接使用 uGUI／UI 类型。Core 单独安装同样声明它们。

### 2.24.0 · 三层零 GC 对象池内核与 Addressables 资源缓存
- **Layer 1 `ZeroEngine.Pool.Core`**（`noEngineReferences: true`，纯 C# 可移植）：提供 `IntrusiveLruIndex`（三分区零分配侵入式双向 LRU）、`PoolSlotTable<TInstance>`（槽位复用 + 内联单监听零分配 + 销毁裁剪）、`PoolBucketTable`（`(PrefabKey, ExplicitKeyId, OwnerId)` 三元组桶 + O(1) 环形缓冲 + 原子槽迁移 `MigrateSlotBucket` + O(1) `DetachOwnerBuckets`）与 `PoolEvictionPlanner`（先摘除后销毁 + 退避缓存 + 逐候选复检）。
- **Layer 2 `ZeroEngine.Core`（`ZeroEngine.Pool`）**：新增可实例化对象池内核 `ManagedObjectPool`（跨版本 `PoolObjectIdentity`、`IPoolLeaseOwner` / `IPoolLifecycle`、统一 `InactiveSpawnStaging`、前后置 F4 销毁归属复检与只读 `PoolDiagnosticsSnapshot`）、升级 `DeferredResourceReleaseQueue<TResource>`（O(N) 原地压缩 + 零 GC 重入安全暂存交换），并保留 100% 向后兼容的 `PoolManager` / `PoolSpawnLease` / `GenerationalLruCache` / `GenerationalResourceLeaseTable` 公开契约。
- **Layer 3 `ZeroEngine.Pool.Addressables`**（`ZE_POOL_ADDRESSABLES` 条件编译，0 UniTask / 0 Odin / 0 DOTween）：提供 `ResourceOwnerHandle`、`ResourceOwnerRegistry`（显式/祖先/租约归属边界、迟到回填迁移与 O(1) 退休）、`AddressableCloneLease`（共享/上下文句柄分离与次帧退出安全释放）、`AddressableResourceCache<T>`（4 阶段原子批卸载、保留拥有者与 `PlayerLoop` 对齐重载屏障）。

### 2.22.0 / 2.22.1 · 零 GC 分配断言工具与零闭包定时调度
- 新增 `ZeroEngine.Testing.Allocations`（`autoReferenced: false`，仅测试程序集显式引用；`2.22.1` 移除 `UNITY_INCLUDE_TESTS` 约束以避免消费方 EditMode/PlayMode 编译期漂移）：提供基于 `ProfilerRecorder("GC Allocated In Frame")` 且带 `N`/`2N` 正负对照自校准的 `AllocationProbe`、`AllocationAssert.Zero/AtMost` 与 `AllocationReport`，替代 Unity 6 Mono 下恒返回 0 的 `GC.GetAllocatedBytesForCurrentThread()`。
- `ManagedTimerScheduler` 新增 `EnsureCapacity(int)` 容量预热与零闭包泛型重载 `Start<TState>(..., TState state, Action<TState> onNotify, ...)`（`where TState : class`），在稳态启动/到期/取消路径下消除闭包分配并在结算后清空状态引用。

## 包含模块

### 受控角色的横向运动与移动平台随行

2D 角色可设置 `ActorMotionState.MotorDrivenX = true`，由角色指令、技能和显式冲量决定可延续的横向速度。碰撞产生的位移保持不变，墙面可以减速或挡停角色。物理求解后的横速不能超过原有同向速度，也不会反向弹出；时间缩放为 `0` 时冻结态同样会清零受推横速且保留 `WorkspaceVelocity`。默认关闭，空间模式和纵向速度保持原有行为。

移动平台随行通过 `ActorMotionState.SetPlatformVelocity` / `ClearPlatformVelocity` 与 `ShouldWriteBodyVelocity` 实现参考系解耦（不修改 Transform 父子级，不依赖碰撞体摩擦）：`WorkspaceVelocity` 与 `CurrentVelocity` 始终保持角色相对平台速度，仅在写回刚体时叠加平台世界速度，在 `ObserveBodyVelocity` 时无回弹地扣除平台速度（撞墙不会产生反向残速，且与 `MotorDrivenX` 正交兼容）。向上起跳或施加正向纵向冲量、进入冻结（`timeScale <= 0`）、启用全速覆盖或活动休眠时自动脱离随行；未主动起跳时，上升或旋转平台产生的被动向上推速会被 `SetPlatformVelocity` 识别并重基线，不触发掉随行死循环，也不二次叠加平台纵速，超出被动包络的外部直写上抛仍正常脱离。2D 侧提供：
- 平台驱动：`IActorPlatformVelocity2D`、`KinematicPlatformVelocity2D`（提供 `Ensure` / `MovePosition` / `MoveRotation` / `StopLinear` / `StopAngular` / `StopAll`，默认对齐 `RigidbodyInterpolation2D.Interpolate` 并提供末步保活）与 `ActorPlatformUtility2D`（`SamplePointVelocity` / `TeleportBodyImmediate` / `StopKinematicLinear` / `StopKinematicAngular` / `StopKinematicBody`）；
- 承重接触与随行跟踪：`ActorPlatformSupport2D`（按碰撞体汇总 `normalImpulse` 并冲量加权取承重点、零冲量最高点回退、单向平台 `HasDisabledContact` 守卫与物理体对齐的最近射线回退）与 `ActorPlatformCarryTracker2D`（统一管理承重碰撞体、急降窄射线续跟与反序物理步内宽限 `HasCarryForCurrentStep`，已直接内置于 `ActorMotor2D.SyncFromBody(bodyCollider, supportMask)` / `SyncPlatformCarry(bodyCollider, supportMask)`）；
- 调度：`ActorPlatformCarryScheduler2D` / `IActorPlatformCarryRider2D`（`[DefaultExecutionOrder(2000)]` 后置物理步统一同步，彻底消除角色与 DOTween/移动平台的实例化顺序竞态）。

使用 `ActorMotor2D` 时可直接调用零胶水入口 `SyncFromBody(bodyCollider, supportMask)` 与 `SyncPlatformCarry(bodyCollider, supportMask)`（保留手工传参重载）。自定义驱动（如项目自带 `Movement` / 传感器）只需组合 `ActorMotionState` + `ActorPlatformCarryTracker2D` + `ActorPlatformSupport2D` 并注册至 `ActorPlatformCarryScheduler2D`，无需手写接触排序、单向过滤或反序宽限逻辑（内置 `1e-4` 浮点容差，静止零写回）。只在控制端使用。解冻调用 `HandleTimeScaleChanged` 时遵循既有契约：由宿主按冻结前时域传入恢复后的观测速度。需要保留的冲量通过运动内核输入，自然滑行的刚体继续使用默认模式。

### Core (核心)
- `Singleton<T>` - 非持久单例基类
- `MonoSingleton<T>` - Singleton 别名
- `PersistentSingleton<T>` - 跨场景持久单例
- 退出期间的迟到访问不再新建持久单例；销毁重复实例不会清除仍存活的拥有者。
- `EventManager` - 事件总线系统
- `GameEvents` - 预定义事件常量
- `ServiceRegistry` - 类型化服务注册；SubsystemRegistration 时自动清除旧场景实例

### Pool (对象池)
- `ZeroEngine.Pool.Core` - 纯 C# 无引擎依赖内核（`IntrusiveLruIndex`、`PoolSlotTable<TInstance>`、`PoolBucketTable`、`PoolEvictionPlanner`）
- `ManagedObjectPool` - 可实例化零 GC Unity 对象池内核（支持分类容器、前/后置销毁校验、内存压力裁剪与诊断快照）
- `PoolManager` / `PoolSpawnLease` / `IPoolable` / `IPoolLifecycle` / `PoolType` - 向后兼容对象池管理器与代次安全租约
- `ZeroEngine.Pool.Addressables` - 可选 Addressables 集成层（`ResourceOwnerRegistry`、`AddressableCloneLease`、`AddressableResourceCache<T>`）

### Utils (工具)
- `ZeroLog` - 统一日志系统
- `ZeroLogChannel` - 可注入 sink、等级过滤和结构化 entry 的实例日志通道
- `DebugUtils` - 条件编译调试工具
- `DateUtils` - 时间戳/格式化工具
- `CompactNumberFormatter` - 计数、伤害等大型数值的紧凑显示
- `ZeroEase` - 35 条标准缓动曲线枚举
- `ZeroTween` / `ZeroTweenScheduler` / `ZeroEaseEvaluator` - 零外部依赖、零 GC 原生缓动调度器（内置 `CanvasGroup`/`Transform`/`RectTransform`/`Graphic` 零闭包扩展、`TimeControlLocator` 时域倍速联动、`UnityEngine.Object` 销毁安全与 EditMode 确定性步进）
- `UIUtils` - UI 工具（基于原生 `ZeroTween` 淡入淡出）

### Performance (性能)
- `ZeroGC` - 零 GC 统一入口 API
- `ListPool<T>` - List 对象池
- `DictionaryPool<K,V>` - Dictionary 对象池
- `StringBuilderPool` - StringBuilder 对象池
- `PooledList<T>` - IDisposable List 包装器
- `PooledDictionary<K,V>` - IDisposable Dictionary 包装器
- `FormattedValueCache` - 格式化值缓存

### Device (设备能力)
- `UnityDeviceCapabilities` - 采集 Unity 报告的平台、CPU、GPU、内存和图形能力。
- `DevicePerformanceProfile` - 使用各项目配置的匹配规则、权重和档位评估设备。
- `ZeroEngine.Device.Formula` - 安装 Formula 时可用的设备评分提供器。

[配置与接入示例](Runtime/Device/README.md)

## 快速使用

### 紧凑数字显示

窄版 HUD 和战报可以用 `CompactNumberFormatter.Format` 显示数值。千以上使用 `K`、`M`、`B`、`T`，更大的值使用科学计数法。最多保留两位小数，小数分隔符和负号遵循调用者指定的区域格式。

```csharp
using System.Globalization;
using System.Numerics;
using ZeroEngine;

string damage = CompactNumberFormatter.Format(273_654L, CultureInfo.InvariantCulture); // 273.65K
string localized = CompactNumberFormatter.Format(1_240L, CultureInfo.GetCultureInfo("de-DE")); // 1,24K
string counter = CompactNumberFormatter.Format(BigInteger.Pow(10, 400), CultureInfo.InvariantCulture); // 1E+400
```

紧凑字符串供界面显示。玩法计算、存档和完整数值提示使用调用者持有的原始数值。

### Singleton
```csharp
using ZeroEngine;

public class GameManager : Singleton<GameManager>
{
    protected override void OnSingletonAwake() { }
}

public class AudioManager : PersistentSingleton<AudioManager>
{
    // 跨场景持久化
}
```

### EventManager
```csharp
using ZeroEngine;

// 订阅
EventManager.Subscribe<int>("Score", OnScoreChanged);

// 触发
EventManager.Trigger("Score", 100);

// 取消订阅
EventManager.Unsubscribe<int>("Score", OnScoreChanged);
```

### PoolManager
```csharp
using ZeroEngine.Pool;

// 生成
var bullet = PoolManager.Instance.Spawn(bulletPrefab, pos, rot, PoolType.Projectiles);

// 回收
PoolManager.Instance.Despawn(bullet);
// 或
bullet.Despawn();

// 代次安全租约（2.4.0）：同一代次幂等归还，不误伤回池后再借出的新调用方
var lease = PoolManager.Instance.SpawnLease(bulletPrefab, pos, rot, PoolType.Projectiles);
if (lease.IsCurrent) lease.Dispose();
```

### ZeroGC
```csharp
using ZeroEngine.Performance;

// 自动归还 List
using var list = ZeroGC.GetList<int>();
list.Add(1);

// 格式化缓存
string hp = ZeroGC.CacheFormattedValue("hp", 100, v => $"{v} HP");
```

## 条件编译

| 宏 | 触发条件 | 影响 |
|----|----------|------|
| `UNITASK_ENABLED` | 安装 UniTask | PoolManager 异步预加载 |
| `ADDRESSABLES_ENABLED` | 安装 Addressables | PoolManager 异步生成 |
| `ENABLE_INPUT_SYSTEM` | 安装 Input System | UIUtils 输入检测 |

## 依赖

- 无外部依赖 (可选: UniTask, Addressables, Input System)

## 许可

ZeroGameStudio Internal Use

WeightedSelection provides pure weighted interval selection and a rank-count-independent logarithmic luck curve. Callers supply stable candidate order and a unit sample in [0,1); invalid or empty weight pools fail without consuming fallback randomness.

### Timing (2.6.0–2.7.2)
- `ManagedTimerScheduler` - 紧凑数组式代次安全托管计时器调度器（零分配热路径、支持重入取消、分域时钟与 2.7.2 `Advance` 局部步进）。

### Core Contracts (2.7.0)
- `IFocusNavigationHost` - 跨包焦点导航挂起/恢复抽象契约（解耦 `InputHints` 与 `UI` 焦点域）。

### Entity Lifecycle & Death Pipeline (2.8.0 / 2.9.0)
- `ZeroEngine.Entity.EntityHost<TComponent, TDeathContext>` / `IEntityLifecycleHost` / `IEntityLifecycleListener` / `IEntityDeathCallbacks<TContext>` (2.9.0) - 纯 C# 组合的实体生命周期与组件唯一写权宿主，提供 `EntityLifecyclePhase`、8B `EntityLifecycleIdentity(ActivationGeneration, LifeEpoch)`、`EntityHostSnapshot`、单调 `HostInstanceId`、隔离监听派发、防重入 `TickLogic/TickPhysics`（支持 `IEntityTickableComponent` 及零分配 `Action<TComponent>` 委托重载，含存活过滤双索引清理）及零 GC 池化循环。
- `ZeroEngine.Entity.EntityComponentRegistry<TBase>` / `IEntityTickableComponent` - 按类型与接口能力查询的实体组件容器及确定性 `LogicUpdate`/`PhysicUpdate` 调度；2.9.0 `ByType` 返回缓存只读视图，迭代期同类型替换延后下轮生效。
- `ZeroEngine.Entity.EntityActivationLifecycle` - 单调激活代次与先失效代次再 LIFO 幂等清理的失活生命周期；2.9.0 复用内部暂存列表消除池化循环拆箱/数组分配。
- `ZeroEngine.Entity.DeathLifecyclePipeline<TContext>` / `DeathRecoveryToken` - 重入保护的 4 阶段濒死拦截/同步恢复窗/复活复检/单次确认死亡状态机，2.9.0 新增 `DeathLifecycleOutcome.Cancelled` 与代次夹心保护的可选 `isExecutionValid` 归属复验。

### Throttled Resource Cleanup Gate (2.13.0)
- `ZeroEngine.Performance.ThrottledResourceCleanupGate` - 纯 C# 单调时钟清理门控（`Request` / `TryBegin` / `Complete` / `Reset`）：合并重复的 `UnloadUnusedAssets` 等清理请求，强制单次在途、成功后冷却、最大延期兜底与紧急内存压力放行，失败时保留待处理状态。单测：`ZeroEngine.Tests.Editor.ThrottledResourceCleanupGateTests`。

## v2.15.0 — Bounded Log Guard & Generational Resource Leases

- Added `ZeroEngine.Diagnostics.BoundedLogGuard` (opt-in Player log/exception signature budgeting, UTF-8 byte/char caps, and DAG-safe `AggregateException` summaries).
- Added `ZeroEngine.Pool.GenerationalResourceLeaseTable<TKey>` and `DeferredResourceReleaseQueue<TResource>` for generation-fenced demand leases and next-frame deferred handle release.

## v2.18.0 — 2D Platform Ignored-Collision Filtering, Targeted Carry Strip & Arena Containment

- `ActorPlatformSupport2D` (`ZeroEngine.Actor.Physics2D`):
  - `TryRaycastSupportingCollider` now skips foreground colliders ignored via `Physics2D.GetIgnoreCollision` or `Physics2D.GetIgnoreLayerCollision` (with overflow retry), while preserving occlusion by solid non-ignored foregrounds.
  - Added `TryGetPhysicsBodyBounds(Collider2D, out Bounds)` aligned to the attached `Rigidbody2D.position`.
- `ActorPlatformCarryTracker2D` & `ActorMotor2D`:
  - Exposed `StepStartCarriedCollider` and added `ClearCarryForCollider(...)` to strip live carry or step-start grace owned by a specific platform collider (with `stripBodyVelocity: false` support for externally simulated / replay hosts).
- `SpatialSensor2D`:
  - Added reusable `RaycastRespectingIgnored` helpers (skipping self, ignored colliders/layers, and optional disabled one-way contacts with overflow retry) and wired ceiling, front/back wall, and ledge-ahead probes to them.
- `ActorContainment2D` (`ContainmentBreachEdges2D`, `ActorContainmentConfig2D`):
  - Added Odin-free 2D rectangular arena containment helpers: local-to-world bounds projection, multi-edge breach detection, outward-only velocity stripping, strict `floorTolerance`-preserving safe-history & placement checks, bounded full-span obstacle-free search, and overflow-safe fail-closed Physics2D overlap filtering.

## 2.19.0 candidate · Scoped module connections

`ModuleConnections` borrows typed providers. Optional assemblies declare static pair factories after assemblies load. A session offers either endpoint first, keeps its returned handles and disposes those handles when leaving. A conflicting provider or failed factory cannot silently replace an owner. Connections are disposed in reverse order. An individual factory must clean up any of its own partial work before throwing. Use one owner thread. The existing ServiceRegistry is unchanged.

## v2.21.0 — Build Distribution Metadata (`ZeroEngine.Build`)

- Added `ZeroEngine.Build.BuildDistribution`, `BuildDistributionSnapshot`, and `BuildDistributionChannels` (`Runtime/Build/BuildDistribution.cs`) — zero-dependency, thread-safe runtime reader for build-time distribution channel and feature flags baked into `Resources/<resourcePath>.json` (default `Resources/ZeroEngineBuildInfo.json`, configurable via `BuildDistribution.ConfigureResourcePath`).
- Replaces global `-extraScriptingDefines` channel macros so Local Release and Store/Steam Release builds share identical C# and IL2CPP compilation caches while failing closed to `local` with no enabled flags when the resource is absent or malformed.
- Includes `BuildDistribution.BeginTestOverride(...)` and `[RuntimeInitializeOnLoadMethod(SubsystemRegistration)]` `ResetCache()` for deterministic EditMode/PlayMode testing.

## v2.23.0 — Unified Build Edition Slicing & Storage Isolation (`ZeroEngine.Build`)

- Extended `ZeroEngine.Build` with `BuildEditionIds`, `BuildEditionProfile`, and `BuildStorageIsolation` (`Runtime/Build/BuildEdition.cs`, `Runtime/Build/BuildStorageIsolation.cs`), carried directly on `BuildDistributionSnapshot.Edition` via backward-compatible fields in `Resources/ZeroEngineBuildInfo.json`.
- Unifies build surface (`ContentBuildSurface`), edition ID (`full` / `public_demo` / `offline_demo` / `internal_preview`), optional experience profile address override, content-pack allowlist (`RestrictContentPacks` + `AllowedContentPacks`), storefront CTA target, and single-segment isolated save/preference storage (`BuildStorageIsolation`) without global scripting defines.
- Fails closed when `storageNamespace` or `experienceProfileAddress` is malformed or when target storage directories use symlink/junction reparse points, preventing demo/preview builds from falling back to production user data.
