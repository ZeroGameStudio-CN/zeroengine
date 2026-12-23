# ZeroEngine.Data

属性和 Buff 的通用运行时包。2.4.0 增加可按来源释放的属性规则，沿用 StatId、StatBlock、Buff 发放状态和存档合同。依赖 ZeroEngine.Formula。

在全新的 Unity 6000.6 项目中，UPM 会一并安装 Unity 的 NUnit 2.1.0，供当前签名 Formula 依赖的 Editor 测试程序集编译。

`RepeatedModifiers<T>` 保留 POB 已采用的只读 `ICollection<T>` 和稳定模板块复制合同。`StatSortLayoutCache<TModifier,TSource,TAdapter>` 只复用逐项引用和 Order 完全一致的排序排列，不缓存数值；首次排序使用当前运行时的真实 `List.Sort`。它有条目和引用槽上限，非线程安全，宿主须在世界或会话边界调用 `Clear()`。原 `StatKernel.Sort` 比较器入口不变。

## 属性合同

2.4.1 在切换上限转移目标时先更新两边的有效容量，再通知监听器。首次安装规则时，原有修正和当前边界使用同一轮计算。

2.4.0 增加按来源释放的当前值锁定与增益转移。对已经注册的 CurrentStat 调用
`stats.LockCurrent("actor.hp", 1, allowZero: true)` 或
`stats.RedirectGain("actor.hp", "actor.energy", maximum: false, ratio: 1)`，保存并在效果结束时释放返回的 IDisposable。
当前值模式支持固定值、上限、下限和只减不增。使用 `stats.LockCurrent("actor.hp", 1, StatCurrentLockMode.DecreaseOnly)` 时，普通写入受写入前的当前值与限制值约束，显式恢复可回到限制值。
`CurrentStat.IncreaseCurrent` 是增量写入，`CurrentStat.RestoreCurrent` 是显式状态恢复。`SetCurrent` 直接应用当前值规则。
转移可选增加、减少或两者。当前值转移按截断前的请求量计算。选 `StatCurrentGainFilter.DeltaOnly` 时，状态恢复仍留在来源属性并经过当前值规则。
上限转移默认保留生效前的修饰器，可通过 `StatMaximumTransferOptions` 将已有修饰器也纳入选定方向。选中的修饰器按来源的基数与计算顺序累积。生效后未选方向的修饰器继续影响来源上限。
移除原修饰器时撤销对应容量。目标沿用已配置的取值范围，当前值只在容量不足时下调。同一来源属性、同一通道的首条生效路线接收变化，转换后的变化直接写入目标。
只减不增的宿主应调用带写入前数值和写入类型的 `ResolveCurrent` 重载。
宿主可组合无引擎依赖的 `StatValueRules` 与 `StatModifierBaseline<T>`，继续使用自己的取整、存档和事件逻辑。

- `StatId` 提供稳定标识、比较、散列和 Unity 序列化。
- `Stat`、`CurrentStat` 和 `StatModifier` 处理数值、当前量、修正器及约束。
- `Stats` 持有运行时属性实例，`StatBlock` 提供按标识组织的作者数据。
- `StatController` 是已有的 MonoBehaviour 适配。项目自己的角色状态也可直接组合 `Stats`。

```csharp
using ZeroEngine.StatSystem;

var hpId = new StatId("core.max_hp");
var stats = new Stats();
var hp = stats.GetOrCreateAndInit<CurrentStat>(
    hpId,
    value => value.InitCurrent(100f, 100f, false));

hp.SetCurrent(75f);
var currentHp = stats.GetStat<CurrentStat>(hpId).CurrentValueInt;
```

## 标识规范化

`StatId` 沿用去除首尾空白与 invariant 小写的规则。null、空串和纯空白得到空标识。构造值、旧序列化 `_value`、默认值、比较与散列使用同一语义。

2.0.1 对已经规范化的 ASCII 标识复用原字符串。包含大写或非 ASCII 字符的输入继续使用原有 invariant 转换。序列化字段、属性数值及 Buff 合同保持兼容。

## Buff 合同

`BuffData` 描述效果，`BuffHandler` 持有一次应用的运行时状态，`BuffReceiver` 提供已有组件适配。项目通过 `IBuffStatTarget` 将修正器接到自己的属性所有者。

```csharp
using ZeroEngine.BuffSystem;

var handler = new BuffHandler(buffData, target);
handler.AddStacks(1);
handler.Tick(deltaTime);
handler.RemoveStacks(1);
```

`target` 由消费者提供，属性修正通过 `IBuffStatTarget` 的添加／移除入口进入已有状态。角色、装备和具体成长规则由消费者配置。

## 来源分组、生命周期与时钟内核

2.2.0 收敛 POB Data 2.1.0 的无引擎 `ZeroEngine.BuffSystem.Core`。`BuffStackState`、`BuffSourceGroup`、`BuffClock` 和 `BuffLifecycle` 提供来源层数、作用域移除、快照复制、时钟选择与代次；宿主持有数值、结算、存档与表现副作用。

