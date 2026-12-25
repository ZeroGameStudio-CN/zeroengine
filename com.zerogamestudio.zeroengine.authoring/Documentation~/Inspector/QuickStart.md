# ZeroEngine Inspector — 5-Minute Quick Start / 5 分钟快速上手

## 1. Install & Preflight / 安装与自检

- **Unity floor**: `2022.3 LTS` (`2022.3.62f3` compile-verified) and Unity `6000.x` (`6000.3` / `6000.6` / `6000.7` runtime-verified).
- **No external requirements**: Works without Odin Inspector, URP/HDRP, TextMeshPro, or cloud accounts.
- Install either the 3 UPM packages (`editor-ui 2.0.0-preview.1`, `preview 0.4.0-preview.2`, `inspector 0.12.0-preview.1`) or drop the standalone commercial bundle into `Assets/ZeroEngine/Inspector/`.
- Open **Tools → ZeroEngine → Inspector → 开始使用** (read-only start window) and click **启用共享 Inspector** to enable the session.

---

## 2. Walkthrough A — Hero Ability Lab (Zero-Odin RPG Config Sample)

Import **Hero Ability Lab** from Package Manager Samples (or open `Assets/ZeroEngine/Inspector/Samples/HeroAbilityLab` in the standalone bundle):

1. Select `Crimson Slash.asset` and `Glacial Nova.asset` together in the Project window.
2. Right-click and choose **Assets → 调参工作台** (or open `Tools → ZeroEngine → Inspector → Hero Ability Lab → Open Selected Ability Workbench`).
3. Switch between `Crimson Slash` and `Glacial Nova` in the top sample switcher to compare values under the shared pre-authored layout (`Core Identity`, `Combat & Spatial Tuning`, `Cooldown & Resource Economy`, `Presentation & Steps`).
4. Adjust **Base Damage** (Meter Slider), **Effective Reach** (Dual Range Slider), and **Knockback Impulse** (2D Vector Pad — supports arrow keys + `Shift` fine step + `Esc`).
5. Press `Ctrl+S` (or open **Tools → ZeroEngine → Inspector → 打开改动清单**) to review the exact before/after Diff, revert one field, confirm write, and test Unity `Ctrl+Z` undo.
6. With `Crimson Slash.asset` selected, run **Tools → ZeroEngine → Inspector → Hero Ability Lab → Add Polymorphic Step (Type Picker)** to add native `[SerializeReference]` steps via `ZeTypePickerPopup` fuzzy search (supports English & Chinese keywords + `↑↓ / Enter / Esc`).
7. Run **Draft Safe Damage Proposal** to rehearse the opt-in review proposal workflow (`Discard` once, then `Accept` and `Ctrl+Z`).

---

## 3. Walkthrough B — Studio Light (Component & Proposal Rehearsal)

Import **Studio Light** from Package Manager Samples (or open `Samples/StudioLight`):

1. Select `Studio Light.asset` and choose **Tools → ZeroEngine → Inspector → Studio Light → 登记选中灯光的强度**.
2. Choose **试填一份强度草稿**. Inspect the proposal diff (0.72 ↔ 0.85), click **放弃** once, then draft again and click **应用改动**.
3. Verify the saved asset value, press `Ctrl+Z` to test full Undo, and choose **移除本次登记** when finished.
4. Select `Studio Light Rig.prefab` to inspect a per-script `MonoBehaviour` layout with a live 2D aim pad and Scene Gizmo.

---

## 4. Author Your Own Script Layout / 编排自有脚本

1. Select any `ScriptableObject`, Prefab, or scene `MonoBehaviour` and choose **Assets → 编排共享表单** (or **CONTEXT → MonoBehaviour → 编排类型布局**).
2. Drag fields into semantic groups, enable **短字段并排** (pair short numeric/toggle fields), pick section icons and widget types (`Meter`, `Range`, `Segmented`, `2D Pad`), and click **保存模板**.
3. Layouts are saved under `Assets/ZeroEngine/Development/InspectorLayouts` by script GUID + local file ID. Keep `.meta` files committed.

---

## 5. Safety & Recovery / 安全护栏与恢复

- **Stale Disk Guard**: Editing an asset externally while a draft is open blocks the stale write; discard and re-draft from the fresh value.
- **Interrupted Write Recovery**: If a write fails mid-operation, further ZE writes to that asset pause automatically and point to the byte-verified recovery copy. Verify disk vs VCS before restarting Unity.
- **Instant Opt-Out**: Turn off **启用共享 Inspector** at any time to restore the standard Unity / Odin Inspector without altering your assets.
