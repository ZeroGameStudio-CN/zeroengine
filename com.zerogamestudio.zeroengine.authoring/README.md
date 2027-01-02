# ZeroEngine Authoring

Consolidated editor authoring and engineering suite: Dashboard, Favorites, Asset Budget, Data Toolkit, Inspector, Preview, Asset Catalog, Particle Catalog, and Capture.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.dashboard -->

# ZeroEngine Dashboard

ZeroEngine Dashboard 4.7.2 是一个可选、仅限 Unity Editor 的简体中文工作台。它从已注册 UPM 包以及项目 `Assets/**/Editor/` 中读取 `ZeroEngineDashboardModule.json`，以左侧工作区呈现所有者明确声明的内嵌面板。

## 特性

- 不依赖 Core 或任何可选 ZeroEngine 业务模块；只依赖 Editor-only 的公共 editor-ui，模块也不需要引用 Dashboard。
- 安装、移除或升级带描述符的包后自动刷新目录。
- 通过 editor-ui 的 typed action provider 懒执行；Dashboard 不反射任意方法，也不依赖业务包。
- 对描述符错误、入口冲突、替代循环和失效菜单提供可见诊断。
- `project-write` 与 `destructive` 命令执行前要求明确确认。
- 项目适配入口可通过 `mountModuleId` 挂到已安装的通用模块，不产生独立项目 Tab。
- 可选 `section` 将大型模块拆成可读分区；共享 `surfaceId` 可把同一宿主窗口的兼容入口合并为一行多动作。
- 首页/系统两页采用自适应布局：首页左侧工作区是项目面板的唯一日常入口；不再显示“首页总览”或“全部工具”列表。
- typed workspace route 可携带 owner subroute 和来源功能；Dashboard 只负责切换既有面板、转交 deep link、保存返回上下文，不解释项目业务语义。
- 首页恢复上次有效面板；首次进入或已移除的面板会按左侧排序激活第一个可用面板。action-only 描述符保留原 Provider 或菜单兼容路径，不会被重新包装成日常工具列表。
- 搜索位于左侧工作区标题下方，只筛选分组和内嵌面板；匹配分组会临时展开，清空后恢复原折叠状态。
- 说明、使用方法、安全影响和技术来源进入 tooltip 或独立帮助页，不占用工作面板正文。
- 本机记忆上次页面、面板、侧栏搜索、排序、折叠状态和主要滚动位置；旧“工具库”及其筛选状态会被清理。
- 工作台先显示框架再延迟发现目录和恢复面板；同一脚本 Domain 内重开复用目录快照。
- 首页左侧模块分组可拖拽排序和折叠，面板可在组内拖拽；侧栏宽度、顺序与折叠状态均持久化，也可一键展开、折叠或恢复描述符默认顺序。
- 侧栏始终预留纵向滚动条槽位；内容跨越滚动阈值时，分组与面板的可用宽度不会跳变。
- 侧栏面板在空间允许时显示 `ZE`、`POB` 等紧凑归属标识，内容区顶部使用相同标识；窄侧栏优先保留面板名称。
- 项目包只有在实际直接依赖非 Core / Editor UI / Dashboard 基础设施的 ZeroEngine 能力包时才标记为薄适配；tooltip 分开显示能力来源、项目接入和来源包，普通项目工具不会仅因包名前缀或基础依赖被误标为 ZE 适配。
- 系统页将包的安装状态与工作台接入状态分开，按接入情况折叠分组，并使用可读名称和紧凑版本徽标。
- 系统页内置官方 ZeroEngine 模块目录：未安装模块也会显示；可验证的 Git pin 下可一次安装目标及其内部依赖闭包。带描述符的模块安装后自动接入工作台，基础包明确标记为无面板。
- 仅允许卸载直接、非工作台基础依赖且没有已注册反向依赖的包；每次安装或卸载均要求 Unity 确认，运行中不会并发派发 Package Manager 请求。
- 固定 label、状态、安全提示与可操作控件 tooltip 使用简体中文；品牌缩写和技术标识保持原值。
- 不清理 PlayerPrefs/存档，不写项目资源；只有用户确认系统页中的安装或卸载时，才通过 Unity Package Manager 改写 Packages manifest 与 lock。

## 模块入口

在 `ZGS/工作台` 左侧选择「AI 决策 → FSM 工作台」（AI 2.5.2 起）或「战斗 → 2D 预制体检查」（Combat 3.0.1 起）。仅安装对应模块时显示入口，打开面板不会触发项目扫描。

## 安装

从 ZE Registry 或签名归档安装 `com.zerogamestudio.zeroengine.authoring` 以及配套的 `com.zerogamestudio.zeroengine.editor-ui`。清单与锁文件一起提交。使用 Git UPM 的工程需将这两个包的独立目录固定到同一笔已验证提交。

工作台、收藏、资源预算和数据工具箱都由本包交付。保留原程序集名称，升级时移除旧独立包的引用，避免重复加载。

本地 `file:` 依赖只用于临时联调，不应进入共享分支。

## 描述符

包描述符固定放在 `Editor/ZeroEngineDashboardModule.json`；项目描述符可放在任意 `Assets/**/Editor/ZeroEngineDashboardModule.json`。正式入口使用 schema v2 的稳定 provider/action 绑定，不声明菜单路径。

