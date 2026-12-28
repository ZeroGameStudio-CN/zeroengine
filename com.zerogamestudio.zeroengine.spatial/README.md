# ZeroEngine Spatial

The package includes Pathfinding2D, FogOfWar and Hub Decoration.

## 1.2.2 · 寻路与摆放

- 单次和批量寻路共用路径筛选、指令校验和评分。先找有效完整路径，仅在允许时尝试部分路径。批量查询继续按请求位置返回结果，不替换当前路线。
- 平台边缘的上下通行共享出口几何检查，起跳和下落仍分别检查净空。传送落点的横向、纵向截面采用同一套相交计算。
- 家园编辑器统一轨道、区域和台面的摆放操作。重复点击同一摆件不会产生历史条目。图层合成按 ID 排序，校验保留文档顺序，两者都先处理父摆件并保留无法排序的条目供诊断。

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.pathfinding2d -->

# ZeroEngine.Pathfinding2D

2D 平台寻路系统，为 2D 横版平台游戏提供智能跳跃寻路能力。

## 版本

- **版本**: 1.9.0
- **依赖**: Unity Physics 2D、Tilemap 内置模块；图生成器直接支持 `TilemapCollider2D`，无需消费者补齐隐藏依赖。

## 概述

该系统通过扫描场景中的平台碰撞体，自动生成平台节点网络（Point Graph），并计算跳跃链接（Jump Links），让 AI 角色能够智能地在多层平台之间跳跃寻路。

## 特性

- **自动平台检测**：扫描 Collider2D 生成平台节点
- **智能跳跃链接**：基于抛物线物理计算跳跃可达性
- **连边候选裁剪** (v1.7.1+)：按跳跃、下落与单向平台下穿范围查询保守候选，再按原节点顺序运行相同轨迹判定；`CandidatePairChecks` 可观测实际候选工作量，不改变移动范围或跳跃规则。
- **预算分帧连边** (v1.7.1+)：`GenerateJumpLinksIncrementally(budgetMilliseconds)` 返回主线程迭代器；调用者在每次 `MoveNext()` 后等待下一帧，保持几何体和配置不变，并持有 `BeginBuild` 事务，完成后 `CommitBuild`，取消时先释放迭代器再 `CancelBuild`。预算在候选之间检查，单条轨迹不可中断；计时只累计 CPU 步骤，不计帧等待。同步接口保持原行为。
- **A* 寻路**：内置 A* 路径搜索算法
- **MoveCommand 系统**：将路径转换为具体移动指令
- **编辑器可视化**：在 Scene 视图实时预览节点和链接
- **调试可视化系统** (v1.3.0+)：运行时 Gizmo 绘制完整路径轨迹（含跳跃抛物线）
- **空间索引加速** (v1.1.0+)：使用 SpatialGrid2D 将节点查询从 O(n) 优化到 O(k)
- **最近节点搜索上限** (v1.8.1+)：大半径或无限半径的查询直接扫描已有节点，避免部分路径回退逐圈搜索大量空网格。
- **同平台快速路径** (v1.1.0+)：起终点在同一平台时跳过 A*，直接生成 Walk 指令
- **路径验证与回退** (v1.1.0+)：检测路径过期/目标移动/偏离，A* 失败时返回部分路径
- **不可变搜索快照** (v1.7.0+)：一次事务只发布一个图修订，异步结果可可靠拒绝旧图回调
- **可替换搜索后端** (v1.7.0+)：默认 managed 二叉堆实现，无任何商业插件依赖；消费者可在自己的叶子程序集注入后端
- **身体安全落点与转换锚点** (v1.7.0+)：每个平台段（包括 direct Tilemap span）生成 body-safe landing 节点；physical transition anchor 独立用于 Fall/DropDown 路由
- **高度转换索引** (v1.7.0+)：按实际 X 区间查找高度转换，不在图生成阶段用固定 8m 高差截断，最终跳跃/下落限制仍由 JumpLinkConfig 执行
- **2D 表面/偏移落点求解器 `SurfacePlacement2D`** (v1.9.0+)：主线程零分配的通用刷怪/召唤/偏移落点求解器，与 `TeleportLanding2D` 并列，支持真实体型贴地、复合碰撞体分层、同层连通平台防穿薄地面/防越墙偏移、多点互不重叠分配与已实例化刚体贴地修正。
- **精确 C-space 对称瞬移落点模型 `TeleportLandingModel2D`** (`spatial` v1.2.0+)：纯双精度 2D 闵可夫斯基构型空间 + 固定结构意图 + 严格对称单调垂直分解可达性（`Reachable(A, B) == Reachable(B, A)`）零 GC 通用瞬移求解器，适用于横版平台、动作肉鸽、类银河城与俯视角 2D 游戏的追击、闪现、突进与传送。

## 核心组件

### TeleportLandingModel2D (`spatial` v1.2.0+)

通用零 GC 2D 瞬移落点求解器，统一判定 $\text{Accept}(B) = \text{Placement}(B) \wedge \text{Intent}(A^*, Q, B) \wedge \text{Reachable}(A^*, B)$：

