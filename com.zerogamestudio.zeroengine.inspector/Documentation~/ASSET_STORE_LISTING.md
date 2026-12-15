# Unity Asset Store Listing Kit — ZeroEngine Inspector

Ready-to-paste copy, metadata, and media plan for the Unity Asset Store Publisher Portal.

---

## 1. Store Metadata

- **Product Name (EN)**: `ZeroEngine Inspector — UI Toolkit Workbench & Safe Draft Diff`
- **Product Name (ZH)**: `ZeroEngine Inspector — UI Toolkit 可视化配置工作台与安全草稿审阅`
- **Category**: `Tools / Utilities` (or `Tools / GUI`)
- **Tagline (≤ 120 chars)**:
  - EN: `Visual non-invasive UI Toolkit Inspector layouts, rich tuning widgets & Git-style safe draft diff review.`
  - ZH: `零代码侵入的 UI Toolkit 可视化配置编排、高级调参控件与 Git 风格安全草稿 Diff 审阅。`
- **Keywords / Tags**:
  `inspector`, `ui toolkit`, `uitoolkit`, `scriptableobject`, `editor tool`, `config editor`, `diff`, `undo`, `workflow`, `odin compatible`, `data authoring`, `game design`
- **Supported Unity Versions**: `2022.3 LTS` (compile floor `2022.3.62f3`), `Unity 6` (`6000.0` – `6000.7`)
- **Render Pipelines**: Built-in, URP, HDRP (100% Editor UI — zero SRP dependency)
- **External Dependencies**: **None** (Zero Odin, Zero TextMeshPro, Zero Cloud/Account)

---

## 2. Short Description (Store Summary)

**English:**
Stop cluttering runtime C# scripts with hundreds of editor attributes—and stop worrying about accidental overwrites when designers tune configs. **ZeroEngine Inspector** gives your team a fast, native UI Toolkit workbench with per-script visual layouts, rich controls (meter/range sliders, 2D pads, segmented toggles, audio preview, fuzzy type picker), and a built-in **Safe Draft & Diff Review** gate with full Undo and atomic write recovery. Works standalone with zero dependencies, and coexists seamlessly if Odin Inspector is installed.

**中文：**
告别在运行时脚本里写满编辑器特性宏，也告别策划调参误改资产的焦虑。**ZeroEngine Inspector** 提供原生 UI Toolkit 驱动的可视化按脚本编排工作台、高密度商业级控件（刻度/区间滑条、2D 坐标板、分段开关、音频预览、模糊类型选择器），以及 Unity 生态少见的 **安全草稿 Diff 审阅 + 异常自动回滚 + 原生 Undo** 机制。零第三方依赖开箱即用，装有 Odin Inspector 的项目也可自动无缝共存。

---

## 3. Long Description Highlights (Bullet Structure)

### Key Features
1. **Author Once Per Script (Zero Code Intrusion)**
   - Visually drag fields into semantic groups, set icons/tones, pair short fields side-by-side, and bind widgets without modifying runtime C# files — works on your own classes and third-party scripts alike.
   - Layouts bind to script GUID + local file ID and apply automatically to every matching `ScriptableObject`, Prefab, and scene component.
2. **Safe Draft & Git-Style Diff Review**
   - Tune parameters in an isolated draft before touching disk.
   - Review exact old → new diffs, revert individual fields, confirm in one click, and undo cleanly with `Ctrl+Z`.
   - Built-in **Stale File Guard** blocks writes if an asset changed externally; **Atomic Write Recovery** restores byte-verified backups if a save fails mid-flight.
3. **100% Native UI Toolkit Design System (`Editor UI 2.0`)**
   - Scoped strictly under `.ze-root` (never pollutes Unity built-in windows).
   - Automatic Dark & Light skin adaptation + narrow/medium/wide responsive layouts (tested down to 320px docked panes).
   - Includes `ZeMeterSlider`, `ZeRangeSlider`, `ZePad2D`, `ZeSegmentedControl`, `ZeDiffCard`, `ZeVirtualTable`, `ZeTypePickerPopup`, `ZeSearchBar`, `ZeNoticeBanner`, and inline `AudioClip` preview.
   - Full keyboard productivity: `Ctrl+F` search focus, `Ctrl+S` draft review, arrow-key micro-stepping, `Esc` cancel.
4. **Multi-Asset Switching & Batch Comparison**
   - Select multiple same-script `ScriptableObject` assets to switch samples seamlessly under one layout and compare values side-by-side.
5. **Zero Dependencies + Automatic Odin Coexistence**
   - Ships with zero runtime bloat (Editor-only core assemblies) and zero third-party commercial DLLs.
   - Optional `ZeroEngine.Inspector.Odin.Editor` bridge activates only when `ODIN_INSPECTOR` is defined, preserving your existing `SerializedScriptableObject` assets and custom `OdinEditor` workflows.
6. **Ready-to-Run Samples Included**
   - **Hero Ability Lab**: Zero-Odin action-RPG skill profiles (`Crimson Slash`, `Glacial Nova`) + `HeroAbilityCaster` + `[SerializeReference]` polymorphic step picker.
   - **Studio Light**: Lighting profile + Prefab rig with 2D aim pad Gizmos + single-field draft proposal rehearsal.

---

## 4. Store Media Shot List (Mapped to Verified Captures)

| Slot | Asset / Scene | Focus Point |
|---|---|---|
| **Trailer Video (50s HD)** | `ze-inspector-workflow-demo.mp4` (`1280×720@30fps`) | End-to-end Start → Workbench → Search/Tune → Draft Diff → Commit/Undo → Odin coexistence |
| **Screenshot 1 (Hero Dark)** | `HeroAbilityLab` — `Crimson Slash` in Workbench (Dark) | Clean UI Toolkit visual hierarchy, meter/range sliders, 2D knockback pad, short-field pairing |
| **Screenshot 2 (Light Theme)** | `HeroAbilityLab` — `Glacial Nova` in Workbench (Light) | Crisp automatic Light-skin token fidelity & zero clipped text |
| **Screenshot 3 (Safe Draft Diff)** | Multi-field Draft Diff review panel | Before → After highlights, per-field revert, stale-file safety badge |
| **Screenshot 4 (Batch Comparison)** | Multi-asset selection workbench | Switching & comparing variants cleanly with asset path tooltips |
| **Screenshot 5 (Design System Gallery)** | `Editor UI 2.0` Component Gallery (Dark & Narrow) | Full widget catalog + responsive narrow-pane adaptation |
| **Screenshot 6 (Proposal & Start)** | Read-only Start Window + Single-field Proposal Review | Safe opt-in onboarding & optional Agent/CLI human-in-the-loop review |