```json
{
  "schemaVersion": 2,
  "moduleId": "com.zerogamestudio.zeroengine.example",
  "displayName": "Example",
  "description": "Example editor tools.",
  "order": 100,
  "scope": "universal",
  "documentationPath": "README.md",
  "entries": [
    {
      "id": "open-window",
      "displayName": "打开示例窗口",
      "description": "打开模块已有的示例窗口。",
      "mountModuleId": "com.zerogamestudio.zeroengine.example",
      "section": "内容创作",
      "surfaceId": "example-studio",
      "surfaceDisplayName": "示例中心",
      "surfaceActionLabel": "打开",
      "surfaceDefault": true,
      "category": "authoring",
      "kind": "window",
      "order": 100,
      "safety": "navigation",
      "availability": "always",
      "visibility": "primary",
      "executionKind": "provider",
      "providerId": "zeroengine.example",
      "actionId": "open-window",
      "contentType": "action",
      "legacyKeywords": ["ZeroEngine/Example/Open Window"],
      "replaces": []
    }
  ]
}
```

工作台入口：`ZGS > 工作台`。

`mountModuleId` 可省略；省略时入口显示在自己的模块下。指定后只改变展示归属，入口 ID、来源、替代关系和执行路径不变。目标模块缺失或冲突时入口会隐藏并进入 Diagnostics，不会回退成独立适配器 Tab。

`section`、`contentType` 与全部 `surface*` 字段均可省略。`contentType` 默认为 `action`；`reference` 只允许 `navigation` 或 `read-only`，在相关资料区展示，不进入动作 surface。只有同一展示宿主内共享 `surfaceId` 且分类、section、显示名和默认动作兼容的 action 才会合并；每个 action 仍保留独立安全等级、可用性和确认。冲突会显示诊断并安全回退为独立行。

entry 可选 `usage` 只在帮助抽屉显示。module 可选 `panels` 数组声明内嵌工作区面板；每项包含稳定 `id/providerId`、显示文案、section、order、safety 与 availability。项目面板若以 ZeroEngine 业务包为能力底座，可用 `zeroEngineCapabilityPackages` 明确列出包 ID；工作台会显示 `ZE`，并在提示中列出能力来源和项目接入信息，避免把放在 `Assets` 下的项目适配误判成纯项目能力。provider 通过 editor-ui 的 `IEditorWorkspacePanelProvider.CreatePanel(panelId)` 延迟创建；需要画布布局的 panel 可实现 `IEditorWorkspaceFullWidthPanel` 横向铺满内容区，其他 panel 保持可读宽度约束；缺失、重复或异常 provider 不影响工具和系统页。

Dashboard 4.x 仍兼容外部 schema v1，并把它标记为“旧版入口”；第一方正式描述符必须使用 v2。v1 兼容将在首个 5.x 版本移除。

## 版本历史

### 未发布

- 工作区侧栏和内容区新增响应式模块归属标识，按能力所有权明确区分 `ZE` 与项目模块；ZE 薄适配的接入细节保留在 tooltip，窄侧栏不会因徽标截断原本可完整显示的面板名称。
- 面板 tooltip 同时保留用途说明，并分别标明能力来源、项目接入和技术来源包。

### 4.7.0

- 接入 editor-ui 1.5.0 typed workspace route：支持 owner deep link、来源面包屑、返回来源功能和 Domain reload 后的来源状态恢复。
- route 失败保持在当前工作台并显示明确原因；手动选择其他面板会清除旧来源上下文。

### 4.6.3

- 将可选 Project Atlas 1.0.0 加入官方包目录；Atlas 继续通过既有 schema v2 panel/provider 合同接入，Dashboard 不读取项目图谱语义。

### 4.6.2

- 同步 AutoBattle v2 headless、无引擎依赖的安装目录元数据，并移除 PvP 的未使用 AutoBattle 依赖。

### 4.6.1

- 系统页从项目 `Packages/manifest.json` 读取直接依赖的请求 Git pin，而非使用 Unity 的已解析显示标识；因此 Git 包的版本展示格式不会错误禁用安全安装入口。

### 4.6.0

- 系统页新增官方 ZeroEngine 包目录，清楚分组显示“已接入”“已安装基础能力”“可添加模块”和配置异常。
- 未安装模块可从当前 Dashboard 的完整 Git pin 一次安装目标和内部 ZeroEngine 依赖；带有效描述符的包完成后自动发现并接入工作台。
- 增加受保护、反向依赖检查与确认对话框的直接包卸载入口；不支持的来源、pin 漂移和历史聚合包会安全禁用操作并说明原因。

### 4.5.3

- 改用 Unity 2022.3 支持的 `GUILayout.BeginScrollView` 重载实现侧栏固定滚动槽，保持 4.5.2 的稳定宽度行为。

### 4.5.2

- 左侧工作区导航始终预留纵向滚动条槽位，避免滚动条按需出现时压缩分组与面板。

### 4.5.1

- 首页移除“首页总览 / 全部工具”入口，始终以左侧工作区面板作为主内容；返回首页不再清空当前面板。
- 搜索移入工作区侧栏并收窄为面板筛选，顶部仅保留首页、系统和帮助页面切换。

### 4.5.0

- 将工具库并入首页左侧“全部工具”，顶部只保留首页、系统和帮助。
- 迁移旧四页导航记忆，并隐藏已由内嵌面板承载的重复导航动作。

### 4.4.1

- 系统页明确区分“已安装”和“是否接入工作台”，移除容易误解的“未声明工具”。
- 已安装包按配置异常、已接入和无工作台入口分组；无入口包默认折叠，版本徽标保持紧凑。
- 修正工作区侧栏面板按钮越过右边界的问题；选中标记严格贴合按钮可视高度，导航和页面主体保留统一安全边距。

### 4.4.0

- 首页左侧模块分组支持拖拽排序、折叠和持久记忆；搜索期间匹配分组临时展开。
- 面板排序收口为组内拖拽，保持模块归属与连续分组布局。
- 侧栏支持拖动调宽并记忆；分组与面板采用两级视觉层次，面板拖柄仅在需要时强调。
- 导航分组视图按目录、搜索与排序变化缓存，未变化帧不再重复分组扫描。

### 4.3.0

