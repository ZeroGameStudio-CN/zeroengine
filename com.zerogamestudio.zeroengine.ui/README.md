# ZeroEngine.UI

工业级、项目无关的 UI 框架包。

## 版本
- **当前版本** 2.18.0
- **依赖** ZeroEngine.Core、ZeroEngine.Editor UI、TextMeshPro

### 2.18.0 · 安全区与累计提示

`ZeroEngine.UI.Hud.HudViewport` 把完整画布与屏幕安全区映射到同一个坐标系，提供锚点布局。将需避开的矩形数组传给 `IsObscured` 和 `TrySideLabel`，可检查目标遮挡并在两侧寻找标签位置。两侧都放不下时返回 false，调用方可保留图形并隐藏文字。

`ZeroEngine.UI.Toast.CountedToastLane` 使用项目传入的单个 ToastItemView 和 ToastSettings。将可见数量设为 1，重复策略设为 RefreshExisting。用 Add 传入唯一键、显示名和正增量。队列和合并交给现有 ToastManager。调用方负责译文、图案和锚点。Clear 清除本通道，Dispose 释放订阅，均不影响其他通道或设置资产。

2.1.0 在保持既有 UIManager/UIViewBase API 兼容的基础上，提供并发 open/close 请求串行化、
session generation 清理、按生命周期管理的 Addressables handle cache、modal mask owner/排序
刷新，以及可注入的暂停/日志 hook。未注入日志 hook 时，UIManager 会按日志级别回退到带
`[UIManager]` 上下文的 Unity Debug 输出；取消输入由宿主显式转发。

缓存视图每次重新打开都会移到所属层的最上方，再把共享遮罩放到该视图正下方，
保证后来创建的同层面板不会遮住再次打开的确认弹窗；关闭弹窗后遮罩回到下一个 owner。

2.2.0 增加 `ScreenTransitionPresenter` 与 `IScreenTransitionService`。服务只负责
全屏遮挡、注入的 blackout action 和清屏，不加载场景，也不依赖项目业务类型。presenter
会自行向 `ZeroEngine.Core.ServiceRegistry` 注册和注销 `IScreenTransitionService`；宿主安装器
只需在 `Awake`/`OnEnable` 中调用 `ConfigureHooks` 和幂等的 `Initialize`，无需依赖组件
`Awake` 顺序。

```csharp
var transition = GetComponent<ScreenTransitionPresenter>();
transition.ConfigureHooks(new ScreenTransitionHooks(
    acquireInputLockLease: () => inputService.AcquireLease(),
    log: entry => logger.Log(entry.Level, entry.Message),
    telemetry: data => metrics.Record("screen_transition", data)));
transition.Initialize();

var result = await transition.RunAsync(
    new ScreenTransitionRequest(
        ScreenTransitionStyle.Fade,
        nullableDurationSeconds: null,
        blockRaycasts: true,
        lockInput: true),
    cancellationToken => LoadSceneAsync(cancellationToken),
    cancellationToken);
```

过场请求只能串行执行；重入返回 `Busy` 且不执行 action。调用前或运行中取消、
action/动画异常和对象销毁都会清理动画、恢复透明状态并释放本次输入 lease。`SetCovered`
与 `SetClear` 仅允许在空闲时调用。动画使用 unscaled time，默认不创建 runtime Material；
`blockRaycasts=false` 的请求不会改变当前 raycast 状态。

## 2.17.0 · 弹幕轨道引擎、通用微件与多面板输入护栏

- **弹幕引擎（`ZeroEngine.UI.Danmaku`）**：`DanmakuTrackScheduler`（纯 C# 可测：TMP 实测宽自适应时长、正速度差防追尾、滚动/顶部固定/底部固定轨隔离、SafeArea/缩放越界轨回收、`PlaybackSpeed == 0` 暂停与零轨有界待发队列超时淘汰）、`DanmakuItemView`（默认 `richText = false` 与 `raycastTarget = false`，回池复位并清理动态 `TMP_SubMeshUI`）与 `DanmakuOverlay`（单 `Update` 批推进 + `UnityEngine.Pool.ObjectPool`，预热热路径零 GC，单机/离线可用，无第三方依赖）。
- **通用微件（`ZeroEngine.UI`）**：
  - `UnreadBadgeView`：未读红点与 `1..99` / `99+` 计数徽标、非缩放时间弹显/隐藏动效及面板打开抑制（`SetSuppressed`）。
  - `DragThresholdButton`：基于 `EventSystem.pixelDragThreshold` / DPI 的防拖动误触按钮（`OnDrag`/`OnPointerMove` 即刻锁存，拖出再拖回仍取消点击），同时向父级 `ScrollRect` 透传拖动事件并保留键盘/手柄 `ISubmitHandler`。
  - `SavingIndicatorView`：引用计数 `BeginSave()`/`EndSave()`（兼容 `SetSaving(bool)` 与 `TriggerPulse()`）+ 最短非缩放展示时长（默认 `0.25s`），消除快存闪烁并防止重叠保存提前隐藏。
