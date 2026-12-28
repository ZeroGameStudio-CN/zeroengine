# ZeroEngine Editor UI

Editor-only visual primitives and unified UI Toolkit Design System shared by ZeroEngine authoring tools. The package has no runtime, Odin, networking or package-discovery dependency. Only ZeTheme resolves bundled style sheets through the Editor asset database.

The retained `Editor/EditorUiWindowCoverage.json` documents 33 descriptor routes, the mounted Data Toolkit and the Dashboard shell. The test fixture must match it byte for byte. The Dashboard and Data Toolkit use UI Toolkit hosts, and the two Formula actions share one window type.

## Version 2.0 — UI Toolkit Design System (`ZeroEngine.EditorUI.Toolkit`)

Version 2.0 introduces a unified, scoped UI Toolkit Design System under `ZeroEngine.EditorUI.Toolkit` while preserving 100% backward compatibility with all 1.x IMGUI APIs (`EditorUiGUILayout`, `EditorUiInspector`, `EditorUiPalette`, `EditorWorkspacePanel`).

- **Design Tokens & Responsive Theme (`ZeTheme`)**: Call `ZeTheme.Attach(rootVisualElement)` to load `ZeTokens.uss`, `ZeLayout.uss`, and `ZeControls.uss` strictly inside `.ze-root`. Automatically resolves stylesheets from either UPM (`Packages/...`) or traditional Asset Store (`Assets/...`) installs with explicit diagnostics if missing. Single-source `ZeTheme.GetPalette(isDark)` maintains byte-for-byte WCAG AA (>= 4.5:1) parity between USS and `Painter2D` controls (including the 2.0.0-preview.9 Precision Studio Morandi palette/control calibration and automated USS/C# token parity checks). Supports root chrome breakpoints (`.ze-narrow < 440px`, `.ze-medium < 720px`, `.ze-wide >= 720px`), locked preview widths (`SetLockedWidth`), and container-scoped responsive stacking (`AttachContainerScope`).
- **Editing Transaction Contract (`IZeEditableControl<T>`)**: Interactive controls (`ZeMeterSlider`, `ZeRangeSlider`, `ZePad2D`) expose `EditStarted`, `ValueChanged`, `ValueCommitted`, `EditCancelled`, `SetValueWithoutNotify`, and `CancelActiveDrag`, enabling single-step Unity `Undo` grouping per drag and clean `Esc` / detach cancellation without dirty leftovers.
- **Unity Version Compatibility**: The ZE monorepo `package.json` tracks Unity `6000.6` for repository audit parity, while `Editor/Toolkit` uses single-source UI Toolkit APIs verified on both **Unity 2022.3 LTS** and **Unity 6** for standalone commercial packaging.
- **Vector Icons (`ZeIcon`)**: DPI-independent `Painter2D` vector icons that inherit USS `color`.
- **10 Core Commercial-Grade Components**:
  - `ZeWindowShell` — unified header, badge/action slots, optional toolbar, scrollable or responsive split-pane body, and status footer.
  - `ZeSearchBar` — inset search bar with `Ctrl+F` shortcut binding, live match counter, Esc clear, and toggleable filter chips.
  - `ZeSectionCard` — collapsible surface card with semantic category rail, chevron, count badge, and header actions.
  - `ZeSegmentedControl` — pill-bar segmented control with automatic `DropdownField` fallback when space is narrow.
  - `ZeMeterSlider` & `ZeRangeSlider` — `Painter2D` single-value and dual-handle interval sliders with synced exact `FloatField`s, keyboard stepping, and `Esc` drag cancel.
  - `ZePad2D` — `Painter2D` 2D coordinate pad with origin crosshairs, X/Y fields, Arrow/Shift nudging, and `Esc` drag cancel.
  - `ZeDiffCard` — Original vs Draft comparison card with delta badge, long-text foldout disclosure, single-item revert, and narrow-pane stacking.
  - `ZeVirtualTable<T>` — virtualized sortable multi-column table built on `ListView` with empty-state support.
  - `ZeTypePickerPopup` — fuzzy-searchable polymorphic type/component picker dropdown supporting localized aliases, categories, and keyboard navigation (`↑↓`, `Enter`, `Esc`).
  - `ZeNoticeBanner` & `ZeEmptyState` — semantic inline alerts and onboarding guidance cards.
- **Interactive Gallery**: Open **Tools → ZeroEngine → Editor UI → Design System Gallery** to test Dark/Light skins, responsive breakpoints, and all 10 components live.

---

## 1.x Compatibility & Legacy Primitives

Git URL consumers must add this package directly to `Packages/manifest.json` at the same ZeroEngine canonical revision as every consuming package. Git UPM dependencies do not resolve this sibling Git package transitively.

Production windows use `EditorUiPalette.Current`, `EditorUiGUILayout`, and `EditorUiElements`. Tests may preview both palette variants through the package test assembly; preview code is not part of the production menu surface.

Version 1.1.0 adds compact headers, action rows, chips, disclosure rows, constrained content, and a deterministic compact/standard breakpoint for Editor dashboards.

Version 1.1.1 adds `GUIContent` overloads for buttons, action rows, chips, selections, and disclosures so package-owned labels can provide localized tooltips.

Version 1.2.0 adds measured inline/stacked action-row layout, a wide responsive mode, and an Editor-only workspace panel SPI. The SPI defines lifecycle and explicit action safety only; discovery and business behavior remain outside this package.

Version 1.3.0 adds the Editor-only tool action SPI used by Dashboard schema v2. Providers are discovered by stable attributes, create typed actions lazily, expose read-only availability state, and return explicit execution results without menu or reflection dependencies.

Version 1.4.0 adds `IEditorWorkspaceNavigator`, allowing typed action providers to request an in-place workspace panel without referencing the Dashboard package or opening another window.
Workspace panels that need a canvas layout can also implement `IEditorWorkspaceFullWidthPanel`; form-style panels remain width-constrained by default.

The 1.4.0 workspace contract also includes the typed `EditorWindowWorkspacePanel<TWindow>` adapter for reusing an IMGUI EditorWindow view inside a workspace. It creates only the active hidden view, supports optional explicit `EditorPrefs` state, and destroys the view when the panel deactivates.

Version 1.5.0 adds typed workspace routes with optional owner-defined subroutes and source context. `IEditorWorkspaceRouteNavigator` moves within the existing host, `IEditorWorkspaceRouteReceiver` applies an owner panel's declared deep link, and `EditorWindowWorkspacePanel<TWindow>` forwards routes without creating a second window. Route actions remain navigation-only and do not bypass the target panel's write or destructive confirmation.

## Searchable choices

Editor UI 1.6.0 adds an Editor-only picker for labeled string values. Call
`SearchableStringPickerWindow.OpenDropdown` with the options, a selection callback,
a screen-space anchor and a title. The picker supports fuzzy search and keyboard
navigation. Callers can supply localized labels and a manual-input action.
`Open` presents the same searchable items in a utility window. The consuming
editor supplies the options and applies the selected value to its own data.

## Configuration inspectors

Keep one `EditorUiInspector` per Inspector or authoring panel. Draw an ordinary
ScriptableObject with `DrawSerialized`, passing optional groups of visible root
property paths. Each field appears in its first matching group, and remaining
fields appear in their original order. Unity's property drawers and serialized
editing handle field values, mixed selections, and Undo. The optional
`fieldLabel` callback supplies a `GUIContent` for project-specific labels and
tooltips. Returning null uses the field's Unity label. Use the property only
during the callback. The Inspector inherits the host's label width and wide
mode. Embedded hosts can use `ResolveFieldLayout` with the actual column width
to set Unity's field metrics within their own layout scope.

`DrawSerialized` updates the passed `SerializedObject` and applies edits when it
starts with a clean editing session. If edits are already pending, the method
draws against the existing data and keeps the edits staged. The return value
reports whether this call applied a change. Use `DrawSerializedLayout` when the
host controls when to update or apply the serialized data.

```csharp
using UnityEditor;
using ZeroEngine.EditorUI;

[CustomEditor(typeof(RewardConfig)), CanEditMultipleObjects]
public sealed class RewardConfigEditor : Editor
{
    private readonly EditorUiInspector _inspector = new();

    private static readonly EditorUiInspectorGroup[] Groups =
    {
        new("identity", "Identity", new[] { "rewardId", "displayName" }),
        new("weights", "Weights", new[] { "baseWeight", "bonusWeight" }),
    };

    public override void OnInspectorGUI()
    {
        _inspector.DrawSerialized(serializedObject, Groups, ungroupedTitle: "Other settings");
    }
}
```

Use `Section` with a stable key and a drawing callback for caller-owned fields,
preview controls, or an existing property tree. Hosts can compose it with
`EditorUiGUILayout.CompactHeader`, `Chip`, and `ValidationSummary`. The host
controls its own data and serialization when using these composable blocks.