- 首次打开延迟目录发现，重开复用当前 Domain 的目录快照；恢复的面板晚于工作台框架首帧创建。
- 首页左侧面板支持拖拽排序、持久记忆和恢复默认顺序。

### 4.2.0

- 新增独立帮助页，移除工作区与工具列表的常驻说明抽屉。
- 记住上次页面、面板、搜索、筛选和主要滚动位置。
- 支持 typed action provider 通过 editor-ui 导航接口切换现有内嵌面板。

### 4.1.0

- 重排为首页、工具库、系统三页，面板与主流程合并到首页，诊断集中到系统页。
- 工具行改为 surface 优先，次要动作收入“更多”，说明改为 tooltip 和自适应上下文栏/覆盖层。
- schema v2 新增向后兼容的 `contentType`；资料入口与可执行动作分层展示。

### 4.0.0

- 唯一顶栏入口改为 `ZGS/工作台`，正式入口由 typed action provider 执行。
- 新增 schema v2、六类任务导航、动态项目范围、高级/维护筛选和 action 级安全状态。
- 保留外部 schema v1 的 4.x 兼容执行与诊断。

### 3.2.0

- 新增工作区页面、显式 panel descriptor/provider 绑定和单面板生命周期隔离。
- 工具行移除重复常驻说明，增加统一帮助抽屉和测量式响应布局。

### 3.1.1

- Dashboard shell、正式模块描述符与动作 tooltip 使用简体中文，技术 ID、菜单路径和安全语义保持不变。
- V2 信息架构、Formula Studio 合并与 POB rollout 证据见[归档 spec](../docs/specs/2026-08-10-zeroengine-dashboard-v2-information-architecture.md)。

### 3.1.0

- Tools 与 System 两页替代分散的 Installed/Diagnostics Tab，并在窄窗口切换为紧凑模块选择器。
- 增加 section/surface 描述符元数据、冲突诊断、渐进式 Details 和紧凑 action row。
- Formula Catalog/Workbench 在 Dashboard 中显示为一个 Formula Studio surface。

### 3.0.0

- 使用公共 Editor UI 视觉合同，并要求消费工程直接 pin editor-ui 1.0.0。
- 保持描述符发现、挂载、执行、安全和诊断语义不变。

### 2.1.0

- 支持适配入口挂载到已安装宿主模块，避免消费项目专属 Tab。
- 优化模块、工具卡片和状态页的 IMGUI 视觉层级。
- 设计与发布证据见[归档记录](../docs/specs/2026-08-09-zeroengine-dashboard-adapter-polish.md)。

### 2.0.0

- 使用声明式模块发现替代中央硬编码和条件编译。
- 移除第三方插件探测、网络包安装、YooAsset 自动配置和数据清理入口。
- 增加确定性冲突/替代处理、安全确认与诊断。

### 1.0.0

- 从主包独立出来。


## Consolidation dependency correction

The 4.7.1 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.favorites -->

# ZeroEngine Favorites

Editor-only personal grouped asset & prefab favorites, quick-switcher popup, and prefab history tool for Unity 6+ built on the ZeroEngine Editor UI 2.0 Design System.

## Features

- **Per-workspace local persistence**: Stores personal groups and entries atomically in `UserSettings/ZeroEngine/Favorites.json` (with `.bak` recovery and schema/corrupt-file protection) and prefab history in `UserSettings/ZeroEngine/FavoritesPrefabHistory.json`, keeping Plastic/Git working copies clean.
- **Stable asset identity (`GUID + localFileId`)**: Tracks moved/renamed assets and sub-assets accurately. Assets temporarily absent across VCS branches stay preserved as unavailable (`暂不可用`) rather than being silently deleted, and never auto-rebind to a different GUID by path.
- **Multi-group membership & aliases**: Pin the same Prefab, ScriptableObject, Scene, Material, or Folder into multiple task groups with Morandi color rails, custom display aliases, and notes without renaming original files.
- **Zero-friction drag & drop**: Drag assets from Project into any group, reorder across groups, or drag favorite assets directly into Scene View, Hierarchy, or Inspector ObjectFields without stealing current `Selection`.
- **Three access surfaces**:
  - Dockable UI Toolkit window (`Window/ZeroEngine/Favorites`)
  - Instant hotkey quick-switcher popup (`Alt+Shift+F`)
  - ZeroEngine Dashboard embedded panel (`ZGS > 工作台 > 常用收藏`)
- **Data Manager bridge**: `[ManageableData]` assets can open in the bundled Data Manager.

Since Authoring 1.1, Favorites uses the workbench, the Window menu and the existing shortcut. Projects that rely on the extra `ZGS/常用收藏` and `ZGS/快捷收藏浮窗` aliases can enable the `ZEROENGINE_FAVORITES_ZGS_MENU_ALIASES` scripting define. The window, personal groups, preferences and shortcut identity stay the same.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.asset-budget -->

# ZeroEngine Asset Budget

ZeroEngine Asset Budget 是跨项目的纯 **Editor-only** 资源包体与内存预算审计工具（零运行时程序集、零包体侵入），接入 `ZGS > 工作台` 提供只读扫描、安全项确认修复、JSON 报告导出及 EditMode 回归门禁辅助。

## 核心能力

- **贴图显存与导入审计**：
  - 识别超出阈值的未压缩 `RGBA32` 贴图并估算 `BC7 (CompressedHQ)` 显存与包体节省（自动跳过 `NormalMap`、非 4 倍数尺寸及默认跳过 `FilterMode.Point` 像素图）；
  - 识别非 `Point` 滤镜且缩放后尺寸非 4 倍数的 NPOT 贴图（会静默回退 RGBA32 占用 4× 显存）；
  - 识别 Lightmap EXR 开启 `mipmapEnabled` / `streamingMipmaps` 或未设 `ignoreMipmapLimit`（安全一键修复）；
  - 可选识别 3D PBR 法线/线性通道图（`_ORM`/`_Mask`/`_Roughness`/`_Metallic`/`_AO`）色域错配（安全一键修复）；
  - 识别开启 `isReadable` 造成 CPU+GPU 双倍常驻内存的贴图（仅告警，需人工确认无脚本读像素）；
  - 识别开启 `mipmapEnabled` 的 2D `Sprite` 贴图（多占 33% 显存）。
