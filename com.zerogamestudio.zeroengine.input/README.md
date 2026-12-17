# ZeroEngine.Input

## 共享玩家输入与改键

2.2 版本可直接使用玩家正在运行的 `InputActionAsset`。已有 PlayerInput 的游戏
在玩家加入时创建一个 `PlayerInputSession`，退出、换存档或替换动作资产时释放。
它订阅各动作表的 performed 事件，保留宿主的设备配对和启用状态。
运行中对动作表结构作增删后应重建会话。没有设备掩码的本地多人项目需显式传入配对谓词。

```csharp
var player = new PlayerInputSession(playerInput.actions, device => System.Linq.Enumerable.Contains(playerInput.devices, device));
var bindings = player.Bindings;
var policy = new InputRebindOptions
{
    ExpectedControlPath = "<Keyboard>",
    CanEdit = (action, binding) => editableIds.Contains(binding.id),
    RequireSwapConfirmation = true,
    TrySave = changed => saveAtomically(bindings.SaveOverrides())
};
bindings.BeginCapture(actionId, bindingId, policy, showResult);
// 冲突弹窗返回后只调用一次 bindings.ConfirmSwap() 或 bindings.CancelSwap()。
```

- `Devices` 记录有效输入，过滤鼠标位置和摇杆漂移。键盘和鼠标使用同一提示组，
  `PointerModeChanged` 区分两者。设备移除时尝试回到本玩家最近使用的可用设备。
  手柄图标由 `Devices.SetGlyphStyle` 控制。自有输入入口可直接调用 `RecordIntent`。
  从 2.2.2 起，仅在 Unity 提供 Switch HID 驱动的平台自动识别该手柄。移动端仍可手动选择任天堂图标。
- 捕获按动作和绑定 GUID 定位。每个服务只允许一个捕获或交换提议。
  用 `AcceptDevice` 进一步限制可用设备，按控制方案传 `ExpectedControlPath`、
  `CancelPaths` 和 `ExcludedPaths`。默认取消键为 Escape 和手柄 Start。
  `DirectionButtonsOnly` 适合方向部件，斜推时等到主方向明确。
- `TryRebind` 也支持已解析的路径。同表中重叠绑定组里的多重冲突、不可编辑项、
  不兼容的组合键和反向二次冲突均拒绝交换。游戏应通过可编辑清单保护暂停、确认与返回。
  交换确认前会重新检查冲突双方。保存失败还原原始覆盖、处理器和交互，
  成功后服务只发一次 `Changed`。宿主必须原子写入整个批次。
  省略保存回调时只改变运行时资产。
- `TryResetBindings` 按 GUID 集合重置。`TryResetGroup` 可选动作表、绑定组、
  额外动作和可编辑条件，触屏布局由游戏单独保存。
  `ResolveHint` 按实际组、备用槽和组合键部件解析有效路径。
  旧的按名称存档继续走项目的读取器，切换格式前验证 GUID 映射并保存备份。

### 2.2.1 可选冲突规则

- 需要让普通按钮与 2DVector 方向部件交换时设置 `AllowDirectionalButtonSwap`。默认沿用同类绑定交换。
- 用 `IsConflictCandidate` 排除有修饰键的组合操作，正反两个交换方向都遵循此条件。
  受保护的独立按键仍应用 `CanEdit` 禁止交换，不能将其排除在冲突检测外。
- `RequireSingleButton` 用于需要明确单次按下的捕获。多个合格候选同时出现时等待用户重新按键。

## 2.1 additions

- `InputBindingService` resolves actions and bindings by GUID, supports
  Swap/Reject/Allow conflicts, rejects continuous pointer/touch coordinates,
  resets one or all overrides, and round-trips the complete asset override JSON.
- `InputDevicePresentationTracker` separates generic binding families from
  Xbox/PlayStation/Nintendo glyph presentation. Call `RecordIntent` only for
  deliberate input; `IsDeliberatePointerIntent` filters passive mouse movement.
- Existing `InputManager` APIs remain compatible.

输入管理包。

## 版本
- **当前版本** 2.3.0
- **依赖** ZeroEngine.Core、Unity Input System、JSON Serialize

## 包含模块

### InputSystem
- `InputManager` - 输入管理器
- `PlayerInputSession` / `PlayerInputSchemeGuard` - 设备意图追踪、未绑定硬件切换、触控显式意图、防摇杆/鼠标/陀螺仪漂移与 0.5s 镜像手柄仲裁
- `InputHintResolver` - 动作与组合修饰键（`ResolveBindingGroup`）绑定解析
- `PointerParallaxFollow` - 指针视差跟随微组件（2.3.0）
- 设备检测、重绑定、上下文切换

导入原有覆盖时，可用 `TryLoadOverridesStrict(json, out invalidBinding)` 先检查缺失或重复的 GUID。
需要兼容已移除的旧动作时保留 `TryLoadOverrides`，使用 Unity 的原生加载语义。

## Consolidation dependency correction

The 2.1.1 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.
