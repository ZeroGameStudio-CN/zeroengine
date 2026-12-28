# ZeroEngine.AI

AI 决策系统包，包含 FSM、行为树、效用 AI、GOAP 和 NPC 日程系统。

## 版本
- **当前版本**: 2.5.2
- **依赖**: ZeroEngine.Core 2.9.0 及以上
- **可选依赖**: crashkonijn/GOAP

## 包含模块

### FSM (有限状态机)

编辑器扩展依赖 `com.zerogamestudio.zeroengine.editor-ui` 1.5.0 及以上。安装 Dashboard 后，从 `ZGS/工作台 → AI 决策 → FSM 工作台` 点击「打开 FSM 工作台」。项目工具也可直接调用 `FSMWorkbenchWindow.OpenWindow()`。使用 Git UPM 时，将 editor-ui 与 AI、Core 固定到同一测试提交。

- `StateMachine` - 状态机
- `IState` - 状态接口
- `StateBase` - 状态基类
- `StateTransitionPump<TState>` - 支持取消、单次 Exit 与实际转换所有权保护的同步切态泵 (2.4.0)
- `EntityLifecycleStateMachineBridge` - 连接 `IEntityLifecycleHost` 与状态机的生命周期桥接器 (2.4.0)

### BehaviorTree (行为树)
- `BehaviorTree` - 行为树
- `BTNode` - 节点基类
- `Sequence/Selector/Parallel` - 组合节点
- `Repeater/Inverter/Conditional` - 装饰节点
- `ActionNode/WaitNode` - 叶节点
- `Blackboard` - 黑板数据

### AI.Common (通用)
- `IAIBrain` - AI 大脑接口
- `AIContext` - AI 上下文
- `AIBlackboard` - AI 黑板
- `AIAgent` - AI 代理组件

### AI.UtilityAI (效用 AI)
- `UtilityBrain` - 效用 AI 大脑
- `UtilityAction` - 效用行动
- `Consideration` - 考量因素
- `ResponseCurve` - 响应曲线

### AI.GOAP (GOAP 桥接)
- `GOAPBridge` - GOAP 适配器
- `ZeroGOAPAgent` - GOAP Agent 包装

### AI.NPCSchedule (NPC 日程)
- `NPCScheduleController` - 日程控制器
- `ScheduleEntry` - 日程条目
- `ScheduleAction` - 日程行动

## 快速使用

### FSM
```csharp
using ZeroEngine.FSM;

var fsm = new StateMachine();
fsm.AddState("Idle", new IdleState());
fsm.AddState("Chase", new ChaseState());
fsm.SetState("Idle");
fsm.Update();
```

### BehaviorTree
```csharp
using ZeroEngine.BehaviorTree;

var tree = new BehaviorTree();
tree.Root = new Sequence(
    new CheckEnemyInRange(),
    new AttackEnemy()
);
tree.Tick();
```

### UtilityAI
```csharp
using ZeroEngine.AI.UtilityAI;

var brain = GetComponent<UtilityBrain>();
brain.AddAction(new IdleAction());
brain.AddAction(new PatrolAction());
brain.AddAction(new AttackAction { Priority = 0.8f });
```

### NPCSchedule
```csharp
using ZeroEngine.AI.NPCSchedule;

var controller = GetComponent<NPCScheduleController>();
controller.OnScheduleChanged += entry =>
    Debug.Log($"Now: {entry.Action.Name}");
```

消费项目通过 AI 黑板的 `BlackboardKeys.CurrentHour`、`CurrentDayOfWeek` 和
`CurrentSeason` 提供游戏时间。AI 包不直接依赖 World 包。

## 条件编译

| 宏 | 说明 |
|----|------|
| `GOAP_INSTALLED` | 基础程序集识别可选 GOAP 包 |
| `CRASHKONIJN_GOAP` | 独立 GOAP 适配程序集内自动启用第三方集成 |


## 2.1.0 shared combat tactics candidate

`ZeroEngine.AI.CombatTactics.CombatTacticsModel` is a host-driven, per-actor decision model.
Supply a capability profile, actor-local Now/Delta, native attack/charge/counter eligibility,
and observed threats. The decision returns input intents and an action reason; the host owns
perception, navigation, control authority, action execution, damage and resource accounting.
Profiles contain capabilities and sensing budgets, never game item grades. Reset the model
on control/actor lifetime changes. No frame loop, scene scan, future-attack oracle or global clock
is introduced. Precise input decisions can be stepped independently of high-level UtilityAI ticks.

`AIContext.TimeProvider` optionally supplies the actor clock for UtilityAI evaluation, action
durations and cooldown considerations. Its default remains Unity's scaled time. Hosts that use
an actor clock also pass that clock's delta to `IAIBrain.Tick`; the package does not own scheduling.

The base assembly references Core only. Optional crashkonijn GOAP implementation lives in
`ZeroEngine.AI.GOAP`, enabled only when its package is installed. `GOAPBridge.IsGOAPInstalled`
remains available in the base assembly. Existing project domain defines retain their adapters.
This candidate requires consumer compilation and behavior verification; it is not a release claim.

## Run decisions

A host can use `ZeroEngine.AI.RunDecisions.IRunDecisionStrategy` for decisions such as
choosing a route, selecting a reward, or spending resources. The default
`WeightedRunDecisionStrategy` reads the current ordered candidates and their weights.
Give each run or player its own seeded `System.Random`. A list choice and a binary
choice each consume one draw per attempt.

```csharp
IRunDecisionStrategy strategy = new WeightedRunDecisionStrategy(new System.Random(seed));
if (strategy.TryChoose(availableDoors, door => ScoreDoor(door, inventory), out var chosenDoor))
    TryInteract(chosenDoor);
```

Build candidates from current game state and keep the weight callback free of side
effects. The host validates the choice again before interaction or payment and
passes current state to the next decision. Combat continues through `CombatTacticsModel`.
Use `preserveFirstOnZero` for a host whose list decisions historically chose the
first candidate at zero total weight or a zero draw.

## 2.7.0 candidate · Local schedules and journeys

`SettlementSimulation` remains usable alone. `NpcJourneys` keeps a stable identity, home and logical route independent of a rendered instance. Register an immutable `NpcRoute` with strictly increasing stop times and continuous distances, seed an identity once, then call AdvanceTo with monotonic time. Read samples a position on demand. Capture with Now and restore against the same versioned route catalogue. During party control the host supplies the latest position. An optional world connection can publish time automatically.