- **静态网格审计**：扫描超过体积阈值的 `.asset` 网格，报告 `m_IsReadable = true` 与 `m_MeshCompression < Medium (2)`。自动安全修复仅启用压缩，不自动关闭 `m_IsReadable`（避免误伤 `MeshCollider` 或运行期网格读取）。
- **长音效与单声道陷阱审计**：
  - 扫描 `DecompressOnLoad` 且时长超过阈值的 `AudioClip`，估算解码常驻 PCM 内存并支持安全切换为 `CompressedInMemory`；
  - 识别 `forceToMono=true` + `normalize=true` 峰值爆音陷阱（Error，支持安全一键关闭 `normalize`）；
  - 扫描强制单声道的 16-bit 立体声 WAV 相位抵消损失（默认 `> 2.5 dB` 报 Error，提醒保留立体声）。
- **可选首次导入自动化（`AssetIntakeProfile` + `AssetIntakePostprocessor`）**：
  - 默认零侵入（未创建并启用 `AssetIntakeProfile` 时完全空操作，不覆写 `GetVersion()`，不引发全仓重导）；
  - 启用后严格只在 `assetImporter.importSettingsMissing == true` 的全新资产首次导入时按路径/后缀套用 Pixel Sprite / UI Sprite / 3D PBR / Lightmap EXR / BGM / LongSfx / 3D Model 预设，绝不篡改已有 `.meta` 或已有平台覆盖。
- **超大字体与动态 TMP 图集预算审计**：
  - 扫描超过体积阈值的 `.ttc/.otf/.ttf` 字体二进制（提示改用静态图集或子集化）；
  - 扫描超过磁盘预算（默认 `4 MiB`）的动态 `TMP_FontAsset`（提示清理动态字形缓存并控制图集页尺寸）。
- **材质死自发光审计（POB Wave D）**：扫描 `Universal Render Pipeline/Lit` 材质中黑色无贴图却开启 `_EMISSION` 的冗余变体，安全修复同步禁用 `_EMISSION` 并写入 `EmissiveIsBlack`（`m_LightmapFlags=4`）防止重导入复发。
- **URP 变体与播放器构建设置审计（POB Wave E/O1，按需开关）**：
  - 识别无 `TerrainData` 项目中仍开启的 `m_SupportsTerrainHoles` 以及未使用的 `m_ReflectionProbeBlending` / `m_ReflectionProbeBoxProjection`；
  - 识别 Windows Standalone 冗余 `Direct3D12` 图形 API 及非 `OptimizeSize` 的 IL2CPP 代码生成设置。

## 入口

安装后从 `ZGS > 工作台` 的「质量与性能 → 资源与内存预算」打开面板，或右键 `Create > ZeroEngine > Asset Budget > Asset Budget Profile` 创建项目配置档。

## EditMode 回归门禁示例

```csharp
var report = AssetBudgetScanner.Scan(profile);
string summary = AssetBudgetScanner.FormatSummary(report);
Assert.That(report.findings.FindAll(f => f.severity == BudgetSeverity.Error), Is.Empty, summary);
```

## 安全边界

- 默认扫描为纯只读操作，不会修改任何资源或触发版本库提交。
- 批量修复必须经弹窗显式确认，且仅处理 `autoFixSafe == true` 的项（`NormalMap`、`FilterMode.Point`、`isReadable` 均不自动修改）。

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.data-toolkit -->

# ZeroEngine Data Toolkit

ZeroEngine Data Toolkit is a reusable Unity package for marking, browsing, searching, inspecting, and validating project data assets.

Version 2.3.0 preserves the existing browser and imports
P6's deterministic `ConfigValidationReport`, issue/severity contracts and Markdown
writer. Projects supply their own validators and output paths.

The Data Toolkit editor assembly is under `Editor/DataToolkit` in the Authoring package.

Version 2.3.1 requires Editor UI 1.5.0 for typed workspace routes. Git UPM consumers should pin the Editor UI package at the same tested commit.

Version 2.1.1 adds project-configurable Data Toolkit UI text while keeping English defaults. It requires a direct Git pin for `com.zerogamestudio.zeroengine.editor-ui@1.4.0` at the same commit. Git UPM dependencies do not resolve same-repository sibling packages transitively.

The browser hides an asset count before it would truncate a title that otherwise fits. Full names and counts remain available in row tooltips.

Version 2.0.1 localizes the Dashboard host label and description to Simplified Chinese; project adapters and menu routes remain compatible.

## Embedded Workspace Panel

Dashboard adapters can reuse the complete Data Toolkit view without opening another window:

```csharp
return new DataToolkitWorkspacePanel(ExampleDataToolkitRegistration.CreateProfile);
```

The embedded panel fills the workspace canvas and shares the standalone window's inspectors and `EditorPrefs` state, including selected type/asset, searches, column widths, and scroll positions.

To open a specific data category, pass the managed type's `AssemblyQualifiedName` as the subroute ID in an `EditorWorkspaceRoute`. The panel resolves it against the current project's discovered data types.

## Project Profile

Projects register a profile at editor load time:

