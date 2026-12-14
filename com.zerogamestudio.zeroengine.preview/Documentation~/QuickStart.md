# ZeroEngine Preview · 0.4.0-preview.1

## 核对会话开关 · Check a session override

用现有开发预览入口查看开关清单，记录一次状态，再改变本次会话中的试验开关。旧快照应保持原值。重新查询可看到新结果。不要因此更改正式默认值。

Inspect the active development gates in a consuming workspace. Capture a summary, change a session override and compare with a fresh summary. The earlier summary retains its original values.

## 首次使用 · Installation

三包试点的最低声明版本为 Unity 2022.3.62f3。其他 ZE 模块仍按各自清单验收。请先在可恢复的试用工程安装依赖，然后安装本包。
导入示例前检查是否已有同名内容，保留手动修改的副本。

Use a disposable or backed-up evaluation project. Install the dependencies below
before this package. If a sample is already present, preserve your edits before
reimporting it. The Unity version above is the manifest minimum.

- editor-ui 1.8.0-preview.1

## 边界和恢复 · Limits and recovery

编辑器依赖 Editor UI。没有业务提供方时不会自动创建项目开关。退出前恢复自己的试用选项。先找出已引用的配置和适配器，再决定是否移除。

The host owns its gates, adapters and adoption decisions. A session choice grants no change to release settings. Check that each release gate still resolves to its intended default after leaving the preview.

## 本地评估 · Internal evaluation

详见包内 README.md。先确认保存路径和项目依赖，退出示例后按依赖逆序移除试用包。
示例和项目定义的资源需单独检查。试用绝不自动升级正式工程。

See README.md for the API and optional integrations. Remove trial packages
in reverse dependency order after checking project references. Imported samples
and user-created assets have a separate lifecycle. No account or model service
is needed for the core workflow.
