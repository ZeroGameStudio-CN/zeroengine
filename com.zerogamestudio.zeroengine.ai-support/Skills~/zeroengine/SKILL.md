---
name: zeroengine
description: Use installed ZeroEngine modules and manage their UPM installation, upgrades, removal and project guidance, including ZE Console.
---

# ZE Agent

Start with the project's guidance and [the installed inventory](references/installed-packages.md).
Read the module README for the API. Look up package source by ID in Unity's
Packages view, or in `Packages/` and `Library/PackageCache/` after package
resolution. The checked-in guidance is readable on a fresh checkout.
Default to ZE Console for new Unity projects. For existing projects, follow
their documented entry and commands. See [the Console contract](references/console.md).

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

- **Do not create a new Unity project for routine ZE verification.**
- Develop ZE packages in the single canonical ZeroEngine repository and run
  routine compilation, EditMode/PlayMode tests, and Editor UI checks in the
  **one persistent local `ZE_DevHost`** (warm `Library/`, direct `file:` links
  to source packages, serialized across runs; pass `--rebind` only when an idle
  host switches worktrees, or use a distinct persistent `--host` for parallel
  worktrees):
  - `python -B Tools/Packages/dev_host.py sync` (or `--package <pkg-id>`)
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