```csharp
using UnityEditor;
using ZGS.DataToolkit.Editor;

[InitializeOnLoad]
public static class ExampleDataToolkitRegistration
{
    static ExampleDataToolkitRegistration()
    {
        DataToolkitProjectRegistry.RegisterDefault(CreateProfile);
    }

    public static DataToolkitProjectProfile CreateProfile()
    {
        return new DataToolkitProjectProfile(
            new DataToolkitProjectSettings(
                projectId: "Example",
                windowTitle: "Example Data Manager",
                menuPath: "Tools/Data Manager",
                editorPrefsPrefix: "Example_DataManager",
                searchRoots: new[] { "Assets/Data" },
                excludedPaths: new[] { "Assets/Data/Generated" },
                defaultInspectorMode: DataToolkitDefaultInspectorMode.LazyPreview,
                uiText: new DataToolkitUiText(dataTypes: "数据类型", assets: "资产")));
    }
}
```

## Manageable Data

Data types are shown when they are non-abstract `ScriptableObject` types marked with `ZGS.DataToolkit.ManageableDataAttribute`. Existing projects that already define a project-local `ManageableDataAttribute` remain supported for compatibility.

```csharp
using UnityEngine;
using ZGS.DataToolkit;

[ManageableData]
public sealed class ItemData : ScriptableObject
{
}
```

### Editor-only type registration

Version 2.2.0 adds explicit registration for project and vendor ScriptableObjects that cannot carry an attribute. Create a project settings copy with the additional types:

```csharp
var settings = new DataToolkitProjectSettings(
    projectId: "Example", windowTitle: "Example Data Manager",
    menuPath: "Tools/Data Manager", editorPrefsPrefix: "Example_DataManager",
    searchRoots: new[] { "Assets/Data" }, excludedPaths: System.Array.Empty<string>())
    .WithAdditionalManageableTypes(new[]
    {
        typeof(UnityEngine.Timeline.TimelineAsset),
        typeof(UnityEngine.Rendering.VolumeProfile)
    });
```

Register types in the project's Editor assembly, referencing each type's owning assembly there. The toolkit has no Timeline, render-pipeline or gameplay dependency. The type list is copied, filtered to concrete closed ScriptableObject types and deduplicated. It augments the existing attributed types in the window and diagnostics. Reapplying the method replaces the explicit list on a new settings copy; it does not modify the original settings or global attributed discovery. The original constructor and no-argument discovery API remain available.

Asset searches continue to use the active settings' roots and exclusions. Their cache is scoped to the settings instance, so two profiles with the same project ID do not share results from different roots. Explicit registration does not expand asset search roots or provide a specialized inspector: existing providers and Unity's native fallback keep ownership of editing.

## Inspector Coverage

Custom inspector providers can make high-value data types first-class. Types without custom providers fall back to the configured default inspector mode. Use **Diagnostics** in the window header to review current type coverage and asset counts.

## Release Checklist

Before updating a production project:

1. Run Data Toolkit package EditMode tests.
2. Run the consuming project's Data Manager integration tests.
3. Review `CHANGELOG.md`.
4. Run the designer acceptance checklist in `Documentation~/DesignerAcceptance.md`.
5. Pin the consuming project to a reviewed tag or commit.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.inspector -->

# ZeroEngine Inspector

**Visual, non-invasive UI Toolkit Inspector layouts & safe draft diff review for Unity Editor.**

ZeroEngine Inspector turns dense `ScriptableObject` and `MonoBehaviour` configurations into clean, per-script UI Toolkit workbenches — without forcing attribute clutter into your runtime C# code, and with Git-style draft diff review, atomic rollback recovery, and full Unity Undo before any asset is written to disk.

> 中文完整手册请见 [Documentation~/README.zh-CN.md](Documentation~/README.zh-CN.md) ｜ 5-Minute Quick Start: [Documentation~/QuickStart.md](Documentation~/QuickStart.md)

---

## Why ZeroEngine Inspector?

- **Zero code intrusion**: Author layouts visually once per script (bound by script GUID + local file ID) and apply them across every matching `ScriptableObject`, Prefab, or scene component — including third-party or read-only scripts.
- **Safe Draft & Diff Review**: Tune values in an isolated draft, inspect exact before/after diffs with per-field revert, detect external disk modifications (stale-file guard), recover atomically on write errors, and roll back cleanly with Unity `Ctrl+Z`. Since Authoring `1.2.0`, domain editors can also open a standalone single-asset `InspectorDraftSession` (`Open` / `Review` / `Revert` / `Apply` / `Reload` / `IsOpen`) without enabling the shared Inspector panel, while staying mutually exclusive with `InspectorWorkbenchSession` and `InspectorReview`.
- **100% UI Toolkit Design System**: Built on `ZeroEngine Editor UI 2.0` (`Tokens.uss` / `Layout.uss` / `Controls.uss` scoped strictly under `.ze-root`) with automatic Dark/Light Unity skin support, responsive narrow/medium/wide breakpoints, meter sliders, dual range sliders, 2D aim/vector pads, segmented switches, inline audio previews, and short-field pairing.
- **Zero Hard Dependencies — Odin Coexistence Included**: Requires no Odin Inspector, no URP/HDRP, no TextMeshPro, and no cloud account. If Odin Inspector is installed in your project, the isolated `ZeroEngine.Inspector.Odin.Editor` bridge activates automatically (`ODIN_INSPECTOR`) without breaking existing Odin serialization or custom `OdinEditor` tools.
- **Optional Agent / CLI Proposal Bridge**: Includes an opt-in single-field review proposal API (`InspectorReview`) and optional Unity Pipeline read-only query adapter (`ZeroEngine.Inspector.Pipeline.Editor`) — agents can draft a value, while a human explicitly accepts or discards in the Diff window.

---

## Requirements & Compatibility