- **精确 2D C-space（`TeleportCspaceGeometry2D`）**：直接读取真实 `Collider2D` 形状（多边形、圆角盒 `edgeRadius`、胶囊、圆、`CompositeCollider2D` Polygons & Outlines）并在双精度局部坐标系计算精确闵可夫斯基和 $K = O \oplus (-S_b)$。
- **结构落点 $Q$ 确定性与 fail-closed 容量守卫**：KKT 活跃集单次展开（$O(1)$ 代际标记去重与配对工作量上限）+ 顶-K 候选保留 + 全分隔障碍确定性展开 + 最终 `float32` `Vector2` 量化复核，容量或预算溢出时严格 fail-closed（`GeometryOverflow` / `BudgetExhausted`）。
- **严格双向对称可达性**：`IsSymmetricMonotoneReachable(A, B) == IsSymmetricMonotoneReachable(B, A)`，原生支持连续多阶梯台、贴墙目标、接触间隙与圆角/窄缝双方向净宽门禁，并精确拦截跨楼层、斜底空腔与独立零厚度 Outline 挡板。
- **跨游戏通用配置（`TeleportLandingQuery2D`）**：`highestCentreY` 支持 `float.PositiveInfinity`（无高度上限，适用于俯视角或自由闪现）；`allowMirroredHorizontalSide` 控制主侧被堵时是否允许镜像到目标另一侧；提供 `TryResolve`（纯计算）与 `TryResolveAndSet`（原子提交并保留 Z 轴，失败自动还原原姿态）。

~~~csharp
var query = new TeleportLandingQuery2D(
    targetPosition: targetPos,
    preferredOffset: new Vector2(-1.2f, 0f),
    maximumDistance: 9.6f,
    clearance: 0.02f,
    highestCentreY: float.PositiveInfinity,
    blockingMask: blockingLayers,
    solidTerrainMask: solidLayers,
    nonExemptTerrainMask: specialBlockingLayers,
    boundary: roomBoundary);

if (TeleportLandingModel2D.TryResolveAndSet(root, body, in query, out var result))
{
    // 已原子提交安全落点 result.RootPosition
}
~~~

两项入口均须在 Unity 主线程同步调用（预热后 `TryResolve` 及 `TryResolveAndSet` 成功/常规重叠拒绝路径均无托管分配；求解阶段具备不可重入守卫）。

### TeleportLanding2D

以角色真实的 Collider2D 形状寻找安全的二维瞬移落点。可独立使用，搜索在角色所在的物理场景内进行。调用方传入阻挡层、搜索距离和可选房间边界。

- TerrainMask 保证附近的落点修正留在请求位置所在的一侧。RequiresLineOfSight 为 true 时，出发点和落点之间还必须无遮挡。
- 允许跨层时设置 RequiresLineOfSight 为 false，搜索仍检查落点和身体是否重叠。
- 如需单独保护向下的武器瞬移，可设置 DownwardFloorMask。可用半平面约束保留面向或目标侧。
- TryFind 返回附近可用位置并恢复角色的原姿态。TrySet 用当前物理状态复核、写入 XY 并保留 Z。移动失败会恢复原姿态。

~~~csharp
var options = new TeleportLandingOptions2D(solidLayers, boundary: roomBoundary);
var policy = new TeleportLandingSearchPolicy(
    maximumDistance: 2f, terrainMask: solidLayers, requiresLineOfSight: requireClearPath);

if (TeleportLanding2D.TryFind(root, body, requested, options, policy, out var landing, out _))
    TeleportLanding2D.TrySet(root, body, landing, options, out _);
~~~

两项操作都在 Unity 主线程执行。对于延时传送，在真正移动前以最新地形和身体状态重新检查遮挡与落点。

### SurfacePlacement2D (v1.9.0+)

主线程零分配的二维表面、偏移与贴地落点求解器，无需预先激活或移动真实碰撞体，即可按声明体型（`SurfaceBodyFootprint2D`）求解安全位置。与 `TeleportLanding2D` 互补，适用于刷怪、额外刷怪分散、召唤物落点与出场贴地修正。

- `TryResolveSurface`：按 `GroundMask`、`ClearanceMask`、可选 `ScopeRoot`（房间隔离）和 `SearchBounds` 锁定出生点所属楼层（支持 `CompositeCollider2D` 多层与斜坡），沿同层连通表面二分逼近最近净空位置。
- `TryResolveOffset`：确定性求解偏移落点，支持 `PreserveOriginElevation`（同层保高、遇上坡抬升、绝不下穿薄地面、绝不跨坑或穿薄墙）、`SnapToSurface`（向下投影贴地，可通过 `AllowOverheadFloorRecovery = false` 禁止吸附到头顶平台）与 `FreeClearance`（飞行/无地面模式），并支持自定义 `Predicate<Vector2>` 占位校验。方向偏好由调用方通过 `PreferredDirection` 传入，ZE 内部不依赖任何随机源。
- `ResolveMultipleOffsets`：围绕同一原点一次分配多个满足 `MinimumSeparation`、同层、无墙体阻挡的互不重叠落点。
- `TrySeatBoxOnSurface`：为已实例化的 `BoxCollider2D` 计算贴地或脱离埋地的垂直修正量。