- **`UITextInputGuard` 多面板协同与 IME/移动端提交护栏**：新增引用计数归属作用域 `AcquireTextInputScope(EventSystem, owner)` 与 `SyncEventSystemNavigation(EventSystem, owner)` / `Release(EventSystem, owner)`（避免并存面板如大厅与聊天互抢导航锁），并提供 `IsComposingIme()` 与 `TextInputSubmitGuard`（屏蔽 IME 组词及提交帧回车、去重移动端软键盘 `Done`/`LostFocus` 并拦截 `Canceled`）。

## 可配置菜单（2.16.0）

在宿主的启动会话中读取一次 `MenuCatalog.Read(json)`。向新建的 `UIViewConfig` 调用
`catalog.Bind<MyView>(config, "screenId", resources, (view, page) => view.Bind(page))`，
再交给原有 `UIManager.RegisterView`。保留类型、层、生命周期、输入策略与栈。该配置只走
运行时构造，不再加载原 Prefab。已有注册默认没有构造委托。

- 已有 Addressables 入口可用 `BindPrefab<MyView>`。它保留原始地址、加载方式和资源归属，
  在实例第一次创建时绑定页面。可通过 `labels` 的 `id` 和 `path` 重用宿主的文字节点，
  `reuseButton` 同时保留与该 ID 同名的直接父按钮及其事件。
  缺少、重复或未消费的引用会使创建失败。两种绑定互斥。
- `panel` 通过 `panelPath` 定位保留交互的布局，提供边框、焦点和字体处理。
  当前项由 `MenuPage.SetCurrent` 标识。已实例化的业务行可交给 `CreateRecord` 填充，
  调用前需将空行放在当前列表内容下并停用。
- `notice` 提示不接管焦点。`summary` 按可见按钮数量排布，支持键盘与手柄。
  `splash` 显示标题与继续提示。可选的 `MenuTypefaces` 统一拥有和释放临时动态字库。
- `title`、`list` 接受有序的 `rows`（id、key、separate），提供上下循环、禁用项跳过与提示。
- `form` 接受 `tabs`、`onKey` 和 `offKey`。原生控件按 tab 分列，-1 为底部操作，-2 为独立编辑层。
  通过 `Control<T>` 与 `Label` 绑定设置会话。控件只表达用户意图，不承担持久化。
- `records` 使用 `CreateRecord` 返回尚未激活的行，宿主写入快照后调用 `BindRecordNavigation`，
  保持移除按钮独立。弹窗每次使用 `ArrangeDialog(cancel, alternate)` 更新操作和方向导航。
  `loading` 使用非缩放时钟，不自行推算加载进度。
- `IMenuResources` 由宿主提供语言、字体、背景、焦点纹理和输入提示。语言或绑定切换后发出
  `Changed`。资源由当前会话持有，视图停用时取消订阅。包不包含具体游戏内容。
- 启动早于 UIManager 的宿主可以调用 `CreateCover`，用 `BindText` 更新同一个加载状态。
  仅对不带模态遮罩、暂停请求和交互控件的通知页显式设置 `passiveOverlay`，让提示显示时
  不夺取选择、返回或射线目标。按层查询仍能取得提示，默认视图行为不变。

## 包含模块

### 可展开的说明

在页面创建一个 `DescriptionDisclosure`，让同页的卡片共享简明或详细的选择。
`new DescriptionDisclosure(true)` 使用详细模式作为初始值。卡片保留自己的正文，
把切换按钮和可选的详情容器配置给 `DescriptionDisclosureView`，或用 `SetControls` 在运行时连接。
每次选中条目调用 `view.Bind(page, hasDetails)`。只有正文的条目会隐藏按钮，回到有补充的条目时会恢复同页的选择。