| Item | Support |
|---|---|
| **Unity Versions** | Unity `2022.3 LTS` (`2022.3.62f3` compile-verified floor) and Unity `6000.x` (tested on `6000.3`, `6000.6`, `6000.7`) |
| **Render Pipelines** | Built-in, URP, HDRP (Editor UI only; zero shader/SRP dependency) |
| **Install Modes** | UPM (`editor-ui 2.0.0-preview.1` + `preview 0.4.0-preview.2` + `inspector 0.12.0-preview.1`) **or** standalone `Assets/ZeroEngine/Inspector/` commercial bundle |
| **Optional Adapters** | Sirenix Odin Inspector (`ODIN_INSPECTOR`), Unity Pipeline (`1.0.1 <= v < 2.0.0`) |
| **Player Build Impact** | Zero runtime code in `editor-ui` and `inspector` (Editor-only assemblies); `preview` ships a tiny read-only feature-gate registry |

---

## 5-Minute Quick Start

1. **Install** the three UPM packages (`editor-ui`, `preview`, `inspector`) or import the standalone `Assets/ZeroEngine/Inspector/` bundle into a clean or backed-up project.
2. Open **Tools → ZeroEngine → Inspector → 开始使用** (Start Window). Opening the window is strictly read-only; the shared Inspector is **off by default**.
3. Enable the shared Inspector session (**启用共享 Inspector**).
4. **Try a Sample (zero dependencies)**:
   - **Hero Ability Lab** (`Samples~/HeroAbilityLab`): Select `Crimson Slash.asset` and `Glacial Nova.asset` together to test range sliders, 2D knockback pads, multi-asset switching, draft diff, Unity Undo, and polymorphic `[SerializeReference]` step picking via `ZeTypePickerPopup`.
   - **Studio Light** (`Samples~/StudioLight`): Select `Studio Light.asset` or `Studio Light Rig.prefab` to test per-component layouts, Gizmo preview, and single-field proposal rehearsal (`Tools → ZeroEngine → Inspector → Studio Light`).
5. Select any of your own `ScriptableObject` assets or `MonoBehaviour` components and choose **Assets → 编排共享表单** / **Assets → 调参工作台**, or call `InspectorWorkbench.Open(asset)` / `InspectorWorkbench.OpenLayout(component)` from Editor code.

---

## Safety, Recovery & Upgrade Boundaries

- **Default-off & Non-destructive**: Existing custom editors keep precedence unless you explicitly enable shared Inspector routing. Turning off the session immediately restores the standard Inspector.
- **Layout Storage**: Authored layouts are saved as standard Unity `ScriptableObject` assets under `Assets/ZeroEngine/Development/InspectorLayouts` (keep their `.meta` files under version control).
- **Stale File & Interrupted Write Guard**: If an asset changes on disk while a draft is open, writes halt immediately to protect external edits. If a write fails mid-flight, recovery restores the byte-verified backup and blocks further ZE writes to that file until you confirm the version to keep.
- **No Network or Telemetry**: Zero hidden HTTP calls, zero analytics, zero license-server calls.

---

## Documentation Index

- **Quick Start (EN / ZH)**: [Documentation~/QuickStart.md](Documentation~/QuickStart.md)
- **中文完整手册**: [Documentation~/README.zh-CN.md](Documentation~/README.zh-CN.md)
- **Asset Store Listing Kit**: [Documentation~/ASSET_STORE_LISTING.md](Documentation~/ASSET_STORE_LISTING.md)
- **Asset Store Compliance Checklist**: [Documentation~/ASSET_STORE_CHECKLIST.md](Documentation~/ASSET_STORE_CHECKLIST.md)
- **Changelog**: [CHANGELOG.md](CHANGELOG.md)
- **License & Notices**: [LICENSE.md](LICENSE.md), [Third Party Notices.txt](Third%20Party%20Notices.txt)

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.preview -->

# ZeroEngine Preview

## Read-only session card

In an Editor assembly reference ZeroEngine.Preview.Editor and call PreviewSessionView.Build(declaration)
with the existing descriptor. It takes a snapshot, checks registered metadata and shows session state
and the production default. It never scans project assets, locates providers, registers a gate, or writes
a setting. Rebuild it after an explicit session change. To see it in the three-package trial, open
Tools → ZeroEngine → Inspector → 开始使用. Runtime builds do not include the card.

Portable control of default-off declarative feature gates, development previews and build-isolation audits. Runtime code contains no project types or player-storage APIs. The Editor panel is an adapter-driven view hosted by ZeroEngine Editor UI.

## Declarative feature gates (trunk-based staged delivery)

Every new feature, prototype or major rework starts **default-off** behind an independent feature gate so teams can commit small, compilable slices directly to `/main` without hoarding thousands of local pending files or contending on a single central registry file:

- `FeatureReleaseStage`:
  - `InDevelopment` (default): active staged development; hard-locked off in Release Player builds, opt-in per Editor preview session.
  - `DisabledByDefault`: ready/soaking dark-launch gate; stays off by default until explicitly promoted.
  - `Released`: explicitly promoted to production (`ProductionEnabled == true`), retained until temporary preview hooks are removed per `PreviewAdoptionPlan`.
- Declare each gate inside its own feature file or folder (zero shared-file merge conflicts):
  - `[FeatureGate(id, title, stage, DevelopmentAssetRoots = ...)]` on a feature type or static field,
  - `IFeatureGateProvider` for strongly-typed multi-gate modules, or
  - `FeatureGateAsset` (`Create > ZeroEngine > Preview > Feature Gate`) stored inside the feature's isolated folder.
