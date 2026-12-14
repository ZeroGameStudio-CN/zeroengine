# ZeroEngine Inspector · 0.11.0-preview.5

## 审阅灯光强度 · Review a light setting

导入 Studio Light。打开 Tools → ZeroEngine → Inspector → 启用共享 Inspector。选中 Studio Light.asset，通过本包的编排入口拖动字段，查看右侧布局。切换到调参工作台，在副本里把强度从 0.72 调到 0.9。先放弃一次，确认原值保持不变，再按需保存并用 Unity Undo 回查。

Import Studio Light, enable the shared Inspector and select Studio Light.asset. Drag a field in the type layout. In the tuning workbench edit the copy, discard once and compare with the original. Save only the reviewed value, then verify Undo. Component layout previews are read-only. Edit instance values in the actual Inspector.

## 不装 Pipeline，试一次从起草到撤销

1. 从 Package Manager 导入 Studio Light。打开 Tools → ZeroEngine → Inspector → 开始使用。
2. 核对包版本和会话状态，启用共享 Inspector。在 Project 中选中 Studio Light.asset。
3. 在 Inspector → Studio Light 下，依次选择「登记选中灯光的强度」和「试填一份强度草稿」。
4. 查看原值和草稿，先放弃一次。重新试填，确认后回读，再用 Unity Undo 撤销。若需持久恢复，请保存撤销结果。
5. 开着草稿时改动原配置。来源变化时应停止写入。放弃后按当前值重新起草。
6. 选择「移除本次登记」，退出前处理其他未保存草稿，关闭共享 Inspector。

在窄窗口里切换调参和编排。可用宽度达到 680 像素时可用并排视图。
原生字段和自定义绘制器继续使用各自的编辑逻辑。编辑组件实例请使用实际 Inspector。

## 首次使用 · Installation

三包试点的最低声明版本为 Unity 2022.3.62f3。其他 ZE 模块仍按各自清单验收。请先在可恢复的试用工程安装依赖，然后安装本包。
导入示例前检查是否已有同名内容，保留手动修改的副本。

Use a disposable or backed-up evaluation project. Install the dependencies below
before this package. If a sample is already present, preserve your edits before
reimporting it. The Unity version above is the manifest minimum.

- editor-ui 1.8.0-preview.1
- preview 0.4.0-preview.1

## 边界和恢复 · Limits and recovery

使用 Editor UI 与 Preview。项目未安装 Odin 时使用原生序列化绘制。安装 Odin 后需另测条件字段、回调、集合和对象引用。Agent 查询与草稿依赖可选 Pipeline 连接器。

If the source file changes, resolve the field and create a new proposal. The sample exposes only registered fields. The optional command cannot save. Disable the shared Inspector to return to the standard view. Back up any authored layouts before removing the package.

## 写入中断时

如果工作台暂停写入，磁盘和编辑器的内容可能不同。请勿通过其他窗口覆盖该配置。先另存仍需保留的编辑。展开“查看文件和原因”，核对磁盘文件、版本管理记录和提示中的原始副本。复制详情会包含本机路径。解除占用，确认要保留的版本后，正常重启 Unity 并核对目标数值。仅重新导入可能仍返回缓存的旧值。当前会话里对该文件的 ZE 保存会被拦截，其他文件仍可独立工作。恢复副本可能在隐藏的临时文件中，目录不可访问时也可能无法建立副本。

保留项目的 manifest.json、packages-lock.json、旧包和配置资产（含 .meta）。在隔离工程升级试用版时先保留自行修改过的示例目录。需要回退时保留新增内容，再一并恢复旧包、清单和原始资产。

If recovery is uncertain, protect other edits and compare disk, version history
and the recovery copy. Restart Unity normally and verify the saved value. An
in-session reimport can return stale values. This restriction covers ZE writes
to the affected asset only. Other tools and the default Inspector are independent.

## 本地评估 · Internal evaluation

详见包内 README.md。先确认保存路径和项目依赖，退出示例后按依赖逆序移除试用包。
示例和项目定义的资源需单独检查。试用绝不自动升级正式工程。

See README.md for the API and optional integrations. Remove trial packages
in reverse dependency order after checking project references. Imported samples
and user-created assets have a separate lifecycle. No account or model service
is needed for the core workflow.