项目把当前获得焦点的 UI「查看详情」动作的单次按下转发给 `view.TryToggle()`。
按钮点击和触屏点击共用同一入口。对于使用单个 TMP 文本或本地化按键提示的项目，
在绑定前订阅 `view.RenderRequested`，根据传入的展开状态重绘。页面自行决定语言、图标、
可改键的默认绑定和用户偏好的存储方式。

固定侧栏与浮动说明可以复用 `DescriptionCardView`。用 `DescriptionCardView.Create(body, scrollRect)` 接入已有侧栏正文，或用 `DescriptionCardView.Create(style)` 在给定的 TMP 节点内创建浮窗内容。用 `DescriptionContent(title, summary, details)` 保存本地化内容，调用 `Bind(page, content)` 传入同一页的阅读偏好。换条目时从顶部开始读，动态数值或语言刷新时可传 `resetScroll: false` 保留阅读位置。

`SetPrompt(expandCaption, collapseCaption, inputAvailable, glyphVisible)` 配置透明的按键提示，项目把当前设备的图标绘制到 `Glyph`，并把当前焦点收到的切换动作交给 `TryToggle()`。没有当前设备的可用输入时，卡片直接显示全文。标题和提示固定在顶部，浮窗按屏幕安全区定宽增高，只有正文超高时启用滚动。`Rendered` 可用于更新行内图标或重新定位浮窗，离开条目时用 `Hide()` 释放布局。

### 富文本内联装饰与滚动提示（2.11.0）

`InlineMarkup`、`InlineTheme`、`InlineChrome`、`OverflowChrome` 与 `CardAppearance` 为任意 `TMP_Text` 或 `DescriptionCardView` 提供项目无关的胶囊标签底板（9 宫格程序化/自定义贴图、自动跨行分段、背景层与 `LayoutGroup`/Layer 跟随）、标题/章节分隔线、作用域隔离的 `TMP_SpriteAsset` fallback 包装与恢复，以及 Canvas 重建安全延迟刷新；只观测主动绑定的文本，全部绑定 `Dispose()` 后自动解绑全局事件并释放共享纹理与包装图集。

```csharp
using ZeroEngine.UI;

// 非 Buff 示例：技能/装备说明卡片
using var icons = InlineProceduralSpriteAssets.CreateBuiltInTelemetryIcons(
    stacksName: "skill_charges", timerName: "skill_cd", pulseName: "skill_tick");
var theme = new InlineTheme(
    pillStyles: new Dictionary<string, InlinePillStyle>
    {
        ["tag"] = new InlinePillStyle(new Color32(28, 36, 48, 226), new Color32(108, 198, 238, 160)),
        ["cost"] = new InlinePillStyle(new Color32(42, 26, 22, 226), new Color32(236, 152, 92, 160)),
    },
    spriteAsset: icons.Asset,
    spriteNamePrefix: "skill_");

string summary = InlineMarkup.Pill("cost", InlineMarkup.Icon("skill_cd", 0.2f) + "6s")
    + " " + InlineMarkup.Pill("tag", "Fire")
    + "\n" + InlineMarkup.Divider(InlineDividerKind.Header)
    + "\nDeals 120 fire damage to targets in a 3m radius.";

// 独立 TMP 文本
using var chrome = InlineChrome.Attach(label, theme);
chrome.Prepare(summary);
label.text = summary;
chrome.Refresh(forceMeshUpdate: true);

// 或通过 DescriptionCardView 可选样式重载（零业务字符串推断，强调色由宿主显式传入）
card.Bind(page, new DescriptionContent("Fireball", summary),
    width: 420f, screenPadding: 12f, resetScroll: true,
    new CardAppearance(theme, accentColor: new Color32(236, 152, 92, 224), showOverflowChrome: true));
```

- 胶囊、分隔线与卡片强调条全部零运行时 `Instantiate`；反复 `Hide()` / `Refresh()` 复用池化节点，资源数保持恒定。
- `InlineProceduralSpriteAssets` 为显式可选工具：宿主可直接传入美术制作好的 `TMP_SpriteAsset`，或通过 `Create(...)` / `CreateBuiltInTelemetryIcons(...)` 按自定义图标名构建可释放的程序化 SDF 图集。
- `OverflowChrome.Attach(scrollRect, style)` 可独立挂接到任意竖向 `ScrollRect`，提供聚焦/失焦滚动条与底部渐隐提示。

