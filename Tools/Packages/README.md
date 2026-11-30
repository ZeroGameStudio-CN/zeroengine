# Package maintenance

## Editor asset creation

Use the Create > ZeroEngine root for shared package assets, including Analytics.
Put each asset under its authoring group and module. When moving a menu entry,
preserve the asset type, default filename, and sort priority.

| Group | Assets |
| --- | --- |
| AI and Behavior | NPC schedules and behavior trees |
| Gameplay | Achievements, buffs, interaction, and world transitions |
| Narrative | Dialogue, quests, and tutorials |
| Items and Economy | Crafting, inventory, loot, and shops |
| UI and Presentation | Views, HUD widgets, input hints, feedback, portraits, and rendering |
| Data and Graphs | Formulas and TCE graphs |
| Services | Analytics, multiplayer, and settings |

Run the static package audit and its small synthetic regression suite:

```text
python -B -m unittest discover -s Tools/Packages -p "test_*.py"
python -B Tools/Packages/audit_packages.py --root . --output <external-report.json> --check
```

The audit checks repository metadata, sibling dependencies, assembly cycles,
duplicate assembly names/GUIDs, multiple assembly definitions in a directory,
duplicate references, Runtime-to-Editor references and orphan file metadata. It
also checks direct JSON Serialize calls and production Test Runner assembly
references against their package declarations.
It does not prove SDK installation, Unity compilation, runtime behavior or
consumer adoption.

## Persistent local DevHost (daily development)

Use one persistent local Unity host project (`ZE_DevHost`) for routine ZE
compilation, EditMode/PlayMode tests and Editor UI previews instead of creating
disposable test projects on every change:

```text
python -B Tools/Packages/dev_host.py sync --host D:/unity/projects/ZE_DevHost --lane modular --unity-version 6000.6.9f1
python -B Tools/Packages/dev_host.py sync --package com.zerogamestudio.zeroengine.ui
python -B Tools/Packages/dev_host.py status
```

`dev_host.py sync` links source packages directly via `file:` (no `copytree`),
preserves warm `Library/` and `Assets/`, includes `com.unity.pipeline` for
official Unity CLI / `unity-workspace-router` queueing, and refuses to touch
directories without a `.ze-dev-host.json` marker.

When verifying an unreleased change inside a real consumer project, temporarily
override only the touched package(s) and restore exact pre-override bytes before
handoff:

```text
python -B Tools/Packages/dev_host.py override --project <consumer-project> --package <package-id>
python -B Tools/Packages/dev_host.py restore --project <consumer-project>
```

## Isolated test projects (CI and boundary gates)

Create a new, disposable test project with a compatible sibling dependency closure
only for CI, clean package-boundary verification, or release checks:

```text
python -B Tools/Packages/create_test_project.py --destination <new-project-path> --lane modular --unity-version 6000.6.4f1 --test-framework 1.8.0
```

The generator refuses a populated destination or a source-package destination.
It selects packages by their declared minimum Unity version and records excluded
packages and dependent exclusions in `package-selection.json`. It never deletes
an existing project, installs an Editor or runs tests. Package Manager resolves
registry dependencies when the selected Editor opens the new project.

All maintained packages require Unity 6000.6 or newer. GitHub Actions uses
6000.6.4f1 and Test Framework 1.8.0, matching the test-project generator defaults.
The generator rejects older Editors before creating any files; the static audit
rejects package declarations below this baseline. Packages requiring a newer
Editor and their dependents remain explicitly excluded in the selection receipt.
Legacy tests refer to the legacy bundle, including ModSystem, on the same current
Editor. Dashboard-only and module-removal lanes retain their separate installation
contracts. The package-quality job audits every source package.

The `lifecycle` lane selects Core, Audio, Render and their required siblings. CI
runs it in PlayMode so singleton shutdown, audio ownership and in-place sprite
geometry run through real Unity lifecycle callbacks, independently of EditMode.

The test-runner CLI is pinned to the observed `v0.1.72` release; resolving a
floating latest release is unnecessary and can fail before Unity starts.

For Git UPM, pin Particle Catalog 0.1.2 and its Asset Catalog 0.1.2 dependency to
the same tested ZE commit. World Shift 0.1.2 resolves URP 17.6.0 on Unity 6000.6.

`console-core` and `console-native` are clean Console installations: the kernel
alone, and the kernel plus native UI. CI runs their EditMode and PlayMode cases
without other ZE gameplay packages, QC or Input System as incidental dependencies.

`console-quantum` installs the optional Quantum adapter and its Console/UI
closure, with no vendor SDK or licensed assets. It protects physical SDK absence
and cannot certify a particular vendor version; that compatibility needs the
project's licensed prefab, explicit profile and focused integration evidence.

`interaction` retains the independent interaction-only installation and original
single-player/lifecycle sample. `interaction-network` installs the optional ZE
replication binding and imports both original and network playground samples.
It has no FishNet or POB dependency. The independent-peer job builds the shared
sample model with .NET and executes separate host/client processes; Unity lanes
cover the same core and actual sample component/UI lifecycle.

## Registry Preview

The [single-package HTTPS Preview](registry-preview/README.md) owns its isolated
server configuration and consumer sample. It does not replace the pinned Git
cohort or migrate POB automatically.
