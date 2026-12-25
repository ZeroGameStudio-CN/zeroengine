# ZeroEngine Input Hints

This optional Unity UI package displays effective bindings from the Unity Input
System. It works with bindings from ZeroEngine Input or another input owner.

## Runtime hints in 0.3

Input Hints 0.3 requires ZeroEngine Input 2.2. It retains the 0.2 preset and
script GUIDs. Replace an embedded copy and its manifest source as one migration.
Keep a single package with this name and validate serialized style references.

```csharp
var hint = new InputHintPresenter(player.Bindings, player.Devices, actionId,
    family => family == InputDeviceFamily.Gamepad ? gamepadGroup : keyboardMouseGroup,
    images, style, part: null, touchIcon: touchSprite);
```

Use one presenter per pooled hint row. Successful edits, resets, device changes
and glyph overrides refresh all bound slots. Set `Part` for a logical composite
part, `Alternative` for another binding slot and `Variant` for a project-specific
skin such as Steam Deck. Call `Refresh()` when changing these properties, locale,
style or fallback art. Missing touch artwork clears the hint. Call `Dispose()`
before recycling slots.

## Presets (Optional Sample)

Import the optional **Preset Styles** sample (`Samples~/PresetStyles`) from the
Unity Package Manager Samples tab to get **ZE Pixel Input Hints** and **ZE
Standard Input Hints** along with their bundled SDF fonts and Kenney art. Both
work with the existing resolver and display a labelled keycap when they have no
dedicated sprite. Projects that supply their own style/font/art do not need to
import the sample, keeping the runtime package lightweight.

The presets use the standard TextMesh Pro Essential Resources SDF shader.
Pixel uses the checked Kenney 16×16 keyboard, mouse, Xbox and PlayStation art.
Standard uses Kenney Input Prompts 1.5A PNG art. Generic gamepads use the
`xbox` variant; Standard also provides `nintendo` and `steamdeck`.
The Presets folder includes the art and font notices.

1. Create a **ZeroEngine / Input Hint Style** asset. Assign a blank keycap sprite,
   a TMP font and ink colors. These are enough to display named keys, mouse
   controls and gamepad controls. Set the Image tint to the desired cap color.
2. Optionally add full glyph sprites for stable IDs such as `Keyboard/space`,
   `Mouse/leftButton`, or `Gamepad/buttonSouth`. Assign a variant such as
   `playstation` to a glyph when the project uses several gamepad styles.
3. Pass `InputBinding.effectivePath` after binding or device changes. An optional
   active device supplies its concrete control aliases and localized labels.

```csharp
using ZeroEngine.InputHints;

if (InputHintBinding.TryResolve(binding.effectivePath, out var hint, activeDevice))
    InputHintView.SetBinding(image, hint, hintStyle, variant: "playstation");
else
    InputHintView.SetSprite(image, unboundSprite);
```

Pass an optional existing glyph while migrating a sprite table. Style entries
have priority. Keys without glyphs automatically use a labelled keycap.
`InputHintView.SetVisible` and `SetSprite` keep the key label in sync when
reusing the same Image.

## Rebinding & Interactive Diagrams (0.4.0)

- `InputRebindRowController` - Reusable hardware rebind row controller with zero dependency on `ZeroEngine.Settings` or `ZeroEngine.UI` (pauses/resumes parent `IFocusNavigationHost` scopes automatically).
- `InputHintPresenter.TryResolveBinding` / `CustomGlyph` / `SlotRendered` - Single-source binding hint resolution and presentation hooks.
- `KeyboardMouseDiagram` / `GamepadDiagramController` - Full interactive desktop keyboard/mouse and gamepad diagram controllers driven by caller-supplied hint renderers.
- `NavigationHintWrapLayout` - Unified multi-row wrapping layout for bottom/top navigation hint bars.
