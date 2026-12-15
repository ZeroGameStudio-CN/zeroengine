# ZE 面板导航、滚动与改键接入

本页适用于 UI 2.8、Input 2.2、Input Hints 0.3 和 Settings 1.2。普通列表在面板基类接入一次。
只有对象池、特殊焦点规则和游戏自己的绑定限制需要项目提供信息。

| 需要的能力 | 入口 | 项目保留 |
| --- | --- | --- |
| 页面方向、弹窗返回、自动跟随 | [UI 2.8](../com.zerogamestudio.zeroengine.ui/README.md) 的 `UIManager` 或 `UIFocusScope` | 当前活动面板、输入分发、选中框和声音 |
| 虚拟网格 | `IVirtualFocusList` | 键、列数、筛选、生成、复用 |
| 设备判断和改键 | [Input 2.2](../com.zerogamestudio.zeroengine.input/README.md) 的 `PlayerInputSession` | 玩家配对、可编辑动作、存档路径 |
| 操作提示 | [Input Hints 0.3](../com.zerogamestudio.zeroengine.input-hints/README.md) 的 `InputHintPresenter` | 提示位置、图标主题、本地化和触屏图 |
| 改键页与设置存档 | [Settings 1.2](../com.zerogamestudio.zeroengine.settings/README.md) 的 `InputSettingsApplier` 和 `SettingsRebindRowController` | 选项文案、确认弹窗和保存时机 |

## 接一次输入

每个玩家使用自己当前的运行时动作资产和 EventSystem。多人共用同一份模板时，
把实际玩家实例交给 ZE。已有配对或控制方案的游戏保持原有所有权。

```csharp
// 下列语句分别接到玩家加入、页面显示和玩家离开的生命周期。
var input = new PlayerInputSession(playerInput.actions, d => System.Linq.Enumerable.Contains(playerInput.devices, d));
input.PointerModeChanged += ui.UsePointer;
ui.UsePointer(input.PointerMode);

// 现有移动入口只在当前页调用一次，未处理时继续交给原本的控件。
// if (ui.TryHandleMoveInput(data.moveDir)) data.Use();
// 手动滚动传入视口本地距离，速度与非缩放时间由输入入口计算。
// ui.TryHandleScrollInput(delta);

input.PointerModeChanged -= ui.UsePointer;
input.Dispose();
```

上面的 `ui` 是 ZE 的 `UIManager`。自有面板栈使用
`UIFocusScope.For(root)`，按玩家调用 `Configure`，仅向活动范围转发
`HandleMove`、`UsePointer` 和 `TryScroll`。进入弹窗前暂停父范围，
关闭后恢复父范围并调用 `Restore`。有原生 uGUI 移动时，
可只使用自动跟随与焦点恢复。避免向同一控件再分发一次方向事件。

## 让自动滚动和手动滚动共存

- 方向选中会找到所属父级 ScrollRect，按内到外检查可见区域。
  没有自定义行为时无需在每个 ScrollRect 或按钮上预挂组件。
- 滚轮、拖拽和滚动条按下会撤销跟随。程序接管滚动时调用 `TakeOver`。
  方向输入回到当前可见行。只读页可直接用 `TryScroll`，无选中项且有多个滚动区时显式传目标。
- 虚拟列表把数据键和实例分开。未生成的行先请求，绑定后再拿焦点。
  排序或回收时仍以稳定键定位，删除后回落到最近可选项。
  不能仅凭一个复用按钮的实例 ID 恢复数据项。

## 让页面、提示和存档读同一份绑定

为当前玩家保留一个 `InputBindingService`。如果使用标准设置，注册
`InputSettingsApplier.FromPlayer(input)`，或复用现有
`StandardSettingsBootstrap.InputApplier.Bindings`。设置页的每次打开使用新的
`SettingsSession` 与 `CreateRebindOptions(session)`。交换前展示冲突，确认后
更新运行时预览和工作副本，最终保存以 `CommitAsync` 返回值为准。
撤销或写入失败会恢复已提交版本。旧项目可以通过 `TrySave` 以原格式一次写入所有受影响动作。

启动时先读旧档，保留不可改动作与必要的退出路径。转为 Unity 的整表覆盖 JSON 前，
验证每个绑定 GUID。用 `TryLoadOverridesStrict` 检查重复、缺失或无效 ID。
当无法映射时留下原档和原绑定。只在新的保存和重新加载都成功后迁移存档标志。

提示组件与改键页面使用同一个服务，按当前玩家的有效绑定和控制方案刷新。
显示语言、皮肤或触屏图变化后调用 `Refresh`，回收提示行时释放订阅。
手柄品牌切换只改变图标，键鼠与手柄的重置范围彼此独立。

## 消费项目验证清单

1. 在同一套输入下比较旧入口和新入口。第一轮只比较选点，保证至多一个入口写入焦点和滚动位置。
2. 图鉴快速上下移动并打开弹窗，关闭后确认数据项、选中框、滚动位置和按钮音效。
   在没有跟随组件的普通列表、显式导航、只读文本和嵌套列表分别复查。
3. 对象池设为零预取。测试不满一行、连按到最后、过滤删除、异步加载期间关页和重开。
4. 同一玩家在键鼠、手柄、触屏间切换，尝试另一玩家输入、摇杆漂移、真实断开与重连。
   按项目目标平台补测实体设备、分辨率、安全区、文本输入和长按速度。
5. 验证冲突取消、交换、受保护键、保存失败、设置撤销和重启重载。检查提示、游戏动作和保存值一致。
   无法回退到旧档或有重复输入时保持旧入口。不得把临时源码依赖写入正式项目。
