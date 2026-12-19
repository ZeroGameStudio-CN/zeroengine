# ZeroEngine.FSM API 文档

> **用途**: 本文档面向AI助手，提供FSM（有限状态机）模块的快速参考。
> **版本**: v1.0.0+
> **最后更新**: 2025-12-31

---

## 目录结构

```
FSM/
├── StateMachine.cs          # 类型注册式状态机
├── IStateNode.cs            # 状态节点接口
└── StateTransitionPump.cs   # 宿主驱动的同步切态
```

---

## IStateNode.cs

**用途**: 状态节点接口

```csharp
public interface IStateNode
{
    void OnCreate(StateMachine machine);  // 创建时调用
    void OnEnter();                       // 进入状态时调用
    void OnUpdate();                      // 每帧调用
    void OnExit();                        // 退出状态时调用
}
```

---

## StateMachine.cs

**用途**: 有限状态机实现

```csharp
public class StateMachine
{
    public System.Object Owner { get; }     // 状态机所有者
    public string CurrentNode { get; }      // 当前状态名
    public string PreviousNode { get; }     // 上一个状态名
    
    // 构造
    StateMachine(System.Object owner);
    
    // 状态管理
    void AddNode<TNode>() where TNode : IStateNode;
    void AddNode(IStateNode stateNode);
    
    // 状态切换
    void Run<TNode>() where TNode : IStateNode;     // 启动状态机
    void Run(Type entryNode);
    void Run(string entryNode);
    void ChangeState<TNode>() where TNode : IStateNode;
    void ChangeState(Type nodeType);
    void ChangeState(string nodeName);
    
    // 黑板数据
    void SetBlackboardValue(string key, System.Object value);
    System.Object GetBlackboardValue(string key);
    
    // 更新
    void Update();  // 需每帧调用
}
```

---

## 使用示例

```csharp
// 1. 定义状态
public class IdleState : IStateNode
{
    private StateMachine _machine;
    
    public void OnCreate(StateMachine machine) => _machine = machine;
    public void OnEnter() => Debug.Log("进入Idle状态");
    public void OnUpdate()
    {
        if (Input.GetKeyDown(KeyCode.Space))
            _machine.ChangeState<JumpState>();
    }
    public void OnExit() => Debug.Log("离开Idle状态");
}

// 2. 创建并运行状态机
var fsm = new StateMachine(this);
fsm.AddNode<IdleState>();
fsm.AddNode<JumpState>();
fsm.AddNode<FallState>();
fsm.Run<IdleState>();

// 3. 每帧更新
void Update() => fsm.Update();

// 4. 使用黑板共享数据
fsm.SetBlackboardValue("JumpForce", 10f);
var force = (float)fsm.GetBlackboardValue("JumpForce");
```

---

## 设计说明

- **使用类型全名作为Key**: 状态使用 `Type.FullName` 作为标识
- **黑板模式**: 状态间通过黑板共享数据，避免直接依赖
- **无自动Update**: 需要手动调用 `Update()` 以支持不同更新频率

## 宿主驱动的同步切态

`StateTransitionPump<TState>` 接收宿主裁决后的具体目标状态。宿主实现 `IStateTransitionHost<TState>`，负责冻结判断、进出状态的业务回调，以及稳定后挂接转场事件。状态资产的稳定 ID、请求的准入策略和时钟仍由宿主绑定。

请求可携带入态回调，用真实执行 ID 确认本次请求的归属。稳定回调触发的后续请求仍受同一轮切换上限约束。进入失败时释放当前状态身份，由实现 `IStateTransitionEntryFailureHost<TState>` 的宿主清理已开始进入的资源。

进入和退出同步执行。默认的 `NestedTransitionMode.DeferLatest` 在生命周期回调结束后处理末次请求。需要维持同步调用栈的既有宿主可选择 `Immediate`，此时嵌套请求在调用方继续执行前完成。两种模式都共享同一轮 64 次切换上限。合法的同态重入也产生新执行 ID，回执分别记录本次请求的执行 ID 和返回时仍在运行的执行 ID。
入态失败清理期间会拒绝重入。清理结束后，两种嵌套模式都可在同一实例上再次切换，后续成功的入态继续分配新的执行 ID。

2.4.0 新增 `ResetCurrentState(bool exitCurrentState = true)`、`StateTransitionStatus.Cancelled`、单次 `ExitState` 契约以及跨 `_authorize` / `IsTransitionBlocked` / `ExitState` / `OnEntering` 的实际转换所有权校验，并提供 `EntityLifecycleStateMachineBridge` 统一对接 `ZeroEngine.Entity.IEntityLifecycleHost` 的启停、濒死中止恢复与两段换命切权。