### UI.Core
- `UIManager` - UI 管理器 (7 层级系统、窗口栈、遮罩和资源生命周期)
- `UIViewBase` - 视图基类
- 面板栈、遮罩、动画

### 共用焦点与滚动

2.8 版本把面板焦点、延迟恢复和滚动交给同一个 `UIFocusScope`。
`UIViewBase` 在打开、暂停、恢复、关闭时自动管理它。使用 `UIManager` 的项目
将移动传给 `TryHandleMoveInput`，将手动滚动距离传给 `TryHandleScrollInput`，
将指针模式传给 `UsePointer`。同一输入只分发一次。

自有面板栈只需在基类接入一次。每个玩家绑定自己的 EventSystem，
普通 ScrollRect 不需要逐项挂组件。

```csharp
var focus = UIFocusScope.For(panelRoot);
focus.Configure(playerEventSystem, wrap: false);
focus.DefaultSelection = firstButton;
focus.UsePointer(pointerMode);
focus.Resume();
focus.Restore();
// 移动入口先调用 focus.HandleMove(axisEvent)。已消费时不要再发给 uGUI。
// 弹窗盖住本页时调用 focus.Suspend()，回来时调用 Resume() 和 Restore()。
```

- 只转发当前活动面板的意图。嵌套的独立面板各有自己的范围。
  显式连线、输入框、滑块和滚动条交给原控件。特殊规则可用 `Preferred` 和 `Include`。
  自行转发移动的按钮可通过 `Include` 明确接纳 `Navigation.Mode.None`，显式连线仍由控件处理。
- 在真实鼠标点击或触屏操作时调用 `UsePointer(true)`，选中高亮可监听
  `NavigationVisibilityChanged`。方向操作会恢复导航模式。拖动、滚轮和滚动条
  按下会撤销旧跟随。手动滚动用 `TryScroll(delta)`，单位为视口本地坐标，
  向右、向上为正。多个无焦点区域需要指定目标并调用 `ScrollFocus.ScrollBy`。
- 对象池在列表根或内容上实现一次 `IVirtualFocusList`。提供稳定且唯一的数据键、
  列数、可选性、键和实例到索引的映射。无可用项返回 -1 或 null。
  `RequestItem` 应幂等并返回是否已接受请求。`GetItem` 只能返回已绑定该索引的控件。
  列表可在绑定完毕后立即调用 `RefreshSelection()`，默认每帧检查。
  最新移动覆盖旧请求，等待超过 5 秒或失去归属就丢弃。异步页面也可在加载前记录
  `Revision`，完成时用 `Restore(revision)` 避免抢走后续选择。
- `HoldNavigation()` 返回可释放的临时占用，用于改键等操作。释放后保留外层暂停状态。
  缓存页面换玩家或切换数据集时用 `ClearMemory()`。

### uGUI 方向导航

为需要方向导航的面板创建一个 `DirectionalFocusNavigation`，以面板根节点限定搜索范围。
宿主把当前控件、移动方向和可选的优先目标传给 `FindNext`，选中返回的控件后调用
`RecordMove`。列表焦点随该实例保存，页面重用时可调用 `ClearScrollFocus`。

同列或同行的可交互控件优先，回环可按面板启用。默认遵循控件的 Navigation 设置。
使用自定义输入处理的项目可提供候选条件，并由宿主保留滑条、文本输入等控件自身的方向键处理。

2.6 的 `TryMove(current, direction, preferred)` 在当前 EventSystem 确认选中后记忆焦点，
并沿面板内的父级 ScrollRect 逐层跟随。传入键盘、手柄、重绑按键、虚拟方向键或辅助设备
已解析的 MoveDirection，只在成功时消费移动事件。自有选中回调的项目仍可使用
`FindNext` 和 `RecordMove`，再调用 `ScrollFocus.RevealSelection(selected, panelRoot)`。
鼠标悬停、触摸点击不发送方向意图。

