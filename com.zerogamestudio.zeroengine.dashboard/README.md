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

在消费项目的 `Packages/manifest.json` 中添加 Git UPM 依赖，并与其他 ZeroEngine 包固定到同一个测试提交：

```json
{
  "dependencies": {
    "com.zerogamestudio.zeroengine.dashboard": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.dashboard#<tested-commit>",
    "com.zerogamestudio.zeroengine.editor-ui": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.editor-ui#<tested-commit>"
  }
}
```

Dashboard 依赖 editor-ui 1.5.0 及以上。使用 Git UPM 时，请将两者显式固定到同一测试提交。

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