~~~csharp
var options = new SurfacePlacementOptions2D(allPlatformMask, solidMask, solidMask, scopeRoot: room.transform, searchBounds: roomBounds);
var policy = new SurfaceOffsetPolicy2D(
    heightMode: SurfaceOffsetHeightMode.PreserveOriginElevation,
    desiredOffset: 3.0f,
    preferredDirection: rngDir);

if (SurfacePlacement2D.TryResolveOffset(physics, origin, SurfaceBodyFootprint2D.FromRadius(0.3f), options, policy, out var safePos))
    SpawnAt(safePos);
~~~



### PlatformGraphGenerator

扫描平台碰撞体，生成寻路节点网络。

```csharp
// 生成平台图
platformGraphGenerator.GeneratePlatformGraph();

// 需要在基础图之后继续增加 Jump/Fall/DropThrough 时，用一次事务原子发布
platformGraphGenerator.BeginBuild();
platformGraphGenerator.GeneratePlatformGraph();
jumpLinkCalculator.GenerateJumpLinks();
var snapshot = platformGraphGenerator.CommitBuild();

// 查找最近节点（使用空间索引加速）(v1.1.0+)
var node = platformGraphGenerator.FindNearestNode(position, maxDistance);

// 查找范围内节点（无 GC 版本）(v1.1.0+)
var results = new List<PlatformNodeData>();
platformGraphGenerator.FindNodesInRangeNonAlloc(position, range, results);
```

节点生成会为每个平台段（包括直接扫描得到的 Tilemap span）补充 body-safe landing Surface 节点，并将 physical transition anchor 与可站立的跳跃起点/落点分离。高度转换使用 X 区间索引；图生成不以固定 8m 高差过滤，具体可达性由 `JumpLinkConfig` 的跳跃/下落限制决定。

### SpatialGrid2D (v1.1.0+)

2D 空间网格索引，加速节点查询。

```csharp
// 自动在 GeneratePlatformGraph() 时构建
// 通过 PlatformGraphGenerator.SpatialGrid 访问

// 查找最近节点 O(k) 而非 O(n)
var nearest = spatialGrid.FindNearest(position, maxDistance);

// 查找范围内所有节点（无 GC）
var results = new List<PlatformNodeData>();
spatialGrid.FindNodesInRange(position, range, results);
```

### JumpLinkCalculator

计算节点之间的跳跃可达性，生成跳跃链接。

```csharp
// 生成跳跃链接
jumpLinkCalculator.GenerateJumpLinks();
```

**v1.1.0 更新**：表面节点也支持垂直下落链接生成（水平距离 <= 1.5 单位）。

**v1.7.0 更新**：`MaxHorizontalDistance` 按真实图节点的水平距离执行上限，比较仅额外允许 0.05m 容差。`SupportsMidairHorizontalSteering=false` 时，会保守拒绝在越过目标平台顶面前撞到其侧面的跳跃链接。

### Platform2DPathfinder

执行寻路请求，生成 MoveCommand 序列。

```csharp
// 请求路径
pathfinder.RequestPath(start, end);

// 获取当前移动指令
var cmd = pathfinder.GetCurrentCommand();

// 路径验证 (v1.1.0+)
var result = pathfinder.ValidatePath(currentPos, targetPos);
// result: Valid / Expired / TargetMoved / Deviated / NoPath

// 自动重新寻路 (v1.1.0+)
bool repathed = pathfinder.TryAutoRevalidate(currentPos, targetPos);

// 新的非写入式查询不会改变 CurrentPath；由角色在安全边界显式提交
var submission = pathfinder.SubmitPathQuery(
    new PlatformPathRequest(start, end, forceRequest: true));
if (submission.Kind == PlatformSearchSubmissionKind.Immediate)
    pathfinder.TryCommitPathQueryResult(submission.ImmediateResult);
```

### MoveCommand

移动指令数据结构，包含四种类型：
- `Walk`：行走到目标点
- `Jump`：跳跃到目标点（包含跳跃速度）
- `Fall`：自由落体
- `DropDown`：穿过单向平台下落

## 使用示例

### 在 PathfindingGraphUpdater 中集成

```csharp
// PathfindingGraphUpdater 会在房间初始化后自动调用
private void GeneratePlatformGraph()
{
    platformGraphGenerator.GeneratePlatformGraph();
    jumpLinkCalculator.GenerateJumpLinks();
}
```

### 在 AI 状态组件中使用

```csharp
public override void OnPhysicsUpdate()
{
    var cmd = summon.CurrentMoveCommand;
    if (cmd.HasValue)
    {
        switch (cmd.Value.CommandType)
        {
            case MoveCommandType.Walk:
                // 向目标移动
                float dir = Mathf.Sign(cmd.Value.Target.x - position.x);
                movement.SetVelocityX(speed * dir);
                break;

            case MoveCommandType.Jump:
                // 使用计算好的跳跃速度
                movement.SetVelocityY(cmd.Value.JumpVelocityY);
                movement.SetVelocityX(cmd.Value.JumpVelocityX);
                break;
        }
    }
}
```

