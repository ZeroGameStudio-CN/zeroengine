# Feature Gates, Asset Isolation & Staged Mainline Delivery

Use this workflow across all ZeroEngine Unity projects when developing new features,
systems, gameplay prototypes, UI/rendering reworks or large refactors on `/main`.
It prevents long-lived local WIP hoarding, multi-branch overhead and shared-file
merge conflicts while keeping Player builds safe.

## 1. Default-Off First (默认关闭先行)

- Every new feature, prototype or major rework starts **disabled by default**
  (`FeatureReleaseStage.InDevelopment`, `ProductionEnabled == false`).
- Declare each feature gate **inside its own feature file or folder** using
  `ZeroEngine.Preview` (`com.zerogamestudio.zeroengine.preview` 0.2.0+) so concurrent
  tasks never edit a single shared central switch list:
  - `[FeatureGate("my-feature", "Feature Title", FeatureReleaseStage.InDevelopment, DevelopmentAssetRoots = new[] { "Assets/.../Development/my-feature" })]` on the feature's type or static field,
  - `IFeatureGateProvider` for strongly-typed multi-gate modules, or
  - a standalone `FeatureGateAsset` (`Create > ZeroEngine > Preview > Feature Gate`) stored inside the feature's own folder.
- Guard runtime entry points with fail-closed reads:
  - `FeatureGateRuntime.IsEnabled("my-feature")` (returns `false` if unregistered and hard-locks to `false` in Release Player builds for any stage != `Released`), or
  - `FeatureGateRuntime.Gate(descriptor)` for a cached `PreviewFeature` handle.
- In the project's Preview host composition root, discover declarative gates via
  `FeatureGateDiscovery.DiscoverAll()` and merge them with any custom adapters via
  `FeatureGateDiscovery.BuildRegistrations(discovered, customRegistrations)` so every
  new gate automatically appears in `PreviewControlsPanel` with zero shared-file edits.
- If `com.zerogamestudio.zeroengine.preview` is not yet installed in a consumer project,
  keep the same default-off + standalone-file discipline (e.g. a dedicated
  `<Feature>FeatureGate.cs` defaulting to `false` in Release Player) or install
  `com.zerogamestudio.zeroengine.preview` via the project's authorized UPM route.

## 2. Asset & Build Isolation (未发布资源隔离)

- Put unreleased scenes, prefabs, ScriptableObjects, art and audio in an isolated
  feature subtree (for example `Assets/.../Development/<feature-id>/`) and declare that
  root in `DevelopmentAssetRoots`.
- Never place unreleased assets inside `Resources/`, enabled `EditorBuildSettings.scenes`,
  or shipped Addressables groups before promotion.
- Run `FeatureGateBuildGuard.EvaluateCurrentBuild(additionalShippedPaths)` (or pure
  `FeatureGateIsolationAudit.Evaluate(descriptors, shippedPaths)`) in build preprocessors
  and EditMode/CI checks so any leaked unreleased asset fails fast before packaging.

## 3. Frequent Staged `/main` Commits (阶段化小步提交主线)

- Do **not** hold thousands of local pending files until an entire multi-week feature
  is ready for release. Commit each compilable, self-contained, default-off slice
  directly to `/main` (or through the project's authorized clean verification-submission
  slot such as `POB_Verify_NN` when the main dev workspace carries unrelated drafts).
- **Lightweight gate for a default-off staged slice**:
  1. Compiles with 0 errors (`Console Error = 0`).
  2. Targeted EditMode/unit tests pass (including default-off & isolation contracts).
  3. Default-off invariant holds: formal production paths and Release Player inputs
     remain unaffected while the gate is off.
  4. Final diff review passes; submit only exact task files and required `.meta` pairs.
- A default-off slice on `/main` is **not** a user release and does **not** create a
  formal human acceptance card (follow the project's Acceptance Value Gate). Keep its
  tracking record in `ZeroEngine.DevelopmentContent` marked unreleased until promoted.

## 4. Explicit Promotion & Cleanup (正式开放与收口)

- Never flip a gate to `FeatureReleaseStage.Released` or wire it into formal release
  scenes/Addressables without explicit user confirmation.
- Before promoting:
  1. Complete `PreviewAdoptionPlan` declarations (`ProductionBinding`, `PermanentPaths`,
     `AdoptionChecks`).
  2. Run full gameplay verification, Player build checks and required human acceptance.
  3. Update the project's `ZeroEngine.DevelopmentContent` record with actual release
     evidence.
  4. After production soak, retire temporary preview hooks cleanly in a follow-up slice.
