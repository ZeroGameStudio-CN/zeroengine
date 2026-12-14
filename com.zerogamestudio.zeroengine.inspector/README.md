# ZeroEngine Inspector

## Start in an empty project

Install Editor UI 2.0.0-preview.1, Preview 0.4.0-preview.2, then Inspector 0.12.0-preview.1.
These three local candidates are tested together. Use a copy of a project before an upgrade.
Open **Tools → ZeroEngine → Inspector → 开始使用**. Opening the window only reads state.
The Inspector is off by default. Check the Editor version, package source, session and optional adapters.
Enable the session explicitly to edit. There is no account, cloud service, Odin, URP or command package
requirement for the manual path. Existing custom inspectors keep precedence over the fallback inspector.

**Rehearse without a CLI**. Import Studio Light in Package Manager. Select Studio Light.asset.
Use the Studio Light menu to register the selected intensity, then choose 试填一份强度草稿.
The example proposes 0.85 (or 0.72 when starting at 0.85). Confirm the file and field.
Discard once. Try again, accept, check the value and use Unity Undo. Save the undo if it should persist.
The original asset changes only on acceptance. Revoke the temporary registration when finished.

**Upgrades**. Back up the current manifest, package lock, authored layouts and edited sample files.
Move the old sample out of Assets before importing another version. Keep layout assets and the original
.meta files. Close draft windows after deciding what to keep. Reloading scripts ends the registration and
the in-memory proposal. Roll back all three package pins together and restore the matching sample.
Check other packages before changing any shared dependency.

**Version policy**. The declared Inspector trial floor is 2022.3.62f3. Treat that as a test target
until your platform and integrations have passed the workflow above. Use the manual path on 2022.3.
The optional Pipeline assembly targets versions from 1.0.1 up to, excluding, 2.0.0.
InspectorAvailability.Read() reports installation and adapter state without asset names or values.
A loaded adapter still requires a command lookup on the intended Editor instance. The query never
authorizes a write. Use the directory and ze.inspector status before resolve or draft.

A Unity Editor package for arranging the real Inspector and reviewing edits to configuration assets. Enable **Tools → ZeroEngine → Inspector → 启用共享 Inspector**.

## Author once per script

Select a ScriptableObject configuration asset, a Prefab, or a scene GameObject and choose **Tools → ZeroEngine → Inspector → 编排选中的配置**. A GameObject with several eligible scripts opens a component picker. A component's own Inspector context menu also offers **编排类型布局**. Editor integrations can call `InspectorWorkbench.OpenLayout(component)`.

Set the asset category and cover color above the group list. Choose a section icon from its menu to distinguish timing, motion, resources or media. Drag fields into groups, rename them, and choose **控件** for a supported serialized field. While dragging, the field name follows the pointer and an insertion line marks the destination. Escape cancels the move. After a drop, the right pane briefly highlights the moved field when it matches the current filters. **保存模板** applies that type layout to assets or components using the same script, including existing prefab instances. The component workbench shows instance values read-only. Use the actual Inspector to change an instance value and Unity's normal prefab override and Undo controls to manage the change.

Layouts are identified by the script GUID and local file ID. Existing 0.1 and 0.2 layouts and their GUIDs remain usable. New layouts live in `Assets/ZeroEngine/Development/InspectorLayouts`. Duplicate layouts for a script are reported before saving.

Enable **短字段并排** in a group's menu to pair adjacent numbers or adjacent switches. In a narrow pane or with long labels, the fields stack in their original order. References, lists, charts and custom field drawers keep a full row. Existing type layouts retain their saved arrangement.

In an authored Odin asset Inspector, the group menu and search box focus the actual fields. A selected group retains its row layout and the original Odin controls. Clear the filter to restore the existing foldouts. Custom Odin editors can pass their active data branch to `ConfigFormInspectorAppearance.TryDrawFieldFocus` to include its visible fields in searches.

When same-script assets are selected together, the workbench shows its active sample and pinned artwork above both panes. Choose another sample to preview the same layout draft with its own values. The workbench and batch comparison use project captions and distinguish asset variants and duplicate file names. Hover over the sample to see its asset path.

## Controls

In the Inspector, meters put the scale, slider and exact value on one line when they fit. Interval fields use two exact endpoints. Longer labels and narrow panes wrap the controls, and segmented choices use a menu if the full option set exceeds the row. The same layout is used in workbench drafts. Switches show their state inside the control.

- **数值条** combines a slider and an exact numeric field.
- **双端区间** displays a Vector2 as the lower and upper ends of one interval.
- **二维坐标** displays a Vector2 as a point, with separate X/Y scales and numeric inputs. Drag inside the plot, release to apply or press Escape to cancel. Arrow keys adjust the focused point and Shift increases the step. The two visualizations share the original Vector2.
- **单行开关** puts a boolean label, its state and a toggle on one row.
- **分段选择** displays booleans and small non-flags enums as mutually exclusive options.

The author chooses units, scale, and accent per field. Exact numeric input can exceed the visual scale. Custom drawers, constrained fields and multi-object editing use their native behavior. Audio fields show a waveform and duration. In Edit mode, click the play button or a point on the waveform to audition the clip. The controls use Unity's Editor preview transport and disable themselves if it is busy or unavailable. Rectangle previews appear alongside their original fields.

## Asset names and reference links

The Odin Inspector uses a shared header for automatic and authored layouts. Pinned artwork opens its source in Project. In an authored layout click the values or **编辑常用参数** to expand the original editors. Hover over a reference for the field name and full asset path. When a numeric scale wraps, the exact value stays next to its label whenever space permits.