## 配置

### PlatformGraphConfig

| 参数 | 说明 | 默认值 |
|------|------|--------|
| NodeSpacing | 节点间距 | 1.5m |
| EdgeInset | 边缘内缩 | 0.3m |
| GroundLayer | 地面层 | - |
| OneWayPlatformLayer | 单向平台层 | - |
| UseDenseNodes | 启用密集节点模式 (v1.1.0+) | false |
| DenseNodeSpacing | 密集模式节点间距 (v1.1.0+) | 0.75m |
| SpatialGridCellSize | 空间索引格子尺寸 (v1.1.0+) | 3m |

### JumpLinkConfig

| 参数 | 说明 | 默认值 |
|------|------|--------|
| MaxJumpVelocity | 最大跳跃速度 | 14 |
| MaxHorizontalDistance | 实际图节点水平距离上限（仅额外允许 0.05m 比较容差） | 6m |
| MaxJumpHeight | 最大跳跃高度 | 4m |
| GravityScale | 重力缩放 | 3 |
| SurfaceNodeVerticalFallMaxHorizontal | 表面节点垂直下落最大水平距离 (v1.1.0+) | 1.5m |
| SupportsMidairHorizontalSteering | 执行器不能持续修正水平速度时，拒绝会先撞到目标平台侧面的跳跃链接 | true |

### PathfinderConfig (v1.1.0+)

| 参数 | 说明 | 默认值 |
|------|------|--------|
| PathRequestInterval | 路径请求间隔 | 0.3s |
| PathExpireTime | 路径过期时间 | 2s |
| ArriveDistance | 到达判定距离 | 0.5m |
| WalkCommandArriveDistance | 普通 Walk 指令到达判定距离 | 0.25m |
| TraversalApproachArriveDistance | 衔接 Jump/Fall/DropDown 前的精确行走接近距离（与 WalkCommandArriveDistance 取更小值） | 0.05m |
| TargetMoveThreshold | 目标移动重寻路阈值 | 2m |
| PathDeviationThreshold | 偏离路径重寻路阈值 | 3m |
| AutoValidatePath | 启用自动路径验证 | true |
| AllowPartialPath | 允许返回部分路径 | true |
| SamePlatformMaxHeightDiff | 同平台快速路径最大高度差 | 0.5m |

## 依赖

- ZeroEngine.Core >= 2.0.0

## 版本历史

### 1.3.0 - 2026-01-18

**调试可视化系统**
- 新增 `PathfindingDebugger` - 运行时 Gizmo 可视化组件
- 新增 `PathfindingDebugConfig` - 颜色、尺寸、开关配置
- 新增 `PathfindingDebugGUI` - 运行时状态 GUI 面板（可选）
- 跳跃轨迹缓存 - `PlatformLinkData.JumpTrajectory` 和 `MoveCommand.JumpTrajectory`
- 轨迹预计算 - 链接生成时缓存抛物线轨迹点，避免每帧重算

**颜色编码方案**
| 颜色 | 移动类型 |
|------|----------|
| 绿色 | Walk 行走 |
| 黄色 | Jump 跳跃（抛物线） |
| 青色 | Fall 下落 |
| 蓝色 | DropDown 穿透平台 |
| 红色 | 完整路径预览 |
| 品红 | 路径终点 |
| 灰色 | 已完成路径段 |

**使用方法**
```csharp
// 添加 PathfindingDebugger 组件到寻路器同一 GameObject
var debugger = gameObject.AddComponent<PathfindingDebugger>();
debugger.Pathfinder = pathfinder;

// 可选：添加运行时 GUI 面板
var gui = gameObject.AddComponent<PathfindingDebugGUI>();
```

### 1.2.0 - 2026-01-18

**新增功能**
- 诊断报告系统 - `GenerateDiagnosticReport()` 输出详细平台图信息
- 跳跃链接诊断 - 输出跳跃尝试次数、失败原因分类
- Odin Inspector 支持 - 诊断按钮在 Inspector 中直接点击

**诊断报告内容**
- 扫描配置（中心、尺寸、层级）
- 扫描到的碰撞体列表（名称、类型、Bounds、Y范围）
- 节点按高度分布及 X 范围
- 链接统计（Walk/Jump/Fall/DropThrough）

### 1.1.0 - 2026-01-16

**新增功能**
- `SpatialGrid2D` - 2D 空间网格索引，将节点查询从 O(n) 优化到 O(k)
- 同平台快速路径 - 起终点在同一平台时跳过 A*，直接生成 Walk 指令
- 路径验证系统 - 检测路径过期、目标移动、偏离路径
- 路径回退策略 - A* 失败时返回部分路径
- 表面节点垂直下落链接 - 不再限于边缘节点

**性能优化**
- 空间索引加速 `FindNearestNode()` 和 `FindNodesInRange()`
- 新增 `FindNodesInRangeNonAlloc()` 零 GC 版本
- 密集节点模式配置选项

