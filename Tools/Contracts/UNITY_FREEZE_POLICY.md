# Unity ZeroEngine Maintenance-Only Freeze Policy & Forensic Audit

This document governs cross-engine contract sharing between `D:\godot\zeroengine-godot` (Godot 4.8, active primary development) and `D:\projects\zeroengine` (Unity UPM packages, **Maintenance-Only Freeze**), protecting `D:\unity\projects\POB` (actively shipping Unity project) while eliminating Unity/Godot double-work.

## 1. Maintenance-Only Freeze Rule & `check-pob-impact` Gate

Before porting any bugfix, schema refinement, or feature from Godot to Unity, run:

```bash
python contracts/cli/zgs_contracts.py check-pob-impact --package <pkg>
```

| Result | Meaning | Required Action |
|---|---|---|
| `POB_ACTIVE_REQUIRED` | Package is one of POB's **32** locked signed UPM packages in `D:\unity\projects\POB\Packages\ZEArchives\archive-lock.json`. | Only port to Unity if a shared golden contract vector in `contracts/fixtures/` reproduces a real bug in Unity; otherwise keep Unity UPM untouched. Never modify `POB/Packages/ZEArchives/*.tgz` directly without an explicit POB release task. |
| `UNITY_FROZEN_SKIP` | Package is **not** locked by POB (7 of 39 `origin/main` packages: `com.zerogamestudio.zeroengine` meta, `animation`, `audio`, `character`, `editortools`, `settings`, `world`). | **Skip Unity double-work.** Evolve solely in `zeroengine-godot` + `contracts/`. |

### Cross-Engine Contract Sync Boundary