2.10.3 / 2.10.4 升级 `DirectionalFocusNavigation` 为基于边缘区间的双层（主光束 + 边缘锥体）空间方向评分，
支持斜向布局反向链回环、同级独立 `ScrollRect` 边界隔离、宽横幅与宽行对齐约束以及零缩放防护；
同步完善 `UIFocusScope`（`DefaultExecutionOrder(100)` 保证在 `InputField`/`TMP_InputField.LateUpdate` 激活后同帧同步隔离）与 `UITextInputGuard` 在暂停、切选与手柄模式切换时的共享 `UINavigationEventLock` 释放时机。

可在 ScrollRect 上预设 `ScrollFocus.Padding` 和 `Duration`，默认边距为 24 个布局单位，
动画为 0.12 秒，使用非缩放时间。恢复焦点时传 `immediate: true`。组件按条目四角计算
位置，限制在内容边界，并对屏幕空间画布处理可见区域和主显示器安全区。世界空间画布
按视口计算。滚轮和开始拖动自动取消跟随，手动摇杆滚动或程序接管前调用 `Cancel()`。
原有滚动控制器迁移时只保留一个写入者。虚拟列表需由宿主先生成目标条目并完成布局。

### 图连线反馈

`ConnectionFlowPreset` 为技能树、解锁路线等有依赖关系的界面选择一条连线当前的动效。
项目提供连线方向、解锁状态和事件，界面继续负责箭头、颜色、刻度、按钮和动效时间。

- `Progression` 在空闲时显示单向流光，双向关系只在悬停时沿所指方向扫一次。
- `OnFocus` 把流光集中在悬停和确认，适合连线密集的界面。
- `OnConfirmation` 只让刚变为可选的连线在确认时亮一次。

确认时传入 `Confirmed`，悬停时传入 `Focus`，其余时间传入 `Idle`。
`SourcePreview` 表示可达到的起点预览，`Forward` 和 `Reverse` 表示一次完整行进。
对于可达的互为前置关系，`Source` 应当是本次满足前置条件的一端。

### UI.NodeGraph 节点图谱

`ZeroEngine.UI.NodeGraph` 提供项目无关的 2D 节点图谱交互、连线渲染、光学点击动效、动态星空底板与缩放控制组件，业务数据、解锁规则与文案由宿主以快照形式提供。

- `NodeGraphViewportController` + `NodeGraphViewportMotion`：平滑平移、惯性阻尼、滚轮围绕光标缩放、双击复位、`Fit` / `FitAnimated` / `FocusBounds` / `StepZoom` / `EnsurePointVisible`，并通过 `ViewChanged` 同步内容层与叠加层。
- `NodeGraphConnectionsGraphic`：基于 `ConnectionFlowPreset` 与 `NodeGraphNodeSnapshot` / `NodeGraphEdgeSnapshot` 绘制直线/贝塞尔连线、单向/互为前置去重、外置 4 角轨道聚焦框、紧凑等级刻度弧（2–8 级）、GPU 流光与单路径确认解锁波；配对 `NodeGraphOpticalClickVfx` 时可开启 `SuppressPurchaseArrival`。
- `NodeGraphOpticalClickVfx`：零 GC 分配前景 `MaskableGraphic`，提供升级/满级双反向游标弧 + 内接星印 + 光针星芒 + 螺旋彗尾、子节点唤醒锁定弧与反向收缩撤销反馈。
- `NodeGraphStarfieldBackdrop` + `ZeroEngine/UI/NodeGraphStarfield`：深海星空视差粒子、坐标微网格、悬停聚光、升级晶体谐振波与全重置水平校准扫描线；配合 `ZeroEngine/UI/NodeGraphDisplayEmission` 可在无项目全局时钟的情况下通过 `_ZENodeGraphTime` 驱动。
- `NodeGraphSdfSprites` + `NodeGraphZoomDock`：可释放的 192×192 SDF 光学凹槽节点框（圆/菱/六边/矩形，内腔亮度严格低于 0.35 避免发光过曝）、9 宫格纯白胶囊/预烘焙磨砂玻璃底板与 `− | 100% | +` 缩放控制条。

所有带时间推进的组件均支持注入 `DeltaTimeProvider`（默认 `Time.unscaledDeltaTime`），便于宿主在暂停界面接入自定义实时时钟或确定性单测。

### UI.MVVM (可选)
- MVVM 数据绑定框架
- `MVVMViewBase<TViewModel>` 将 Initialize/绑定、每次 Open 的 Refresh 和 Destroy 的解绑/Dispose 接入 `UIViewBase` 生命周期。与独立 `MonoBehaviour` 的 `MVVMView<TViewModel>` 分开；产品事件、AppState 和角色数据留在消费项目。