**新增配置**
- `PathfinderConfig` - 路径请求、验证、回退策略配置
- `PlatformGraphConfig.UseDenseNodes` - 密集节点模式
- `PlatformGraphConfig.SpatialGridCellSize` - 空间索引格子尺寸
- `JumpLinkConfig.SurfaceNodeVerticalFallMaxHorizontal` - 表面节点下落距离

**代码审查**
- 综合评分: 93/100
- 已修复: 移除未使用的缓存字段

### 1.0.0 - 初始版本

- 平台图自动生成
- 跳跃链接计算
- A* 寻路算法
- MoveCommand 指令系统

JumpLinkConfig.MaxJumpFlightTime defaults to 2 seconds. Set it to 0 for actor profiles that adapt to tall platforms; finite trajectories, velocity, horizontal speed, and collision checks still apply. JumpMovementHandler.CalculateJump exposes the same optional final argument. Consumers own actor capabilities and must use matching gravity and velocities for execution.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.fogofwar -->

# ZeroEngine Fog Of War

Caller-driven fog for XY worlds, independent of a game's actors, inventory, saves,
UI, object pool, clock and render pipeline. Unity 6000.6 is the initial target.

The 0.2.6 consolidation candidate declares Unity's built-in Tilemap module for
the Unity presentation adapter's direct `TilemapRenderer` support. The
engine-independent core remains free of Unity references. This is a candidate,
not a published release.

## Assemblies and ownership

- `ZeroEngine.FogOfWar`: engine-free explicit target registration, generation-stamped
  handles and synchronous current-position queries. No scene scanning or frame clock.
- `ZeroEngine.FogOfWar.Unity`: geometric line of sight, exploration memory,
  presentation-only Renderer/Canvas targets and a policy-driven compatibility scanner.
- Optional `com.zerogamestudio.zeroengine.fogofwar.urp`: camera-sized GPU masks and
  soft edges. Logical visibility stays on the CPU and never waits for GPU readback.

The game supplies solid segments/terrain meshes and owns collider selection, actor
identity, player exemptions, interaction policy, save envelopes and scheduling.
Hiding affects presentation only. It never disables actors, AI, collision or timers.

## Install

Pin a tested upstream commit through UPM; replace `<tested-commit>` with that hash:

```json
"com.zerogamestudio.zeroengine.fogofwar": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.fogofwar#<tested-commit>"
```

All ZeroEngine packages in a consumer should use its tested compatible commit set.
Add this package to the consumer manifest's `testables` only while running its tests.
Never ship a development machine's absolute `file:` dependency.

## Registered targets

```csharp
using ZeroEngine.FogOfWar;
using ZeroEngine.FogOfWar.Unity;

var sight = new SightPolygon2D();
var world = new VisibilityWorld();
var query = new VisibilityQuery2DBridge(sight);
var target = new PresentationVisibilityTarget2D(actorTransform, actorRenderers, actorCanvases);
var handle = world.Register(target);

// Caller publishes the current geometry and eye position, then updates presentation.
sight.Rebuild(eye, radius, facing, forwardExtension, solidSegments);
world.Evaluate(query);

// Pool return/despawn: release this registration's owned presentation state immediately.
world.Unregister(handle);
world.Dispose();
```

Registration is idempotent by target reference. Handles cannot remove another
world's target or a replacement in a reused slot. Each evaluation reads positions
again, including repeated calls within one frame. Callback removals take effect
immediately; callback additions are visited in the same call. Nested evaluation is
rejected, and adversarial callback registration churn has a bounded budget.
Exceptions propagate; the caller decides whether to stop/retry. `Dispose` releases
all targets even if a target's release throws. This is a single-threaded API.

Supply a complete graphic roster for each target and give each graphic one owner.
Moving/reparenting an anchor needs no notification. Replacing a graphic roster
requires replacing its registration. Authored disabled/externally suppressed state
is preserved; a target releases only the overrides it acquired. Do not combine the
registered path and `SceneVisibility2D` on the same graphics.

## Compatibility discovery

`SceneVisibility2D` retains synchronous scene discovery when a game cannot yet
provide complete registration/dirty notifications. Implement `VisibilityScenePolicy2D`
to identify primary/secondary owners, content components/layers, and optional canvas
interaction exceptions. Owner creation revisions must advance on construction,
including inactive objects. Return fresh positions and exemptions in policy queries.

It checks current parents/layers and invalidates apply-local answers after presentation
callbacks. The bounded ancestor path is optional per world and falls back for dense
roots. This path intentionally still pays for scene discovery; moving it into a package
does not make that cost disappear. Use registration where the lifecycle contract can
be guaranteed, and keep discovery for unregistered/dynamic legacy content.

In 0.2, `SceneVisibility2D.RegisteredVisibilityEnabled` opts into an incremental
graphic roster on Unity 6000.6. It bootstraps Renderer/Canvas membership once,
then consumes synchronous engine creation, destruction, component, layer and
hierarchy notifications. An ancestor dependency index refreshes only affected
ownership bindings; ordinary motion still reads current positions and sight.
Structural Transform and RectTransform type notifications cover sibling edits and
ancestor reparenting without per-Apply ancestor scans or TransformChangeDispatch
listeners. The warmed reader reuses its managed object list and disposes native
temporary arrays; no managed change array is returned.
Presentation callbacks drain changes before later graphics are evaluated. Inactive
pooled graphics remain registered, and disposal releases only owned overrides.

