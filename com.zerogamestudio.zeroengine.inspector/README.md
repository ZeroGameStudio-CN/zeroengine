# ZeroEngine Inspector

**Visual, non-invasive UI Toolkit Inspector layouts & safe draft diff review for Unity Editor.**

ZeroEngine Inspector turns dense `ScriptableObject` and `MonoBehaviour` configurations into clean, per-script UI Toolkit workbenches — without forcing attribute clutter into your runtime C# code, and with Git-style draft diff review, atomic rollback recovery, and full Unity Undo before any asset is written to disk.

> 中文完整手册请见 [Documentation~/README.zh-CN.md](Documentation~/README.zh-CN.md) ｜ 5-Minute Quick Start: [Documentation~/QuickStart.md](Documentation~/QuickStart.md)

---

## Why ZeroEngine Inspector?

- **Zero code intrusion**: Author layouts visually once per script (bound by script GUID + local file ID) and apply them across every matching `ScriptableObject`, Prefab, or scene component — including third-party or read-only scripts.
- **Safe Draft & Diff Review**: Tune values in an isolated draft, inspect exact before/after diffs with per-field revert, detect external disk modifications (stale-file guard), recover atomically on write errors, and roll back cleanly with Unity `Ctrl+Z`.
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