### UI.Toast
- `Toast` - gameplay notification facade
- `ToastManager` - queue, overflow, duplicate, priority, group, and anchor-hold arbitration runtime
- `ToastAnchorHold` / `ToastAnchorHoldOptions` / `ToastAnchorHoldSnapshot` - scoped anchor suppression (`DeferLatest` / `DeferAll` / `Drop`), freshness expiry, and high-priority/error piercing
- `IToastAnchorLayoutProvider` / `ToastSafeAreaLayout` / `ToastSafeAreaLayoutProvider` - opt-in `Screen.safeArea` insets, custom HUD-band avoidance, piercing offset, and sorting-order elevation
- `ToastRootPresenter` - default presenter router for multiple anchor lanes (reacts to hold state and layout hooks)
- `ToastContainer` - default UGUI anchor container (`TryGetView` / `ItemRoot` for custom presentation adapters)
- `ToastItemView` - default TextMeshPro item view
- `ToastSettings` - style and behavior defaults

The toast system is project-neutral. Games should create a local adapter for localization, HUD-band offsets, and call-site semantics.

2.7.0 新增通用的锚点占坑仲裁与安全区布局钩子：对白、过场、加载或临时横幅等上层界面可通过 `Toast.HoldAnchor(anchor, options)` 获取可释放句柄，按 `MaxSuppressedPriority` / `MaxSuppressedSeverity` 延后（保留最新或全量入队）或丢弃普通提示，并在释放时重播未过期条目，同时允许高优先级或 `Error`/`Critical` 提示携带 `PiercingOffset` 与 `PiercingSortingOrderOverride` 穿透显示。`ToastRootPresenter` 支持按需启用 `SetSafeAreaInsetsEnabled` 或注入 `IToastAnchorLayoutProvider` 对齐各锚点的安全区与 HUD 避让带。

### UI.Hud 编辑部提示、实时通讯条与紧急警示横幅（2.14.0）

`ZeroEngine.UI.Hud` 提供完全脱离第三方对话框架、项目无关的 HUD 提示与横幅三件套，共用统一 `ZeroEngine/UI/EditorialHud` Shader 与 `ZeroEngine.UI.Toast` 占坑仲裁：

- `EditorialToastPresenter` + `EditorialHudTheme` + `EditorialHudCoord`：实现 `IToastPresenter` 与 `IToastAnchorLayoutProvider`，按 3 槽（顶部主里程碑/严重告警、次级反馈、右上角遥测状态）排布并自动协调顶部通讯条的 16px 穿透避让与移动端顶部安全带；支持通过 `SetEditorialMode(bool)` 热切换回旧 Presenter。
- `CommsBannerHost` + `CommsBannerPlate`：独立零依赖顶部实时通讯条，固定宽卡（PC `864` / Mobile `884`）与固定立绘菱形槽位（短/长句 0px 漂移）、统一像素画布比例（保留非透明图 Mode 2 菱形裁切兜底）、非缩放时间打字机、自动 `Toast.HoldAnchor(ToastAnchor.TopCenter)` 仲裁与可选 `ICommsPortraitDriver` 口型/眨眼钩子。
- `EmergencyBannerView` + `EmergencyBannerOptions`：多段 NERV/EVA 风格全宽紧急警示横幅（水平激光劈开、对冲警示条、蜂巢扩散、锁框与标题冲击切片、交替闪烁徽标、反向夹合与 CRT 闪光收束），支持 `Advance(float progress)` 确定性推进与 `EmergencyBannerView.Play(...)` 一键播放。

### UI.Transition
- `ScreenTransitionPresenter` - 全屏过场 MonoBehaviour 与唯一服务 owner
- `IScreenTransitionService` - Task-based blackout/action/reveal contract
- `ScreenTransitionHooks` - 输入 lease、结构化日志和 telemetry 注入边界
- `ScreenTransitionStyle` - `Fade=0`、`CircleWipe=1`、`DiamondWipe=2`、`Dissolve=3`

### UI.Combat 层数标记

`ZeroEngine.UI.Combat.StackMarkerView` 在 Canvas 上显示角色头顶的层数。宿主用
`Create(canvas)` 创建视图，通过 `SetRows` 传入带稳定键的层数快照，并在渲染前调用
`Place(camera, worldAnchor, verticalOffset)` 跟随角色。