This version-qualified bridge uses internal `UnityEngine.ObjectDispatcher`
through an isolated reflection binding, with a linker preservation entry. Check
`RegisteredVisibilityActive` and `RegistrationUnavailableReason` in the actual
Player. Unsupported/stripped bindings, engine assembly changes or roster capacity
overflow retain synchronous compatibility discovery. The package default stays
off; each consumer must qualify its engine/platform before enabling it.
`RegisteredBootstrapQueries`, `RegisteredBindingResolutions` and
`RegisteredGraphicCount` expose roster maintenance without doing a diagnostic scan.

## Exploration and persistence

`ExplorationGrid2D` stores explored cells and last-observed terrain separately from
precise current sight. `SetCurrentSight` supplies sub-cell wall accuracy; `Reveal`
updates memory. `ExportRevealed` and `ExportRememberedTerrain` return neutral base64
payloads. The game owns IDs, schema versions, storage and migration. Validate those
before `TryRestoreMemory`; invalid payloads do not mutate state, and restoring memory
never restores current sight. Geometry updates do not reveal unseen changes.

`Upload` publishes RGBA8: explored / remembered solid / remembered edge / current sight.
Rendering can soften an edge without weakening authoritative sight tests.

## Verification

`ZeroEngine.FogOfWar.Tests.Editor` covers synchronous membership/callbacks, stale
handles, pool cleanup, allocation-free warmed core evaluation, sub-cell walls,
atomic memory restore, authored presentation state and assembly dependencies.

0.2.1 retains an ancestor index for inactive pool entries. Activation and reparent
notifications update cached participation; warmed snapshots skip inactive and known
non-content graphics without per-entry native active-state queries. Current sight
and positions still refresh on every Apply.

0.2.2 keeps ordering and active lists per scene root. Structural edits rebuild only
that root; stable snapshots visit its active entries. `LocalRosterUpdatesEnabled`
defaults to true inside the opt-in registered path; false retains the 0.2.1 roster
work for matched diagnostics. `RegisteredOrderEntries`, `RegisteredSnapshotEntries`
and `RegisteredFastRendererUpdates` expose actual work without a scene census.
Pure Renderer culling-override writes retain the current query results and consume
notifications at the next phase boundary. Canvas changes still invalidate and drain
synchronously before evaluating later graphics. Policy queries must remain pure.

`SceneStructureObserver2D.TryCreate` supplies disposable, synchronous GameObject,
Transform and RectTransform membership/hierarchy notifications for consumer-owned
presentation caches. Call `TryDrain` before reusing a cache, invalidate after any
callback that may change it, and dispose with the owner. Ordinary motion is not a
membership change. Unsupported or failed bindings return a reason; consumers must
retain their uncached policy. No POB type, storage, activation rule or gameplay
clock enters the package.

## Prepared sight and spatial segment queries (0.2.3)

`SightPolygon2D.PreparedIntersectionsEnabled` remains opt-in. The prepared path
merges the fixed 128-angle ring with sorted current endpoint angles, reuses only
the exact fixed-angle directions, and retains the existing ordered ray/intersection
calculations. `InputAngleCount` includes both sources; `UniformDirectionReuses`
reports actual fixed-direction reuse in the latest rebuild. Dynamic eye positions,
endpoints, silhouettes and tolerances remain current. The public `Intersect`
contract is unchanged.

`SegmentQueryIndex2D` is an optional caller-owned broad phase for a stable segment
snapshot. Call `Rebuild(segments)` whenever that snapshot changes, then
`TryQuery(min, max, reusableIndices)`. Successful queries return unique indices in
original input order, with conservative float-bound padding. Apply the original
exact geometric predicate to these candidates. An unsupported/non-finite query
returns false and clears the output; use the original full query as fallback.
The index owns only managed math data and has no scene, collider, actor or clock
references. Rebuild and query it synchronously under its owner's input lifetime.


## Synchronous scene object observations (0.2.5)

SceneObjectSnapshot2D observes only components explicitly registered by the caller.
TryCreate returns false when the qualified synchronous engine bindings are unavailable;
retain live reads in that case. Track returns an owner-bound handle; TryRead returns
current alive/active flags and world position. BeginObservation starts each synchronous
read sequence. Call Invalidate before and after any presentation callback or setter that
can change later participants, including reentrant reads. Untrack retired handles and
dispose with the owner. No cached observation survives the next sequence without draining
structure and GlobalTRS notifications; parent motion, activation, membership and pool
reparenting remain synchronous. Ordinary motion uses its separate transform stream.
The API never activates objects, changes transforms, discovers gameplay components,
reads storage, or chooses visibility. StateReads and SnapshotHits expose actual work;
no allocation-free or Player performance guarantee is implied by these counts.

### Activation without global motion tracking

