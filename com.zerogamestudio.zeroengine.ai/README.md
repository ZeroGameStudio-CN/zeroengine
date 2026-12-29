# ZeroEngine.AI

AI 决策系统包，包含 FSM、行为树、效用 AI、GOAP 和 NPC 日程系统。

## 版本
- **当前版本**: 2.8.0

### 2.8.0 身份、生活、世界反应与可选表达

新世界由宿主分配独立标识、种子和版本。使用 `PopulationDirector.CreateCommunity` 从已核对的户籍模板、交通窗口和 `CivicRules` 生成。固定角色先占用岗位，普通人的语义与外观种子按稳定身份派生。姓名不能充当索引。用 `Person` 读取独立副本，用 `ConfirmWork` 和 `ConfirmLesson` 提交实际经历。同住、监护、已知亲缘、收养和婚姻分别核对。

新增的定向聘任工种可配置 `TradeRule.ByAppointment`。工种须复用公开工种已有的技能，并通过初始岗位、作者配置或明确接受聘任进入。它仍受资格、名额、班次与通勤约束，不参与普通居民的天赋、家传技能和自动择业抽样。更换公开工种目录会影响普通抽样，需要更新配置版本。

街道存档在完成一次逻辑步后用 `CaptureStreet` 取得。用相同布局版本、种子、行人顺序、感知条件与身份建立未发布的新实例，再执行 `RestoreStreet`。读回后从 `Incidents` 取回恢复的事件流，再连接生产者。未交付的事件由发布者保管。对话控制在存档前交还。行人离开街道走独立行程时用 `TryDepart` 释放占位，确实走回交接地点才调用 `TryReturn`。暂停的街面身体不参与感知、交谈和避让。

`PresentationSession` 每次场景重绑和读档都使用新的 epoch。表现端通过 `IResidentViewPort` 收到全量语义和释放消息，用 `PresentationReader` 过滤旧任务。外观组合、资源版本与动作资产归表现端。表现消息 0.1 的人物号是十进制字符串，固定角色键与生成种子互斥。传输层须保留 null 和严格校验字段。请勿把视图反馈当成交易、移动或伤亡回执。

`ClimateDirectory` 持有区级连续条件。按环境、持物、室内外和危险变化的时间边界调用 `WeatherResponse.Update`。保留 `WeatherMemory`，由物品与通行方确认实际防护和屋檐占用。`RegionalMarket` 只管理询价与有效预留，实际资源交割由宿主在 `TrySettle` 内提交。`ServiceRights` 在换班、停业与经营权交接期间保留未清义务。事件与待办保存时同时捕获 `IncidentInbox`、`IncidentAssignments`、观察者记忆和相应业务进度。

可选程序集 `ZeroEngine.AI.Advice` 单独引用。仅在获准的主动交谈中用 `ConversationChannel` 请求表达。拼接公开事实、核准语句和实际 UI 操作均由宿主负责。超时先回本地，结果不明时查询原回执。玩家积分由外部端口确认，不能写入游戏档。地区建议只接收汇总数据和可选编号，不接触玩家额度或个人服务。

#### 基础调用

继续使用 `ZeroEngine.AI.Life`，仅依赖标准库。配置中的天数、风险强度、容量与倾向均为游戏参数。以下三种用法可以独立启用。

- 只需要个人记忆时，给 `SocialHistory` 传入有向的 `SocialExchange`。事件号按世界顺序连续递增，同一事实的不同观察者各有一条记录。失败不占号。直接经历、目击和转述的证据等级不同，传言只能引起查证，纠正要引用仍有效的传言。持久债务和约定由业务账本保管。
- 需要离线推演时，用稳定人物、同住关系和有限地区、通道构造 `PopulationDirector`。用 `AdvanceTo(targetDay, dayBudget)` 在预算内推进，返回 false 时下一次继续同一目标。用 `Census` 对账，`Inspect` 查年龄、供给缺口与条件风险。区域负责人只提供招工邀请，家庭按成员资格和利益决定是否迁移。迁出、迁入在到达日同时入账。人口目标从不直接触发生死。
- 接真实账本时，建会话前为相应地区设置 `ReceiptsRequired`。每天提交一份完整的 `AdvanceSettledDay`，包括当天仍属出发地的在途人物。填入真实完工、已消费份额、床位权与护理结果。未吃的食物、补发的旧工资和申请中的护理不能充当当天回执。该区的交往由宿主通过 `Observe` 提交。核对事件身份后可把 `KnownPeople` 返回值叠加到感知条件，授权仍归业务方。未移交契约、财产或任务时先 `Hold`，不可动态增减名册的宿主关闭结构变化权限并关闭迁入。

重要交割在首日推进前调用 `RequireDelivery`，逐日消费完整的 `Pending` 批次，在业务账本提交后用原对象调用 `Acknowledge`。未确认时暂停后续日期。重载后从新实例取得未交批次，旧句柄失效。`TryEvent` 仅作近期诊断。身份档使用 `PopulationArchive.Capture` 与 `RestoreChecked`，须核对原世界、种子、作者策略和初始名册。旧版基础档仍可用 `Restore` 读取。切换会话前联合验证账本和其他业务数据。身份上限含已故档案，新生与关系容量不足时通过 `UnmetGrowth`、`FullSocialGraph` 和 `RetiredContacts` 报告。