- `FeatureGateRuntime.IsEnabled(id)` is fail-closed (`false` when unregistered, without mutating runtime defaults). `FeatureGateRuntime.Gate(descriptor)` and `FeatureGateRuntime.CreateToggleRegistration(descriptor)` share the same underlying `PreviewRuntime.Feature` toggle and session-reset semantics.
- `FeatureGateDiscovery.DiscoverAll()` discovers attributes, providers and `FeatureGateAsset` assets via `TypeCache` / `AssetDatabase` (skipping test assemblies by default) and `BuildRegistrations(...)` merges them cleanly with custom host `PreviewRegistration` adapters (such as parameterized `Selection` previews).
- `FeatureGateIsolationAudit.Evaluate(descriptors, shippedPaths)` and `FeatureGateBuildGuard.EvaluateCurrentBuild(...)` verify read-only that unreleased gates (`Stage != Released`) never leak declared `DevelopmentAssetRoots` into enabled `EditorBuildSettings.scenes`, `Resources/`, or caller-supplied Addressables/build paths. Call `FeatureGateBuildGuard.AssertClean(report)` in build preprocessors or CI checks.

## Preview controller and adapters

Each `PreviewRegistration` combines one stable `PreviewDefinition` and one `IPreviewAdapter`. Definitions distinguish toggles, parameterized selections and informational entry points. A `PreviewController` validates requests, rejects production mutations, serializes pending operations and resets adapters on failure. `PreviewEditorLifetime` ends project operations before PlayMode exit and assembly reload. Supply its `IsTransitioning` to the host context so entering and leaving PlayMode both reject new mutations. Lifecycle reset on world teardown can differ from a live-session failure/disposal reset; the latter should restore any replaced runtime selection. Adapters restore only state and resources they own; reset must be idempotent. A reset while an async start is pending blocks replacement starts until that original operation completes and is cleaned.

`PreviewRuntime.Feature(id, productionEnabled)` supplies an explicit production default and an Editor-only session override. Defaults remain authoritative in Player. Runtime subsystem registration clears session overrides and event listeners for fast Play; hosts rebind their listeners after entering Play. Project wrappers should expose primitive values so consumers need not acquire an Editor dependency.

`PreviewControlsPanel` reads the same registrations used by command adapters, rendering a top-level read-only `FeatureGateInventory` summary strip (counts of `InDevelopment`, `DisabledByDefault`, `Released`, session-active gates and legacy previews) with one-click stage/group filter pills, live search, and a responsive master-detail split (scrollable status-badged feature list on the left; release stage, declared `DevelopmentAssetRoots`, controls and adoption plan on the right). `PreviewController.SummarizeFeatureGates()` and `ExecuteAsync("status", "all")` surface the same read-only counts for console and CI queries. Selection previews require a unique candidate ID; merely viewing or querying never selects candidates, writes preferences or edits production content. A host may offer an explicit Dashboard-only startup preference through its adapter. That preference is separate from Console/session overrides and player saves.

The panel derives any number of preview groups from `PreviewDefinition.Group`. A host may use names such as `开发中`, `正式版` or `下个版本` to organize a development batch and pass an initial group to `PreviewControlsPanel(controller, initialGroup)`. Filtering keeps the original controller, adapters and independent feature controls; it never starts a group or changes release status. Use the content registry for actual version targets and release evidence.

Development progress, target version, actual release and production activation remain separate. Use the existing Development Content package for the content registry and version plan. `PreviewAdoptionPlan` reports each feature's release stage, production binding, permanent resources, development-only integration and required checks. It does not adopt a feature, change a release status or delete arbitrary source files. An unregistered binding is reported as incomplete, never inferred from a `Preview` filename.

Preview IDs are stable, lowercase identifiers; `all` is reserved for read-only group queries. Undefined capability values are rejected at declaration. Controllers and adapters run on the Unity main thread. Async adapters must bound their work and settle pending tasks during reset; the controller fences late completions instead of starting an overlapping replacement.

## Host integration

1. Declare per-feature gates inside each feature's own file (`[FeatureGate]`, `IFeatureGateProvider` or `FeatureGateAsset`), keeping unreleased assets under isolated `DevelopmentAssetRoots`.
2. Merge `FeatureGateDiscovery.DiscoverAll()` with any project-specific custom adapters via `FeatureGateDiscovery.BuildRegistrations(...)` in the host composition root.
3. Supply an honest development/play/transition context and attach one `PreviewEditorLifetime` to the controller.
4. Run `FeatureGateBuildGuard.EvaluateCurrentBuild(...)` in build preprocessors / CI to catch leaked unreleased development assets early.
5. Declare adoption/cleanup boundaries before promoting a gate from `InDevelopment` / `DisabledByDefault` to `Released`. Finish candidate validation and target-specific runtime checks before changing production references.

Package tests use synthetic adapters and in-memory assets; they cover identity, invalid queries, production rejection, candidate selection, async reset races, failed starts, cleanup failures, declarative discovery, fail-closed defaults, build isolation leak checks and read-only adoption reports. They never edit project/user configuration.

## Installation

For package tests, select a full delivery that includes `Tests/`, include `com.zerogamestudio.zeroengine.authoring` in the consumer manifest's `testables` array and run `ZeroEngine.Preview.Tests.PreviewContractTests` and `ZeroEngine.Preview.Tests.FeatureGateContractTests`. See [Unity package testing](https://docs.unity3d.com/cn/current/Manual/cus-tests.html).

## Inspect a session / 只读预览清单

FeatureGateInventory.Summarize returns an observation. WasEnabled(id),
the session total and FormatClosedList use the captured state in the
summarizer, even if someone changes a switch later. Take another snapshot
for a live answer. The legacy three-argument constructor keeps its supplied
count. An observed session override grants no production change.

预览面板保留原有启用和重置规则。窄窗切换到下拉筛选，分组不再挤压搜索框。
自动化可读取清单说明范围，禁止把本次会话已开启当作生产已开放。

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.asset-catalog -->

# ZeroEngine Asset Catalog