For activation and hierarchy state, use `SceneObjectSnapshot2D.TryCreateActivation` and `TryReadActivation`. It subscribes only to structural changes and does not create a global motion queue. Continue to read moving positions live; `TryRead` from this factory also returns a live position. Begin each synchronous read sequence with `BeginObservation`, and invalidate before and after callbacks that can mutate observed state. Unsupported engines return false so callers can retain their live path. `TracksMotion` distinguishes this mode from the existing full observation factory.


## Consolidation dependency correction

The 0.2.6 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.

## Optional URP Presentation (`ZeroEngine.FogOfWar.URP`)

Merged from the former `com.zerogamestudio.zeroengine.fogofwar.urp` companion package in `0.3.0`. The `ZeroEngine.FogOfWar.URP` assembly (`SightMaskRenderer2D` + `SightMask.shader`) is gated via `versionDefines` (`com.unity.render-pipelines.universal` -> `ZEROENGINE_URP`) with original asset/assembly GUIDs preserved.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.hub-decoration -->

# ZeroEngine.HubDecoration (`spatial >= 1.1.0`)

Universal, game-independent 2D/3D hub & base decoration system designed for minimal game glue:

- **Unified Spatial Model**: fixed `Slot`, 1D `Track`, 2D/3D `Zone` (`HubZoneOrientation.FloorXZ` & `HubZoneOrientation.WallXY`), and parent-child `AttachedSurface` stacking with occupancy, bounds, budget, and stock validation.
- **Transactional Editing & Presets**: `HubEditSession` (Undo/Redo, preset save/load, dirty tracking) + UI-agnostic `HubDecorationEditorViewModel`.
- **Built-in Spatial UX & Shaders**: analytic GPU grid (`DefaultHubGridVisualizer` + `HubPlacementGrid.shader` supporting both FloorXZ and WallXY), 2-pass Fresnel Ghost hologram preview with smooth spring motion & landing bounce (`DefaultHubDecorationGhostPreview` + `HubGhostHologram.shader`), selection/slot highlighters, camera framing, and offscreen thumbnail cache.
- **Zero-Glue Themeable Runtime UI & InputSystem**: `HubDecorationEditorPanel` ships 3 layout skeletons (`BottomVisualDock` flagship workbench, `EditorialLeftScrim`, `DockedCard`), DI via `HubDecorationEditorServices`, and optional `HubEditorInputSystemShortcuts` (auto-binds to `HubDecorationEditorServices.DefaultShortcutPoller`). Games only supply palette/font (`HubDecorationEditorTheme`), catalog/room binding, and optional store/ownership adapters.
- **Festival Fusion & URP Surface Baking**: layered arbitration between personal decor and festival dressing (`FestivalHubLayerBridge` + `FestivalPresentationLeaseContributor`), plus dynamic warm-light/contact-shadow/snow-melt emitters (`HubUrpSurfaceInfluenceContributor`).
- **Host-to-Guest Multiplayer Sync Contract**: pure-C# `HubPresentationSnapshot` + bounded binary `HubPresentationSnapshotCodec` + `HubMultiplayerSyncCoordinator` (`HubAuthorityMode.RemoteReadOnly` / `GuestPending`); guests render the host's base with zero mutation to guest saves and zero-residue leave-revert.

Requires Unity 6000.6+, `com.unity.modules.ui`, and `com.zerogamestudio.zeroengine.editor-ui` 1.6.0+. Zero POB, Odin, Addressables, FishNet, Festival, Render.Urp, or Multiplayer hard dependencies—all cross-package bridges activate automatically via `versionDefines`.

## Assembly Boundaries

