---
name: zeroengine
description: Use in ZeroEngine Unity projects when developing new features, prototypes, or major reworks (default-off feature gates, preview isolation, staged /main commits / 默认关闭功能开关、开发预览、资源隔离与阶段小步提交), using installed ZE modules/Console, or managing ZE UPM packages and guidance.
---

# ZE Agent

Start with the project's package lookup instructions. The
[generated inventory](references/installed-packages.md) reflects the last sync.
Check the relevant entry against `Packages/packages-lock.json` and the
resolved package's `package.json`. If an entry is missing or stale, use
the resolved module README and source for API decisions. Look up the ID in
Unity's Packages view or in `Packages/` and `Library/PackageCache/`.
Refresh copied guidance only through [Skill lifecycle](#skill-lifecycle).
Default to ZE Console for new Unity projects. For existing projects, follow
their documented entry and commands. See [the Console contract](references/console.md).

## Feature Gates & Staged Mainline Delivery (Default-Off)

For any new feature, system, prototype or major rework in a ZeroEngine project,
follow [the Feature Gate & Staged Delivery contract](references/feature-gates-and-staged-delivery.md)
by default without waiting to be reminded:

- **Default-Off first**: Gate every unreleased feature behind an independent
  `ZeroEngine.Preview` declarative gate (`[FeatureGate]`, `IFeatureGateProvider`
  or `FeatureGateAsset`, defaulting to `FeatureReleaseStage.InDevelopment`) inside
  the feature's own file/folder so concurrent `/main` tasks never contend on a
  shared switch registry. Use fail-closed `FeatureGateRuntime.IsEnabled(id)`.
- **Isolate unreleased assets**: Keep unreleased scenes, prefabs and assets under
  declared `DevelopmentAssetRoots` outside `Resources/`, enabled build scenes and
  shipped Addressables; audit with `FeatureGateBuildGuard` / `FeatureGateIsolationAudit`.
- **Prepare small default-off slices**: Keep each slice compilable and tested.
  Submit to `/main` only with explicit authority covering the slice and after
  compile, unit, default-off and review checks. Keep unapproved work local.
  Staged submission alone does not require a formal release/acceptance card.
- **Explicit promotion**: Flipping a gate to `Released`, wiring formal build
  inputs and cleaning up temporary preview hooks require explicit user
  confirmation, full verification and updated `DevelopmentContent` evidence.

## Packages

Use the project's existing UPM route: Package Manager UI or
`UnityEditor.PackageManager.Client` through its authorized Editor executor.
Observe the original asynchronous request; do not launch a competing Editor.

- Prefer the single ZE Registry release feed in two consumer shapes:
  - **Standard projects**: pin verified ZE Registry versions in
    `Packages/manifest.json` and commit the matching `packages-lock.json`.
  - **Signed-archive projects**: track the exact Registry-signed tarballs,
    `Packages/ZEArchives/archive-lock.json`, and relative `file:ZEArchives/...`
    pins. Remove replaced `.tgz` versions before syncing.
  - Retain pinned Git UPM URLs only for legacy/unadmitted modules (pin exact
    tested commits).
- Upgrade the affected modules and required siblings as one compatible cohort,
  and submit the matching manifest, lock and refreshed Skill together.
- Before removal, check remaining package and project assembly references.
- Verify actual PackageInfo, manifest/lock and relevant compilation, then refresh
  guidance. Installed source alone does not prove Player support or release.

## Local ZE development and cross-project debugging

- **Do not create a new Unity project or launch cold `-batchmode -runTests` on `ZE_DevHost` for routine ZE verification.**
- Develop ZE packages in the single canonical ZeroEngine repository and run
  routine compilation, EditMode/PlayMode tests, and Editor UI/URP checks through
  `unity-workspace-router` (`editor-job --project D:/unity/projects/ZE_DevHost`)
  against the **one persistent warm GUI `ZE_DevHost`** (`6000.7.0f1` +
  `com.unity.pipeline 1.1.0`, warm `Library/`, direct `file:` links, kept open
  after runs; use a separate lightweight `--host` + `--package <pkg-id>` for
  parallel worktrees instead of rebinding or shrinking the live host):
  - `python -B Tools/Packages/dev_host.py sync` (or `--host <ZE_DevHost_topic> --package <pkg-id>`)
  - `python -B Tools/Packages/dev_host.py status`
- When an unreleased ZE change must be verified inside this consumer project,
  run `dev_host.py` from the intended ZE checkout while Editor/UPM is idle,
  temporarily link the touched package(s) and any required unreleased siblings,
  and restore exact original manifest, lock and generated guidance before
  handoff (never commit temporary source-directory `file:` overrides or clone
  the consumer project; signed `file:ZEArchives/...` pins remain required for
  signed-archive projects):
  - `python -B Tools/Packages/dev_host.py override --project <this-project> --package <pkg-id>`
  - `python -B Tools/Packages/dev_host.py restore --project <this-project>`
- Reserve disposable cold projects (`create_test_project.py`, `verify_release.py`)
  for CI, `package.json`/dependency-boundary checks, and formal release signing.

## Publish a ZE version

The ZE repository owns signing, verification and publication from tested
commits. Use its [Registry release guide](https://github.com/ZeroGameStudio-CN/zeroengine/blob/main/Tools/Packages/registry-preview/README.md#publish-a-version)
for the release entry, metadata checks and recovery receipts.

## Skill lifecycle

For package maintenance, use the [Agent README](references/packages/com.zerogamestudio.zeroengine.ai-support.md)
to export the current Unity package inventory and preview, refresh, check or
remove generated guidance. The installed Agent package owns those operations.
Preserve local additions, modified managed files and unknown receipts.

Maintain templates/tools in ZE's Agent package and module APIs in their READMEs;
consumer Skill files are generated. Follow project authority for builds, publishing
and external messages; this Skill grants none.