Editor-only reusable contracts for a reviewable, shared Unity asset catalog.
It contains stable asset identity, taxonomy/proposal validation, local snapshot
search, Catalog API transport, classification exchange validation, Windows
Credential Manager/macOS Keychain secret storage, and personal OpenAI-compatible
AI recommendations.

The package intentionally does not reference POB, Asset Inventory, project
folders, a shared SQLite file, or an AI gateway. A consuming project provides
its adapter, preview provider, project ID, endpoint, and UI.

Production consumers must reference a tested Git commit and keep all
ZeroEngine package pins aligned. `file:` package references are only for
temporary local debugging and must not be handed off.

Personal AI calls are explicit user actions. The client sends at most 40
already-retrieved candidates, rejects absolute paths and unlisted identities,
and never writes an answer back to the shared catalog.

Asset Catalog 0.1.2 supplies the Editor implementation of Windows credential
storage and the OpenAI-compatible chat transport for Particle Catalog.
Asset Catalog uses its existing credential targets and UTF-8 credential bytes.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.particle-catalog -->

# ZeroEngine Particle Catalog

Editor-only reusable core for particle asset catalogs.

It provides schema v2, bilingual taxonomy search, validated JSON persistence,
local Ollama visual classification, and a fixed DeepSeek recommendation client.
Consumer projects provide asset scanning, UI adapters and the catalog location.

Particle Catalog 0.1.2 uses Asset Catalog 0.1.2 for its Editor chat transport
and Windows credential store. For Git UPM, pin both packages to the same tested
ZE commit. The particle API key still uses
`ZeroEngine.ParticleCatalog.DeepSeekApiKey` with UTF-16 bytes on Windows and
session storage on other platforms.

The DeepSeek client uses `https://api.deepseek.com/chat/completions`, model
`deepseek-v4-flash`, non-thinking JSON output, at most 40 candidates, and at
most 1200 output tokens. API keys are never stored in project files.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.capture -->

# ZeroEngine Capture

Editor-only background camera capture for Unity 6000.6 or newer. No ZE gameplay,
Timeline, test-runner, CLI or network dependency. No Player assembly is shipped.
Compatibility is a validation target until the package spec records both runs.

```csharp
using ZeroEngine.Capture;

// In an existing isolated Editor PlayMode scenario, after camera readiness:
using (var capture = BackgroundCapture.Start(
    new CaptureOptions { OutputRoot = externalArtifactRoot },
    () => currentGameplayCamera,
    () => explicitOverlayCanvases))
{
    // Await the project's existing gameplay route and verify its assertions.
    capture.Complete();
}
```

Call on Unity's main thread. The session samples end-of-PostLateUpdate with
fixed simulation time (default 60 Hz, recording 30 fps). By default (`OutputMode = CaptureOutputMode.Mp4Pipe`, `Crf = 18`), raw RGB24 frames stream directly over a windowless `ffmpeg` stdin pipe (`h264_nvenc` with automatic `libx264` fallback) to `{Label}.mp4` with **zero intermediate PNG frames on disk** (emitting a `video_review.py`-compatible `capture.json`). Pass `OutputMode = CaptureOutputMode.PngSequence` only when frame-exact lossless PNGs are explicitly needed. It does not wait for Game-view presentation or change window focus. Unity still requires a functioning interactive graphics device; this is not performance data.
Project adapters own camera switching, scene/save isolation and gameplay input.
For a still game/panel image, call `BackgroundCapture.Screenshot(options, camera,
overlays)`. It uses the same camera path without changing capture timing. This
does not capture Editor windows or the SO Inspector; use the native Editor/UI
evidence route for those, and validate serialized references separately.
Only explicitly supplied root overlay canvases are temporarily rendered with the
camera. No scene search, business logic or production asset writes occur here.
Overlay capture must preserve the gameplay camera's visibility mask: a Canvas on
Default must not make otherwise excluded world content appear in the recording.
The explicit UI canvases/renderers temporarily borrow an already visible camera
layer and restore it synchronously, including on write failure. A camera with a
zero culling mask can capture its background, but must have a visible layer
configured by its owner to capture nonempty overlays. This case fails explicitly
instead of silently losing UI or revealing excluded scene objects. UI and a world
Renderer sharing one GameObject are likewise rejected if relayering is required.
Supplied uGUI trees rebuild their layout/graphic caches at capture resolution and
again after restoration. This preserves scale-sensitive text when the Game View
and capture have equal logical layouts but different pixel resolutions; no TMP or
project-specific rendering dependency is required by the implementation.
The native order of supplied overlay roots and nested sorting overrides is kept
when borrowing the camera: their orders are temporarily compressed into the top
of the highest existing sorting layer, then restored on both success and failure.
Version 0.1.2 restores sorting layers in camera space before switching the
roots back to Overlay, including in projects with custom sorting layers.
No layer configuration or world-renderer state is changed. This protects ordinary
sprite/UI ordering; custom render passes that draw after the UI still need their
own camera contract and are not made faithful by changing Canvas sorting.

`Complete()` publishes `capture.json` for the existing external media helper;
PNG names follow `<label>-0000.png`. Only call it after scenario success.
`Dispose`, cancellation, frame limit, reload or PlayMode exit retain incomplete
frames with `session.json`, never a success manifest. A timing discontinuity or
render/write exception fails the session and restores its borrowed state.
Default bound is 120 simulated seconds. Audio and automatic encoding/delivery
are deliberately outside this package. Do not classify recording FPS as game FPS.

Install from this repository's package path at a tested full Git commit, following
`docs/consumer-project-setup.md`. Local `file:` references are iteration only.
Add this package to the consumer's `testables` to run
`ZeroEngine.Capture.Tests.CaptureContractTests` (EditMode). Run a real isolated
PlayMode capture in each consuming project before promoting a version.


## Consolidation dependency correction

The 0.1.1 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.