| Assembly | Responsibility | Activation / Hard Dependencies |
| --- | --- | --- |
| `ZeroEngine.HubDecoration.Core` | Pure C# (`noEngineReferences: true`): spatial descriptors (`Slot`/`Track`/`Zone`/`AttachedSurface`, `FloorXZ`/`WallXY`), `HubPlacementValidator`, `HubEditSession` (Undo/Redo/Presets), `HubDecorationEditorViewModel`, `HubLayerComposer`, `HubPresentationSnapshot` + `HubPresentationSnapshotCodec`, `HubPresentationAuthorityController` | Always on (zero Unity dependency) |
| `ZeroEngine.HubDecoration.Unity` | `IHubRoomBinding`, `HubRoomAnchorBinding`, `HubRoomAuthoringUtility`, `HubDecorationCatalogAsset`/`HubDecorationDefinitionAsset`, `IHubDecorationAssetLoader`, `IHubPresentationContributor`/`IHubPresentationLifecycleContributor`, incremental zero-residue `HubDecorationSession`, `HubDecorationRuntime`, `DefaultHubGridVisualizer`, `DefaultHubSelectionHighlighter`, `DefaultHubDecorationGhostPreview`, `DefaultHubDecorationCameraController`, `DefaultHubDecorationThumbnailProvider` | Core + UnityEngine |
| `ZeroEngine.HubDecoration.UI` | Themeable runtime workbench `HubDecorationEditorPanel` (`BottomVisualDock` / `EditorialLeftScrim` / `DockedCard`), `HubDecorationEditorTheme`, `HubDecorationEditorServices` | Auto (`com.unity.ugui >= 2.0.0`) + TextMeshPro |
| `ZeroEngine.HubDecoration.InputSystem` | Zero-config keyboard shortcuts (`HubEditorInputSystemShortcuts`: Undo/Redo, Move X/Y/Z, Rotate, Flip, Variant, Grid toggle, Remove, Overview, Cancel; respects TMP focus) | Auto (`com.unity.ugui >= 2.0.0` + `com.unity.inputsystem` + `ENABLE_INPUT_SYSTEM`) |
| `ZeroEngine.HubDecoration.Festival` | `FestivalHubLayerExtension`, `FestivalHubLayerBridge`, `FestivalCatalogEntryAssetResolver`, `FestivalPresentationLeaseContributor` | Auto (`com.zerogamestudio.zeroengine.rules >= 1.0.0` OR `com.zerogamestudio.zeroengine.festival >= 0.2.0`; presentation lease control at `rules >= 1.0.0` / `festival >= 0.5.0`) |
| `ZeroEngine.HubDecoration.RenderUrp` | `HubSurfaceInfluenceExtension`, `HubUrpSurfaceInfluenceCollector`, `HubUrpSurfaceInfluenceContributor` | Auto (`com.zerogamestudio.zeroengine.render.urp >= 0.13.5`) |
| `ZeroEngine.HubDecoration.Multiplayer` | Pure C# (`noEngineReferences: true`): `IHubSnapshotTransport`, `HubRemoteSnapshotReceipt`, `HubMultiplayerSyncCoordinator` over `EpochVersionedMirror<HubPresentationSnapshot>` | Auto (`com.zerogamestudio.zeroengine.multiplayer >= 0.10.0`) |
| `ZeroEngine.HubDecoration.Editor` | SceneView Slot/Track/Zone gizmos, catalog/room validator, non-destructive `ZGS > 工作台` preview panel | Editor + EditorUI |

## Minimal-Glue Host Integration

1. **Author catalog & room bindings**:
   - Create a `HubDecorationCatalogAsset` with `HubDecorationDefinitionAsset` entries (direct prefabs or async asset keys; attach `HubSurfaceInfluenceExtension` or game-specific extensions as needed).
   - Add `HubRoomAnchorBinding` to hub rooms (defining `Slot`s, 1D `Track`s, and `FloorXZ`/`WallXY` `Zone`s) or implement `IHubRoomBinding` on an existing hub room binding component.
2. **Initialize runtime & mount a room**:
   ```csharp
   HubDecorationRuntime.Initialize(catalog, layoutStore, ownershipProvider, assetLoader);
   // Compose personal + optional festival layer and mount incrementally with zero residue:
   session.ApplyComposition(composition, authorityMode);
   ```
3. **Open the built-in themed editor workbench (minimal game UI code)**:
   ```csharp
   var theme = HubDecorationEditorTheme.CreateBottomDockPreset(gameFont); // or CreateEditorialPreset / CreateDockedCardPreset
   theme.accent = gameAccentColor;
   var panel = HubDecorationEditorPanel.CreateRuntimeInstance(theme, ownsTheme: true);
   var services = new HubDecorationEditorServices
   {
       ActiveSession = session,
       WorldCameraProvider = () => Camera.main,
       MountedInstancesProvider = () => session.MountedInstances,
       // GridVisualizer, GhostPreview, SelectionHighlighter, CameraController, ThumbnailProvider,
       // and InputSystem ShortcutPoller all use built-in defaults unless overridden.
   };
   panel.OpenWithServices(viewModel, roomBinding, services);
   ```
4. **Festival fusion**:
   - Attach `FestivalHubLayerExtension` to festival definitions (`ZeroEngine.Festival`) and register `FestivalPresentationLeaseContributor` on `HubDecorationSession` so personal decor and festival props arbitrate cleanly (`Coexist` / `FestivalOverridesSlot` / `PersonalHidesFestival`) and suppress duplicate legacy scene-dressing layers automatically.
5. **Multiplayer host-to-guest readonly sync**:
   - Wire `HubMultiplayerSyncCoordinator` to your transport's `IHubSnapshotTransport` & peer-join snapshot pull.
   - Hosts publish monotonic `HubPresentationSnapshot` revisions; guests enter `HubAuthorityMode.GuestPending` -> `HubAuthorityMode.RemoteReadOnly` (read-only visitor banner, never mutates guest `IHubLayoutStore`); call `EndSession()` on leave to cleanly restore the guest's own hub.

## Verification

- **Pure `.NET` fast lane (~2–5s, zero Unity slots)**:
  - `dotnet test com.zerogamestudio.zeroengine.spatial/Tools~/PortableTests/HubDecoration.Tests.csproj`
- **Unity EditMode tests**:
  - `ZeroEngine.HubDecoration.Tests.Editor` (Core, Unity Diff session, async fence, Grid/WallXY, Ghost/Spring, UI/InputSystem, Festival bridge, URP surface-influence baking, and Multiplayer host-to-guest sync + leave-revert).