#### 自愿互助与精确存读

`AidMember.Surplus` 从已到账的资金中扣除承诺支出、自用和预留。按真实可达的住户或交接小组调用 `PlanAid`，每组最多 12 人，每位志愿者至多送一份。只考虑同意、有资格、可到达且仍愿意的关系。用集合动态规划优先让更多人补齐缺额，其次考虑急迫度、等待时间与个人压力，最后考虑成本。没有完整解时，缺口继续保留。提议不会把钱、库存或人搬到现场。宿主在交付时复查控制权、同意、行程和物品，整批失败须保留原账，实际吃下后再提交次日生活回执。

原始 `Capture()` 用于内存交换。对于不能保证双精度数值逐位往返的 JSON 实现，使用 `PopulationArchive.Capture(world)` 后序列化，读取时在完整对象上调用 `Restore(session)`。连续量仅由 64 位整数载荷保存，身份和时点对应的占位字段必须为零。载体须能精确读写有符号 64 位整数。不要跨越会损失整数精度的中间格式。外部存档的版本、事务与完整性检查由存档所有者负责。

### 生活决策与街面观察

单独引用程序集 `ZeroEngine.AI.Life` 可在无场景环境使用 `ResidentNeeds`、`ActivityPlanner.ChoosePair`、`StreetEncounter.Predict` 和 `ContactEpisode`。时刻和相同地点出发的可行活动报价由宿主提供，饥饱变化按实际摄入份额确认。活动选择不占座、不支付，不把受理当成履约。每个稳定人物对保留自己的接触序列，损失只在宿主确认后记一次。

`SettlementSimulation.TickWithActors` 接收单独的主角和同行者身体。提供真实速度、表面编号和可视检查，视野外的角色不得被预判。停留者不因玩家路过而起身。使用 `TryApproach` 让行人到场后尝试占点。既有 Tick 与 TryAssignVisit 的单点输入、显式预留语义仍供其他消费者使用。联用时在宿主绑定同一世界钟与位置，勿重复推进。

### 世界事件模拟接口

`ZeroEngine.AI.Life` 无场景、战斗、事件总线或寻路依赖。这里使用的事实模型供独立验证，跨系统投递协议待事件发布方与接收方共同确认。战斗、治安、环境等事实由各自所有者提供。演出只读已决定的姿态和已确认的结果。

1. 会话持有一个有界的 `IncidentInbox`，通过 `Observe` 接收 `WorldIncident` 完整快照。按会话、事件号、修订消重，事件号不重用。容量不足显式返回 Full，先处理结束或失效，再由所有者确认连续退休水位。过期不代表获胜。不要在每帧新建快照。
2. 每位路人保留独立的 `WitnessProfile` 和 `WitnessResponse`。区域内的真实遮挡、声音衰减、关系和业务资格由 `IIncidentConditions` 给出。角色位置、朝向和当前控制权来自 `WitnessView`。听见不等于认出。仅按身份、性质、证据、可用行动与风险决策，内容键不决定动作。
3. 在事实、权限、位置、遮挡变化和 `NextReview` 时推进。持续显示只读 `ReactionIntent`，不重复发令。每个请求用会话、人物和序号去重。多人竞争时可用 `IncidentAssignments` 按服务位、到达时间、技能选择唯一候选。Pending 不算履约，真实业务确认后才 Resolve，拒绝后同步收回旧资格。
4. 地面行人可选用 `SettlementSimulation.EnableIncidents`、`RegisterWitness` 和 `SetWitnessAccess`。使用行人同一 20 Hz 时钟、步行图、入口和活动开放掩码。出口、遮蔽及侧让位置由地图配置。只有实际抵达才占用位置。固定岗没有可走路线时原地避险并报告阻塞。非地面行为由相应控制者决定。
5. 终态、撤回与视觉丢失分别处理，观察和恢复按人错开。收到 Replan 后按当前足点、承诺和时间窗重排，经当前控制者确认后结束。不得把人搬回出生点。跨存档恢复事件流、接管战斗角色和实际伤亡结算由宿主的事件发布者和业务服务负责。

- **依赖**: ZeroEngine.Core 2.9.0 及以上
- **可选依赖**: crashkonijn/GOAP

单个观察者可用 `WitnessResponse.Capture` 保存注意力、当前意向、阶段、复核时刻与已发序号。先由事实源还原事件，再用 `Restore` 验证会话、时间、身份、证据及伤员引用。恢复不派发业务，新的分配器也不接受旧分配器的回执。场景、整个事件流和外部未结任务的持久协议仍由双方对齐。

`ContactReading.Read` 按实际身体接触和相对速度区分回望、稳身与护货，主要靠近者来自法向速度投影。两人对冲或证据不足时保留双方或未知。听见动静不产生可识别当事人的证词。身体接近不能自动认定恶意、货损或赔款。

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
