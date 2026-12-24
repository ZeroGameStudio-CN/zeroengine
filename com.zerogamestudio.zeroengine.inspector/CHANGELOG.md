# ZeroEngine Inspector · Change log

## 0.12.0-preview.4 · Local evaluation

为纯 UI Toolkit 保留态字段控件（`Meter` / `Interval` / `Switch` / `Segments`）补齐右键上下文菜单，支持「复制」、「粘贴」（兼容 Unity `Vector2(x, y)` 格式、类型校验、只读保护与 Undo 撤销）以及「复制属性路径」，与 Unity 原生 `PropertyField` 交互保持一致。

Added right-click context menu (`Copy`, `Paste` with Unity `Vector2(x, y)` support, finite/type guards, read-only gating & Undo, plus `Copy Property Path`) to retained UI Toolkit field widgets (`Meter`, `Interval`, `Switch`, `Segments`) for parity with native `PropertyField`.

## 0.12.0-preview.3 · Local evaluation

正式默认启用共享 Inspector（`FeatureReleaseStage.Released`）：安装后选中普通项目 `ScriptableObject` / `MonoBehaviour` 即开箱使用自动分组、搜索与顶部「工作台」入口，无需手动开菜单或右键；已有自定义 `CustomEditor` / `OdinEditor` 保持原样并在顶部提供轻量「工作台」按钮；仍可通过 `Tools > ZeroEngine > Inspector > 启用共享 Inspector` 一键关闭并持久化偏好。

Promoted `ze-inspector` to default-on (`FeatureReleaseStage.Released`): project `ScriptableObject` and `MonoBehaviour` targets now open with automatic sections, inline search, and a top Workbench button out of the box without manual menu toggles or right-clicking, while preserving custom `CustomEditor`/`OdinEditor` inspectors and keeping a persistent opt-out toggle in `Tools > ZeroEngine > Inspector`.

## 0.12.0-preview.2 · Local evaluation

按 Precision Studio · 克制莫兰迪配色全面改版 Inspector 工作台与组件选择器（依赖 `ZeroEngine Editor UI 2.0.0-preview.3`）：解除 616px/596px 窄栏瓶颈实现全宽 1px 细线分组排版、底线模式切换标签、3 列常用参数区，修复折叠箭头与布尔开关布局异常，并将 `ZeTypePickerPopup` 升级为去重两行、几何图标与底部上下文说明条的命令面板样式。

Redesigned the Inspector Workbench and polymorphic component picker with the Precision Studio · Morandi Dark/Light visual language (requires `ZeroEngine Editor UI 2.0.0-preview.3`): removed narrow center bottlenecks for full-width 1px hairline sections, underline mode tabs, 3-column pinned strips, fixed foldout/switch layout quirks, and upgraded `ZeTypePickerPopup` into a deduplicated command palette with Painter2D geometric glyphs and bottom context bar.

## 0.12.0-preview.1 · Local evaluation

全面迁移至 ZeroEngine Editor UI 2.0 UI Toolkit 设计系统（`ZeTokens` / `ZeWindowShell` / `ZeSectionCard` / `ZeDiffCard` / `ZeNoticeBanner` / `ZeEmptyState`），移除硬编码双套色板并统一 Dark/Light 主题与 `Vector2` 复合输入排版；新增 `Ctrl+F` / `Ctrl+S` / `Esc` 工作台快捷键、`InspectorChoiceGrid.DrawTypePickerButton`（直连 `ZeTypePickerPopup` 模糊搜索浮层）及 `Assets/` 零 UPM 依赖动态样式表回退加载。

Migrated all Inspector views onto ZeroEngine Editor UI 2.0 UI Toolkit Design System (`ZeTokens` / `ZeWindowShell` / `ZeSectionCard` / `ZeDiffCard` / `ZeNoticeBanner` / `ZeEmptyState`), removed hardcoded dual theme palettes, unified Dark/Light native controls and composite field layouts, added workbench keyboard shortcuts (`Ctrl+F` / `Ctrl+S` / `Esc`), `InspectorChoiceGrid.DrawTypePickerButton`, and UPM/`Assets/` dynamic stylesheet resolution.

## 0.11.0-preview.5 · Local evaluation

恢复提示跟随原资产的 GUID。移走该资产后，新建在同一路径的文件可以独立编辑。审阅窗保留本机诊断，不向命令客户端提供副本路径。

Follow the affected GUID across moves. Keep recovery details in the local
review window without exposing backup paths to command clients.

## 0.11.0-preview.4 · Local evaluation

遇到不能核实的恢复结果，阻止通过本工具再次写入受影响的资产，直到重启 Unity。工作台单独提供处理步骤和可复制的技术详情。

An unconfirmed rollback suspends ZE writes to affected assets for the rest of
the Editor session. The workbench separates recovery steps from local diagnostics.

## 0.11.0-preview.3 · Local evaluation

保存抛错或首次复读失败时，不把之后观察到的内容归为本次写入。恢复失败时提示核对副本、保护其他改动并重新导入。

Treat the write result as unknown if the save or its immediate read fails.
Show the original cause and recovery instructions before further edits.

## 0.11.0-preview.2 · Local evaluation

事务末尾发现模板冲突时，恢复单个资产前重新核对 GUID、元数据和已写入内容。临时文件占用时短暂重试恢复。持续失败或文件已变更时，保留原始字节副本并提示错误详情。

Recheck the saved bytes, asset GUID and metadata on every rollback attempt.
Bound recovery retries for transient file access failures. Keep an original
copy and error details when a safe replacement cannot be confirmed.

## 0.11.0-preview.1 · Local evaluation

增加开始使用窗口、无命令包起草示例、窄窗口布局，以及基于草稿身份的键鼠审阅。保存结果来自事务中的最终校验。

Adds a local start window, a Studio Light proposal exercise without Pipeline, responsive layouts and identity-bound review actions. Save results come from the transaction’s final verification.

The three-package compatibility trial targets Unity 2022.3.62f3 and Unity 6. Test existing
editor integrations and keep matching dependencies together when upgrading or rolling back.

## 0.10.0-preview.1 · Local evaluation

加入显式登记的单字段提案、来源指纹与人工审阅。保留原生表单和按脚本存储的模板。

Added single-field proposals with origin and content checks. Existing script layout identities remain in use.

This entry describes the working copy. No package registry, customer project
or marketplace release is implied. See README.md for integration limits.
