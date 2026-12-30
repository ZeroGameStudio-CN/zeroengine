# ZeroEngine Settings (`com.zerogamestudio.zeroengine.settings`)

Transactional, versioned player settings suite for full-ZeroEngine games (Unity 6000.6+).

The standard settings page and the rebinding page share control styling. Footer
button labels retain their horizontal insets of 10 and 8 UI units respectively.
Both pages leave pointer handling to the button and render label text literally.

## Rebinding in 1.2

The UI assembly uses ZeroEngine UI 2.8 and ZeroEngine Input 2.2 from the same tested release.
One `ScrollFocus` owns each scroll view. Existing `SettingsUiSelectionScroller` callers
keep their entry point. A scoped page automatically follows the owning player's selection.

Use `StandardSettingsBootstrap.InputApplier` when the bootstrap owns the asset.
With a per-player runtime asset, register `InputSettingsApplier.FromPlayer(player)` in the
settings service instead. The applier, hint presenters and the page must share the same
binding service. Use one open settings session per page.

```csharp
var session = settings.OpenSession();
var policy = inputApplier.CreateRebindOptions(session);
policy.CanEdit = (action, binding) => editableIds.Contains(binding.id);
var controller = SettingsRebindRowController.Bind(
    row, inputApplier.Bindings, actionId, bindingId, policy);
controller.Result += ShowLocalizedResult;
```

For existing buttons with custom labels or icons, use `BindButton` and keep rendering in the host.
The controller owns the row listeners, capture and temporary navigation hold.
For `ConfirmationRequired`, present the project's modal and return through
`controller.ConfirmSwap()` or `controller.Cancel()`. Close the capture or modal
before saving the page. A successful change updates the working snapshot. Await
`session.CommitAsync(token)` and check its result before reporting durable success.
A failed store restores committed bindings and leaves the working session open for retry.
Use `session.CancelAsync(token)` to discard pending edits. Call `Unbind()` on reuse.
Existing games can supply their own atomic `TrySave` callback instead of a settings session.

## What's New in 1.1.0

- **Integrated `com.zerogamestudio.zeroengine.display`**: `DisplaySettingsApplier` and `UnityDisplaySettingsDriver` now route through `ZeroEngine.Display.IDisplayService`, guaranteeing zero redundant `Screen.SetResolution` calls on VSync/FPS/Quality changes, DPI-aware windowed work-area clamping, exact refresh-rate ratio comparison, and mobile platform capability gating.
- **Turnkey full-ZE entry**: Drop `StandardSettingsBootstrap` with a `PlayerSettingsConfigAsset` (`Create > ZeroEngine > Services > Player Settings Config`) to initialize `IDisplayService`, `DisplayRuntimeHost`, and `ISettingsService` with a single display writer.
- **Hardened `SettingsBootstrap` lifecycle**: Sole persistent owner, awaitable `ReadyTask`, cancellation/destruction/generation guards, Domain-Reload-Disabled safety, and reference-checked `ServiceRegistry.Unregister` (destroying a duplicate bootstrap can never unregister the active owner).
- **Fixed `DisplayPreviewConfirmation`**: Monotonic deadline immune to `Time.timeScale` and backward OS clock jumps, propagated `Restore` failures, focus-regain timeout re-check, and mutual exclusion with `IDisplayService`.
- **Optional `StandardSettingIds.ConfineCursor`** and `StandardSettingsUiView.ApplyPlatformVisibility(DisplayCapabilities)`.

## Package Boundaries

- `com.zerogamestudio.zeroengine.settings` (`ZeroEngine.PlayerSettings` assembly) is the full-suite ZE settings package integrating `core`, `display`, `persistence`, `audio`, `input`, `ui`, and `localization`.
- Consumers that only need multi-platform display or desktop wallpaper without the full settings suite should install `com.zerogamestudio.zeroengine.display` (and optionally `com.zerogamestudio.zeroengine.wallpaper`) directly.

## Hardware Auto-Quality Tiering (1.3.0)

ZeroEngine.PlayerSettings.HardwareQualityTierResolver classifies desktop and mobile GPU/RAM profiles into canonical HardwareQualityTier (Low, Medium, High, Ultra) and recommended mobile frame-rate budgets:

- Desktop classification evaluates software renderers (llvmpipe/SwiftShader) and UMA/DXVK integrated GPUs (Intel UHD/Iris, AMD Radeon/Vega iGPUs) before VRAM size so shared system RAM does not misclassify iGPUs as high-end discrete cards.
- Mobile classification combines compact system-memory detection (<= 4200 MB -> Low / 30 FPS) with Adreno/Mali/PowerVR/Apple GPU tiers (Medium/High -> 60 FPS).