In a field's menu, enable **在首屏显示关联资源** to add a shortcut for an object reference or a list of references. The shortcut shows the source field and the referenced asset's name. Click it to locate the target in Project. Additional links page horizontally. The original field retains its drawer, picker and editing behavior.

A project's Editor adapter can register an authoritative name and context with `InspectorAssetPresentation.RegisterCaption<T>`. The default title comes from the inspected object. For string IDs that resolve through a catalogue, register the member with `RegisterReferenceKey<T>` and enable its shortcut in the layout. Both Inspector hosts and the workbench read the same links. On an Odin component, the links appear above its first visible authored section. A layout of single-field sections keeps its groups, including a single pinned reference. Workbench links follow draft values.

Editor integrations can use `InspectorChoiceGrid.DrawSelection` for an active item, and `InspectorChoiceGrid.DrawAddButtons` for commands. An add button returns the pressed index once. The caller owns the change and Undo. A single search result occupies one row, and longer result grids scroll after the configured visible row count.

## Configuration drafts

**调参工作台** opens a working copy of a persistent ScriptableObject. Review scalar and list differences before saving, revert selected fields, or adopt an externally changed value. Layouts and reviewed value drafts can be saved together. The live Inspector follows the normal saving rules of its editor.

## Integrations and sample

The Editor-only core uses ZeroEngine Editor UI 2.0.0-preview.1 (UI Toolkit Design System) and ZeroEngine Preview 0.4.0-preview.2. The optional `ZeroEngine.Inspector.Odin.Editor` assembly uses the installed Odin Inspector and its `ODIN_INSPECTOR` symbol. It preserves the Odin property tree and callbacks. Consumers can supply labels and headings for nested Odin component data with `ConfigFormFieldVisuals.RegisterNames`. Registered fields share the Inspector's row spacing. A plain boolean uses a switch. A member with its own drawer or conditional editing continues through Odin. Project-specific diagrams and vocabulary belong in the consumer's Editor adapter.

Import **Studio Light** in Package Manager → Samples. **Studio Light** is a configuration asset with four editable controls. **Studio Light Rig** is a prefab with a two-axis aim offset. Both use the standard component or asset Inspector and ship with editable layout templates.

Local candidate `0.12.0-preview.1`. With the listed ZE dependencies installed, use Package Manager → Install package from tarball. Package regression tests live in `Tests/Editor`.

## 单字段提案 / Optional Agent proposals

**本机演示**　导入 Studio Light 样例。启用共享 Inspector，选中 Studio Light.asset，在 Tools → ZeroEngine → Inspector → Studio Light 登记选中灯光的强度。只公开这个字段。关闭示例登记会撤销该字段的待审草稿，重新加载脚本后需重新登记。

**Agent**　Unity Pipeline 1.0.1 或兼容的 1.x 环境会加载可选 Editor 连接器。先检查当前项目和命令目录。按名称或别名取出候选，核对来源、显示名、字段与目标身份。多个候选时必须明确目标。不要自动选择第一个或靠当前数值猜测。

~~~text
unity --json command --pid <editor-pid> --detail compact --query ze.inspector
unity --json command --pid <editor-pid> --result-only ze.inspector.resolve --key studio
unity --json command --pid <editor-pid> --result-only ze.inspector.draft --fingerprint "<returned-fingerprint>" --expected 0.72 --value 0.9
~~~

**人工审阅**　进入 Tools → ZeroEngine → Inspector → 审阅 Agent 草稿。核对名称、文件路径、前后值。放弃不会写盘，确认会保存并回读，可使用 Unity Undo。修改过其他字段、撤销来源登记、关闭共享 Inspector 或更换版本时，请重新定位并起草。连接器没有保存、授权或执行任意脚本的入口。普通 Inspector、原有改动清单与工作台不要求安装 Pipeline。

**Adapter**　The project owns source authority. Keep the disposable returned by `InspectorReview.Register(asset, key, caption, fieldPath, origin, sourceDescription)` and dispose it when the source changes or loses authority. Provide only explicitly approved, non-sensitive scalar fields of persistent main ScriptableObjects under Assets. Resolve returns one result per registered field. Generated and unknown origins are diagnostic only. A fingerprint binds one resolution to its session, identity, field and source bytes. A command can stage one proposal in memory. It cannot replace a pending proposal or save it. Inspect and approve locally. Numeric values use invariant notation. The editor must be idle with shared Inspector enabled.

The original multi-asset workbench keeps its native save semantics. The narrower proposal path adds whole-file staleness checks before calling that same save implementation.

Check ze.inspector.status for the active Editor, registered fields and pending local review. It does not expose values or grant write access.

## Recovery during a failed write

If a final layout change fails after a value file was saved, the Inspector
checks the asset identity, metadata and saved bytes again before restoring
the original file. File contention can delay recovery by up to 155 ms plus
I/O time per asset. Only rollback is retried. A changed or missing target is
left alone. On persistent failure the error identifies the recovery copy
when one could be verified. Keep it until the conflict has been reconciled.
This is an optimistic guard. Independent writers do not share the same lock.

A failed rollback pauses ZE writes to the affected asset for the remaining
Editor session, including after C# reloads. Protect other work, inspect the
file and backup, then restart Unity and verify the disk version before editing.
An in-session Reimport may still show the old value. Expanded diagnostics
and copied error details may include local paths.
