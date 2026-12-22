# AGENTS.md

## Project Role

This repository is the ZeroEngine development workspace. Unity projects consume
verified packages from ZE Registry, signed release archives tracked in SCM, or
pinned Unity Package Manager Git dependencies from
`https://github.com/ZeroGameStudio-CN/zeroengine.git`.

Development-content records and their format follow
[the project adapter](docs/agent/project-adapter.md).

Do not tell consumer projects to copy a `ZeroEngine` folder into `Assets` or to
depend on this local checkout as their normal setup.

## Agent Guidance

The [ZE Agent package](com.zerogamestudio.zeroengine.ai-support/README.md)
owns the Skill template. Consumer `.agents/skills/zeroengine` files describe
the packages actually installed by that project.

Each module's README describes its API, dependencies and usage. Update the
README and affected guidance with the module. The [ZE Registry contract](Tools/Packages/registry-preview/README.md)
owns admitted versions and the release workflow.

## Consumer Project Rules

- Pin admitted ZE Registry packages to the tested versions in
  `Packages/manifest.json` and commit the matching UPM lock. For other modules,
  use Git UPM URLs:
  `https://github.com/ZeroGameStudio-CN/zeroengine.git?path=<package>#<tested-commit>`.
- Pin shared Git dependencies to tested commits. Keep the project on a
  verified compatible package cohort when moving its pins or switching sources.
- For a project that distributes signed archives, follow its archive inventory
  and exact relative `file:` pins. Restore the project's verified delivery route
  after temporary local debugging.
- Include required `com.zerogamestudio.*` sibling dependencies from the same
  verified cohort.

## Editing Rules

- Keep changes surgical and tied to the requested task.
- Preserve UPM package boundaries: each top-level `com.zerogamestudio.*`
  directory is its own package with its own `package.json`, `.asmdef` files,
  `README.md`, and `.meta` files.
- Keep cross-package and multiplayer boundaries strictly decoupled: domain
  packages (`core`, `ai`, `interaction`, `combat`, etc.) stay single-player and
  transport-SDK neutral with zero dependency on `multiplayer` or transport SDKs,
  and `com.zerogamestudio.zeroengine.multiplayer` must never add hard domain
  dependencies to `package.json`. Put lightweight presentation/policy bridges
  and transport/platform SDK adapters in `multiplayer` as optional assemblies
  gated by `versionDefines` + `defineConstraints`; put heavy domain-protocol or
  authoritative-lifecycle bridges in SDK-neutral companion packages
  (`<domain>.multiplayer`, such as `interaction.multiplayer`) targeting
  `ZeroEngine.Multiplayer.Replication`.
- Use `ZeroGameStudio` for `author.name` and `ZeroEngine <Module>` for ZE package
  display names. Display metadata is versioned with the release archive.
- When changing package dependencies, update the relevant `package.json`,
  README, and consumer setup documentation together.
- Do not edit generated Unity folders such as `Library`, `Temp`, `Obj`,
  `Build`, `Builds`, or package cache directories.
- Preserve `.meta` files when adding, moving, or deleting Unity assets.

## Search And Verification

- Prefer scoped `git grep`, `rg`, or `git ls-files` searches from the repo root.
- Avoid broad recursive searches outside this repository.
- For docs-only changes, verify with targeted searches for stale install
  patterns and inspect `git diff`.
- For code changes, run the narrowest verification tier that proves the touched
  behavior before handoff:
  - **L0 (no Unity)**: run `python -B -m unittest discover -s Tools/Packages -p "test_*.py"`,
    `python -B Tools/Packages/audit_packages.py --root . --output <external-report.json> --check`,
    and pure `.NET` tests where available.
  - **L1 (default local Unity route — persistent warm GUI DevHost)**: reuse the
    single persistent local GUI host project (`D:\unity\projects\ZE_DevHost`, or
    `ZE_DEV_HOST`, Unity `6000.7.0f1` + `com.unity.pipeline 1.1.0`) managed by
    `python -B Tools/Packages/dev_host.py sync`. It links source packages
    directly via `file:`, preserves warm `Library/`, and stays open as a
    dedicated persistent GUI Editor (not manually occupied by the human) for
    compile, EditMode, PlayMode, and Editor-UI/URP checks. **Route all routine
    runs through `unity-workspace-router` (`editor-job --project D:/unity/projects/ZE_DevHost`);
    never launch cold `Unity.exe -batchmode -runTests` against `ZE_DevHost` and
    never close the persistent GUI Editor after a run.** For parallel git
    worktrees or narrow single-module checks, use a separate lightweight
    persistent `--host` + `--package <pkg>` (`~30 dlls`) instead of rebinding or
    shrinking the live `ZE_DevHost`.
  - **Consumer integration (reversible)**: when verifying an unreleased change
    inside a real consumer project (such as POB or P5), run `dev_host.py` from
    the intended ZE checkout while the consumer Editor/UPM is idle, listing all
    touched packages and required unreleased siblings:
    `python -B Tools/Packages/dev_host.py override --project <consumer> --package <pkg>`
    and restore exact original pins (`manifest.json` + `packages-lock.json`)
    with `dev_host.py restore --project <consumer>` before handoff. Never commit
    temporary source-directory `file:` overrides (distinct from required signed
    `file:ZEArchives/...` pins).
  - **L2 (cold isolation — low-frequency gate)**: reserve
    `Tools/Packages/create_test_project.py` and `verify_release.py` for CI,
    `package.json`/dependency-boundary verification, or formal signed releases,
    and remove disposable outputs once finished. All routine, pre-push, and
    signed-release verification runs on **Unity `6000.7.0f1` only** — do not run
    duplicate local `6000.6.x` test passes (existing admitted `package.json`
    manifests retain `"unity": "6000.6"` compatibility floor until bumped).