- `Automatic` 按配置容量选样式，容量不超过 5 时逐枚显示，容量大于 5 时显示图标和 `×N`。
- `PerStack` 显示每一层并自动分行。`Wrapped` 按设置的每行数量换行。`IconWithCount` 始终显示图标和数字。
- 宿主可通过 `Create` 的 `formatCount` 参数统一头顶计数与自身 HUD 的数字格式。
- 标记可用 Sprite、UI Prefab 或世界 Prefab。宿主可以监听 `FeedbackRequested`，分别用加层和扣层的配置播放反馈。

- 可在 `Create(canvas, PresentationOptions.LightMotion | PresentationOptions.LayoutByCount)`
  中分别开启轻动效和按当前层数布局。现有重载仍使用原来的容量布局和即时更新。
- `LayoutByCount` 按可见层数计算居中和分行，`Automatic` 的切换阈值也按可见层数计算。
  `Row.Capacity` 始终传实际容量，用于层数上限和计数文字的预留空间。
- `LightMotion` 让新增标记错峰入场，扣层在原槽位退场，剩余标记及相邻行平滑归位。
  图标与数字分先后切换，数字模式中只过渡数字。世界 Prefab 跟随槽位和显隐，内部动画由 Prefab 提供。

宿主负责同步 Buff 状态和播放反馈。切换角色或离开场景时调用 `ClearRows()`，释放该视图持有的标记。

### PAD 组件

`PadPrefabSet` 统一同一套 PAD 的面板、导航行、主按钮和统计预制体。把预制体填入同一个资产，使用它的页面即可从同一套模板生成控件。

- `PadPanelView` 暴露内容、导航、操作栏和关闭按钮。模板可以引用项目的磨砂玻璃或其他背景 `Graphic`。
- `PadMetricView` 从模板读取图标、标签和数值的样式。代码绑定图标和已格式化的字符串，短标签会直接显示，数值保持单行。
- `PadPrefabSet` 为每个页面创建独立的控件实例。页面通过原本的按钮和业务回调处理选择、确认和关闭。

```csharp
using ZeroEngine.UI.Pad;

// templates 是这些页面引用的同一个 PadPrefabSet 资产。
var pad = templates.CreatePanel(parent);
pad.SetTitle("历史记录");
pad.CloseButton.onClick.AddListener(CloseHistory);
var kills = templates.CreateMetric(pad.Content);
kills.SetContent(killsIcon, "击杀数", "2.15B");
```

将短标签放在图标右侧，将数值放在下一行。需要其他布局的项目通过共享预制体布置这两个文本槽位。

### 屏外指引与定向威胁提示（Offscreen）

`ZeroEngine.UI.Offscreen` 提供项目无关、0 运行时 `Instantiate` 的屏外标记与贴边威胁提示叠加层，统一承载房间门/路点/空闲目标指引与屏外攻击威胁预警：

- **2 套开箱高质感预设（`OffscreenMarkerPreset`）**：`SciFiTactical`（放大版双翼燕尾箭头 + 无框大尺寸房间/目标图标与柔和暗影托底 + 科幻扫光贴边告警红弧）、`CleanMinimal`（同套利落双翼箭头 + 无框大图标 + 纯净平滑光晕）；默认遵循「非攻击素白、仅攻击亮唯一告警红」的零负担配色，同时通过 `OffscreenMarkerTheme` / `OffscreenMarkerThemeAsset` 开放可选图标底托（`ShowIconFrame`）、全量颜色与自定义 `Sprite` 换皮槽。
- **主题与皮肤覆盖**：通过 `OffscreenMarkerTheme.CreatePreset(...)` 或 `OffscreenMarkerThemeAsset`（`ZeroEngine/UI/Offscreen Marker Theme`）选择预设并按需覆盖配色、阻尼、入屏渐隐、距离缩放、Shader 参数及美术自定义箭头/托盘 `Sprite`。
- **纯数学投影与防打架**：`OffscreenMarkerProjector` 按画布像素宽高比精确求交并支持横版 `ReferenceRay` 参考高度投影、C¹ 水平死区吸附、非有限坐标防护与拐角选边滞回（避免高留白横版镜头把同层敌人拖到底角向下指或贴角跳边），通过保序加权一维等渗回归（`ResolveCoEdgeLayout` / PAVA）、可行性门控换序（静态输入 0 振荡）与方向性 HUD/拐角图标几何避让（含盒型角部释放滞回）稳定排布同边与跨边多目标（满覆盖时单目标采用最小侵入回退、多目标保留整边可读间距，超容时按局部区间等比压缩）；`OffscreenMarkerOverlay` 基于未平滑目标位与凸段平滑统一跨类与跨边避让（告警高权钉住、门与常规目标退让），支持宿主配置 `SafeViewportRect`（含刘海/半屏与可选光弧贴合安全区）、HUD 避让矩形、Canvas `SortingOrder`、`TargetId` 原地升级、连续相位脉冲、近邻光晕防爆白收敛与独立/全局 UI 隐藏抑制。