2.6.0 新增 `BuffLifecycleMode`（`Default` / `SourcePersistent` / `ConsumableCharge`）、`BuffBoundary`（`NewCycle` / `Restore` / `HardReset`）、`BuffRefillPolicy` 与 `BuffGrantRegistry<TBuffKey, TGrantor>`：
- 统一管理来源所有权（Live 租约与 Seeded 恢复来源隔离，防止旧存档或已卸来源污染存活请求层数）、普通/持久双代次、`IBuffGrantLease` 幂等 `IDisposable` 租约（支持 `InstallationKey` 防重复安装泄漏）以及确定性的 `NewCycle` 消耗次数重填计划。
- `ZeroEngine.BuffSystem.BuffData` 新增 `LifecycleMode`（默认 `Default`），`BuffReceiver` 新增 `AcquireBuff`、`TryConsumeCharge`、`CaptureCharge`、`RestoreCharge` 与 `Transition(BuffBoundary)`，可直接把 `IDisposable` 租约交由装备、职业、天赋或 TCE 效果在卸载时释放，消除 `DelayOneFrame` / `RepeatOnNewRun` 补丁。

既有 `BuffHandler` 共用聚合层数和时钟算术，同时保留 `IBuffStatTarget`／`StatId`、时长覆盖、恢复、旧 signed count 算术及先过期后 Tick 的顺序。`StatBlock`、规范化标识与旧序列化不变。不为项目增加第二套属性或 Buff 兼容适配。

## 验证与采用

`BuffChargeState` 持有一次发放的 `Initialized` 事实和唯一的 `BuffStackState`。可见 Buff
借用该层数状态；卸载显示对象不清除次数，消费最后一层仍保留已发放事实。只有宿主的新局／
明确重置边界调用 `Reset()`。普通 Buff 的零层释放行为不变。
`Capture()/Restore()` 复制快照并在替换前校验，不读写文件、不重放效果；角色／来源身份、
存档格式和新旧数据转换由宿主适配器拥有。不要另存一份 used-count。

包内 `BuffHandlerStatIdTests` 覆盖 Buff 对标识的消费、作者／旧序列化标识等价，以及规范化 ASCII 的字符串复用。P5 的属性用例和真实探索／战斗调用用于验证消费者。

消费者正式引用固定的 Git commit，并与同项目其他直接 ZE 包统一。隔离测试可临时选择本地候选，验证结束后恢复 manifest 与 lock。

## 无 observer 的批量路径

未提供 `IBuffStackObserver` 时，`BuffStackState` 按来源批量加层、按来源压缩减层；
有 observer 时继续逐层回调，并在回调后核对宿主存活及重入状态。公开来源字典继续可变，
`TotalStacks` 读取真实字典，不增加可能过期的隐式计数缓存。来源期子集、旧 signed 输入、
独立快照及各自时钟顺序保留；批量路径与逐层路径的对照用例属于包级验证。

## 定义级属性修饰器与租约作用域（2.7.0）

- `ZeroEngine.StatSystem.Core` 新增无引擎依赖的 `DefinitionModifierToken`、`DefinitionModifierScope`（LIFO `IDisposable` 租约作用域，0 次执行不删、N 次执行全部撤销、同定义多实例不串扰）与 `DefinitionStatModifierStore<TKey, TStatType, TModifier, TSource, TAdapter>`（按需合并定义级与全局修饰器）。
- `ZeroEngine.StatSystem` 新增 `DefinitionModifierRegistry<TKey, TStatType>`，同步已注册实时 `Stat` 并在未注册属性上自动回退到存储求值（避免未注册属性静默丢修饰器）。

## 授予时长覆写与合并策略（2.8.0）

- `ZeroEngine.BuffSystem.Core` 新增 `BuffDurationPolicy`（`Default` / `Extend` / `Max` / `Replace`）、`BuffGrantDurationSpec` 与 `BuffClock.ResolveDuration` / `TryResolveDuration`：宿主先对本次传入时长执行单次修饰器结算，再与已有单倒计时 Buff 的剩余时长合并（绝不二次放大已结算剩余时间），`Default=0` 保持旧序列化与原有宿主刷新语义完全兼容。
- `BuffHandler` 新增 `EffectiveDuration`、`HasFiniteDuration`、`TotalDuration`、`Generation`、`DurationRevision` 与 `ApplyDurationPolicy`（覆写永久 Buff 的持续时间后同样正常推进过期）；`BuffReceiver` 新增 `AddBuff(BuffData, int, BuffGrantDurationSpec)` 重载，在触发 `OnBuffApplied`/`OnBuffChanged` 前原子完成到期结算并在异常前校验溢出与非法策略。

## 零上限到正上限的当前值比例过渡（2.9.0）

- `ZeroEngine.StatSystem.Core.StatCurrentValue` 新增 `ResolveRatioForMaximumChange(previousCurrent, previousMaximum, initializeZero)` 与四参数 `PreserveRatioCeiling(previousCurrent, previousMaximum, newMaximum, initializeZero)` 重载：当属性原上限 `<= 0` 且经修饰器变为正上限时，按 `initializeZero` 决定初始化为 `0`（如护盾）或满值 `newMaximum`（如韧性/生命），同时保留已有正上限归零态（如破韧/濒死 `0/100 -> 0/150`）与非有限数诊断契约；原两参数 `PreserveRatioCeiling` 与 `AdjustLegacyMaximum` 完全向后兼容。