- Canonical engine-neutral contracts live under `D:\godot\zeroengine-godot\contracts\` (6 domains only: `crosslink`, `dlc`, `analytics_feedback`, `config`, `animation`, `editor_ui`; zero `.gd`/`.cs`/`.uid`/`.meta` files).
- Vendoring into Unity uses `python contracts/cli/zgs_contracts.py sync-unity --unity-root <worktree>` targeting **only** `<unity-root>/Tools/Contracts/` (read-only contract pack + pure-C# `PortableTests` / `Tools/Tests/` verification).
- `sync-unity` MUST NEVER modify any `com.zerogamestudio.*` UPM runtime package directory.

## 2. Verified Read-Only Forensic Audit (`D:\projects\zeroengine`, `origin/main = 2f3e6508`)

Audited strictly read-only across all **65** worktrees (1 root checkout + 64 linked worktrees; 0 prunable, 0 locked) and `D:\unity\projects\POB\Packages\ZEArchives`.

### 2.1 Worktree & Branch Classification

| Bucket | Count | State | Key Examples & Risk Notes |
|---|---:|---|---|
| **Root checkout** (`D:\projects\zeroengine`) | 1 | `main` @ `b984151f` (**-534 behind `origin/main`**, pre-consolidation 74-pkg layout) + **84 uncommitted items** (25 modified tracked, 59 untracked) | Spans `render.urp` (22), `editor-ui` (21), `render` (18), `ui` (7), `core` (5), `gamefeel` (5), `network` (3), `docs`/`ai-studio`/`inspector` (1 each). **NEVER fast-forward or reset without snapshotting first.** |
| **Bucket A — Clean & Merged to `origin/main`** | 12 | 0 dirty, 0 untracked, 0 ahead | `feat/blood-slim-and-perf` (`2f3e6508`), `feat/display-250-cursor-final` (`0f830c75`), `codex/hud-profile-01a2bbf1`, `codex/map-display-01a2bbf1`, `codex/map-ink-01a2bbf1`, `codex/minimap-01a2bbf1`, `codex/director-numerics-r3-01a2b238`, `codex/ze-p5-river-01a2b67a`, `feat/pob-dlc-single-01a2b21a`, `codex/town-graduation-01a2bb85`, `codex/ze-b-scope-01a2b210`, `feat/ze-config-menus-01a2bc52`. |
| **Bucket B — Dirty/Untracked & HEAD Merged** | 33 | HEAD is ancestor of `origin/main`; local WIP present | Largest: `codex/ze-studio` (479 mod / 752 untracked, snapshotted at `backup/ze-studio-snapshot-20261214`), `ze-encounter-{candidate,kit,preflight,ready}` (28/30 each), `ze-ride-v7/v8/v9` & `ze-transport` (~6/42), `ze-p5-base` (9/74), `ze-angel-adaptive` (17/16), `ze-surface-fluid-v2` (15/8), `ze-fsm-editor` (14/12). |
| **Bucket C — Clean & Ahead of `origin/main`** | 18 | Unmerged commits, clean working tree | 6 `codex/town-*-01a2bb85` (`audit`, `cascade`, `facts`, `lifecycle`, `lifecycle-verify`, `traffic`, +1..2); 4 `codex/ze-{code-trials,v4-first,v4-shared,v5-systems}-01a2b210` (+2..3); 5 feature branches (`feat/cinematic-stage-and-screen-effects` +1, `feat/festival-slim-seasons` +1, `feat/portrait-live-v1` +1, `feat/workshop-dlc-v31` +2, `feat/ui-hud-graduation-2150` +3); 2 P5 art branches (`task/p5-contact-01a2bb58` +1, `task/p5-road-actors-01a2bb58` +1); 1 detached `ze-focus-01a26e03` (`abc579f1` +1 `input 2.2.1`, cherry-picked equivalent `eca40c11` already in `origin/main`). |
| **Bucket D — Dirty & Ahead (HIGHEST CARE)** | 1 | Unmerged commit + dirty tree | `D:/projects/_worktrees/ze-encounter-scheduler` (`feat/combat-encounter-scheduler-330` @ `9c9f98d0`, +1/-298, 6 modified tracked). |
| **Non-worktree local branches ahead of `origin/main`** | 6 | Unmerged commits | `backup/ze-studio-snapshot-20261214` (+1), `codex/ze-lesson-01a2c123-{before-simplify,tested,validated}` (+1 each), `feat/cursor-v240-tether-guard` (+3), `feat/hub-decoration-v2-elevate` (+5). |

### 2.2 Provenance of the 5 Consumer-Ahead Hotfix Versions (**Zero Lost Source Commits**)

All 5 consumer-ahead versions (plus `audio 2.5.1` and `localization 2.5.1` in `release-manifest.mjs`) are **synthetic cohort dependency-realignment patch bumps** emitted by `Tools/Packages/registry-preview/` during signed tarball signing (rewriting `package.json` `version` and upstream dependency pins inside the `.tgz` without bumping `package.json` in git). Every `sourceCommit` is already an **ancestor of `origin/main`** with `runtimeBytesUnchanged: true`, `sourceBytesUnchanged: true`, and exact `sourceTree == gitTree@sourceCommit`:

| Package | `origin/main` `package.json` | Consumer / Registry Versions | Provenance (`sourceCommit` & Immutable Tag) | In `origin/main`? | Source Diff vs `origin/main` |
|---|---|---|---|---|---|
| `com.zerogamestudio.zeroengine.data` | `2.9.1` (`rules: 1.0.0`) | P5 `2.9.5` / POB `2.9.7` / reg `2.9.8` | `25e4ea2a` (`ze-upm-25e4ea2a-50bb8cb66795`) / `47899249` (`ze-upm-47899249-4a8d79af0629`) / `dab1133f` | **YES** (all) | **0 files** (`tree 1a719a94b9` identical) |
| `com.zerogamestudio.zeroengine.persistence` | `2.5.1` (`core: 2.0.0`) | POB `2.5.4` / P5 & reg `2.5.5` | `79aebe81` (`ze-upm-79aebe81-6a8da3342504`) / `8ef5339e` (`ze-upm-8ef5339e-1825477a5b56`) | **YES** (all) | **0 files** (`tree 89037a670d` identical) |
| `com.zerogamestudio.zeroengine.rules` | `1.3.0` (`editor-ui: 1.6.0`) | POB `1.3.1` / reg `1.3.2` | `47899249` (`ze-upm-47899249-4a8d79af0629`) / `dab1133f` | **YES** (all) | **0 runtime files** (1 later `README.md` doc edit in `0eb294a2`) |
| `com.zerogamestudio.zeroengine.tce.presentation` | `1.1.0` (`rules: 1.0.0`) | POB & reg `1.1.1` | `47899249` (`ze-upm-47899249-4a8d79af0629`) | **YES** | **0 files** (`tree 03209b566f` identical) |
| `com.zerogamestudio.zeroengine.input` | `2.3.2` (`core: 2.7.1`) | P5 `2.3.3` / reg `2.3.4` | `25e4ea2a` (`ze-upm-25e4ea2a-50bb8cb66795`) / `5dc04950` | **YES** (all) | **0 files** (`tree d29a31e0cb` identical) |

### 2.3 POB `ZEArchives` Ground Truth (`D:\unity\projects\POB\Packages\ZEArchives`)

- **`archive-lock.json`**: Exact **32** locked signed ZE packages (`com.zerogamestudio.analytics@4.2.0` + 31 `com.zerogamestudio.zeroengine.*`, `signingOrganizationId: 16767998560366`), 1:1 with `POB/Packages/manifest.json` (`file:ZEArchives/*.tgz`, 0 diff; `com.zerogamestudio.pob.formula` is a separate local folder `file:com.zerogamestudio.pob.formula`).
- **Disk inventory**: **33** `.tgz` files = 32 locked (0 missing) + **1 orphaned `.tgz`**: `com.zerogamestudio.zeroengine.console-1.4.1.tgz` (163,054 bytes, superseded by locked `console-1.5.2.tgz`), plus `archive-lock.json`, `archive-lock.json.meta`, and `archive-lock.json.private.0`.
- **Exact `UNITY_FROZEN_SKIP` set (7 of 39 `origin/main` packages)**: `com.zerogamestudio.zeroengine`, `com.zerogamestudio.zeroengine.animation`, `com.zerogamestudio.zeroengine.audio`, `com.zerogamestudio.zeroengine.character`, `com.zerogamestudio.zeroengine.editortools`, `com.zerogamestudio.zeroengine.settings`, `com.zerogamestudio.zeroengine.world`.

## 3. Safe Future Manual Cleanup Runbook (Explicit User Approval Required)

Never execute these steps automatically without explicit user authorization:

1. **Snapshot root WIP before fast-forwarding `main`**:
   - In `D:\projects\zeroengine`: `git checkout -b backup/main-pre-ff-wip-YYYYMMDD && git add -A && git commit -m "snapshot: preserve b984151f root WIP"`
   - Then: `git checkout main && git merge --ff-only origin/main` (verified zero hotfix loss in §2.2).
2. **Tiered worktree cleanup**:
   - Step 1 (zero-risk): remove Bucket A (12 clean & merged linked worktrees) via `git worktree remove <path>`.
   - Step 2 (audit-first): for each Bucket B (33 dirty/HEAD-merged), inspect `git -C <wt> status -s` & `git -C <wt> diff --stat`; archive unique patches to a `backup/*` branch or patch file before `git worktree remove`.
   - Step 3 (triage unmerged): review Bucket C (18) + Bucket D (1, `ze-encounter-scheduler`) + 6 unmerged non-worktree branches — tag or merge intentional features before removing.
3. **POB orphan tarball (separate POB maintenance PR)**:
   - Confirm `POB/Packages/manifest.json` and `archive-lock.json` pin `console-1.5.2.tgz`, then remove unreferenced `Packages/ZEArchives/com.zerogamestudio.zeroengine.console-1.4.1.tgz` (and its `.meta` if present).
