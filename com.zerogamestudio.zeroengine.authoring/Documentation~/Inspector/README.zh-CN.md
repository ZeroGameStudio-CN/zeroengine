# ZeroEngine Inspector 使用手册（中文）

> 面向 Unity 策划与开发团队的 **零侵入 UI Toolkit 配置工作台与安全草稿 Diff 审阅工具**。  
> 英文主页见 [../README.md](../README.md) ｜ 5 分钟快速上手见 [QuickStart.md](QuickStart.md)

---

## 1. 核心定位与差异化优势

ZeroEngine Inspector 不要求你在运行时脚本里塞满编辑器特性宏，而是提供一套 **按脚本 GUID 绑定的可视化 UI Toolkit 编排工作台 + 安全草稿审阅流**：

1. **零代码侵入编排**：对任意 `ScriptableObject`、Prefab 或场景 `MonoBehaviour` 拖一次分组与控件，存成类型布局模板后，同脚本所有资产自动复用（支持第三方插件或只读脚本）。
2. **安全草稿与 Git 风格 Diff 审阅**：
   - 所有调参先进入隔离草稿，不直接写盘；
   - 保存前在改动清单中逐字段核对 `旧值 -> 新值`，支持单字段撤回；
   - 若草稿打开期间磁盘文件被外部工具或他人改动，自动触发 Stale 拦截，防止静默覆盖；
   - 写盘异常自动按字节指纹回滚恢复；落盘后仍完整支持 Unity 原生 `Ctrl+Z` 撤销。
3. **100% UI Toolkit 商业级控件库**：基于 `ZeroEngine Editor UI 2.0`，自动跟随 Unity Dark / Light 皮肤与窄/中/宽三档断点响应，内置刻度滑条（Meter Slider）、双端区间滑条（Range Slider）、2D 方向/坐标板（2D Pad）、分段开关、内联音频预览、短字段自动并排、虚拟化表格以及模糊搜索类型选择器（`ZeTypePickerPopup`）。
4. **零硬依赖 & Odin 无缝共存**：
   - 不依赖 Odin Inspector、URP/HDRP、TextMeshPro 或任何云账号；
   - 如果项目里已安装 Odin，`ZeroEngine.Inspector.Odin.Editor` 桥接程序集会自动启用（`ODIN_INSPECTOR`），在不破坏 Odin 序列化和既有 `OdinEditor` 的前提下共用分组与搜索体验。
5. **可选 AI / CLI 单字段提案审阅**：通过 `InspectorReview` 显式登记可审阅字段，由外部工具或脚本起草改动提案，最终由开发者在审阅窗内人工确认写入或丢弃（外部查询接口永远无写权限）。

---

## 2. 安装方式

### 方式 A：UPM 方式（团队内部 / ZE Registry）
按顺序安装以下三个兼容包：
1. `com.zerogamestudio.zeroengine.editor-ui`（`2.0.0-preview.1`）
2. `com.zerogamestudio.zeroengine.preview`（`0.4.0-preview.2`）
3. `com.zerogamestudio.zeroengine.inspector`（`0.12.0-preview.1`）

### 方式 B：商业单品目录方式（Asset Store / 零 UPM）
将导出的单品包直接导入项目的 `Assets/ZeroEngine/Inspector/` 目录即可编译使用，无需修改 `Packages/manifest.json`，无需安装任何外部依赖。

---

## 3. 五分钟实操流程

1. **打开起始页**：菜单选择 **Tools → ZeroEngine → Inspector → 开始使用**。该窗口只读检测当前 Unity 版本、安装方式、Odin/Pipeline 可选适配状态，**默认不接管任何 Inspector**。
2. **开启共享会话**：点击「启用共享 Inspector」。随时可以一键关闭，立即恢复原生视图。
3. **体验零依赖内置样例**：
   - **Hero Ability Lab**（`Samples~/HeroAbilityLab`）：选中 `Crimson Slash.asset`（或同时多选 `Glacial Nova.asset`）打开 **Assets → 调参工作台** 或 **Assets → 编排共享表单**，体验刻度滑条、范围滑条、2D 击退板、多资产切换对比、安全草稿 Diff 与 `Ctrl+Z`；也可通过 `Tools → ZeroEngine → Inspector → Hero Ability Lab` 体验 `ZeTypePickerPopup` 模糊添加原生 `[SerializeReference]` 多态步骤与安全提案草稿。
   - **Studio Light**（`Samples~/StudioLight`）：选中 `Studio Light.asset` 或 `Studio Light Rig.prefab`，演练单字段登记 → 起草提案 → Diff 放弃/确认 → `Ctrl+Z` 撤销全流程。
4. **编排你自己的配置**：
   - 在 Project 窗口右键任意 `ScriptableObject` 选择 **Assets → 编排共享表单** 或 **Assets → 调参工作台**；
   - 在任意 `MonoBehaviour` 组件右上角菜单选择 **编排类型布局**，或在编辑器脚本中调用 `InspectorWorkbench.Open(asset)` / `InspectorWorkbench.OpenLayout(component)`。
   - 快捷键：`Ctrl+F` 聚焦搜索框、`Ctrl+S` 打开草稿审阅、`Esc` 取消拖拽/关闭浮层、方向键微调滑条与 2D 坐标板。

---

## 4. 模板存储、安全护栏与升级回退

- **模板存储路径**：新建类型布局默认保存至 `Assets/ZeroEngine/Development/InspectorLayouts/`，请连同 `.meta` 文件一起纳入版本控制。
- **不破坏游戏运行与出包**：`editor-ui` 与 `inspector` 均为纯 Editor 程序集，不会打进任何 Player 包体；`preview` 仅含极轻量的只读门控注册表。
- **写入中断保护**：若写盘过程中发生磁盘/占用异常，工作台会暂停对该文件的后续 ZE 写入并提示展开「查看文件和原因」，请先核对磁盘文件与版本管理记录后再恢复。
- **回退方式**：
  - 临时停用：关闭「启用共享 Inspector」即可立刻回到 Unity / Odin 原生 Inspector；
  - 版本回退：UPM 项目同步回退三个包版本并保留已创作的布局 `.asset` 及 `.meta` 文件即可。