```csharp
using ZeroEngine.UI.Offscreen;

OffscreenMarkerOverlay.SetDefaultPreset(OffscreenMarkerPreset.SciFiTactical);
OffscreenMarkerOverlay.SetSuppressedPredicate(() => IsAnyModalPanelOpen());

var overlay = OffscreenMarkerOverlay.EnsureInstance();
overlay.BeginFrame();
overlay.Submit(new OffscreenMarkerRequest(
    targetId: enemyId,
    worldPosition: enemyWorldPos,
    kind: OffscreenMarkerKind.AlertUnparryable,
    priority: 320,
    alpha: 1f,
    pulseAge: alertAge,
    urgency: windupProgress));
overlay.EndFrameAndRender(mainCamera);
```

## 快速使用

```csharp
using ZeroEngine.UI;

// 打开视图
var view = await UIManager.Instance.OpenAsync<InventoryView>();

// 关闭视图
UIManager.Instance.Close<InventoryView>();

// 监听
UIManager.Instance.OnViewOpened += name => Debug.Log(name);

// 宿主输入系统在收到取消动作时显式转发
UIManager.Instance.TriggerCancelInput();

// 暂停和日志由宿主注入，不依赖项目服务定位器
UIManager.Instance.Hooks = new UIManagerHooks(
    pause: paused => { /* host time service */ },
    log: (level, message) => { /* host logger */ });
```

## 条件编译

| 宏 | 说明 |
|----|------|
| `ZEROENGINE_ADDRESSABLES` | Addressables 加载 |
| `ODIN_INSPECTOR` | Odin 编辑器支持 |

## ZeroEngine Dashboard

可选 Dashboard 会在 `ZGS > 工作台 > 系统与安装` 的高级工具中注册本包 typed 安装动作，并按 `project-write` 要求确认；实际安装、Undo 和资源写入安全仍由本包负责，本包不依赖 Dashboard。

## Cross-Device Focus, Smart Scroll & Widgets (2.10.0)

- `UIFocusScope` (`IFocusNavigationHost`) - 全局 `SetPointerMode`、裸 `ScrollRect` 自动挂载 `ScrollFocus`、隐藏 `CanvasGroup` 过滤滚动（`TryScroll` / `TryScrollAxis`）及虚拟列表挂起焦点协调（`IsVirtualIndexPending` / `NotifyVirtualListChanged`）。
- `UITextInputGuard` - 全局 `TMP_InputField` 快捷热键隔离与手柄未激活高亮控制。
- `ScrollFocus` - 自动同步水平/垂直 `Scrollbar.interactable`。
- `UI/Widgets` - 零三方依赖通用微组件：`UIClampBase`、`UIDragHandler`、`UISimpleDrag`、`UIResizeHandle`、`UIZoomController`、`UITiltEffect`。

## 2.15.1 · 布局、过渡与绑定

- 屏外标记按同一套可用区间与间距规则选位。保留已有标记的让位限制，并为新标记重新计算可行位置。
- 窗口开关共用不受游戏暂停影响的计时逻辑，自定义动画的两个重载继续生效。拖动与调整大小都按当前父级解析边界。
- 输入框、下拉框、滑动条和开关共用双向绑定。释放绑定时解除原事件上的监听。Toast 安装器和运行时共用结构创建逻辑，保留既有预制体的子节点名和边距。

## 2.15.0 · Conversation and routes

ConversationPresenter and ConversationPanel separate choice focus and portrait presentation from dialogue execution. MapRouteRibbon presents caller-owned route data without loading scenes. The application owns input, styling, localisation and committing a selected action.
