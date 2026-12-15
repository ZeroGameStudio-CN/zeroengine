# Consumer Project Setup

For optional project AI guidance, install
`com.zerogamestudio.zeroengine.ai-support` at the same tested commit and follow
its [explicit snapshot/synchronization workflow](../com.zerogamestudio.zeroengine.ai-support/README.md).
It uses actual registered PackageInfo and matching manifest/lock hashes, previews
changes, and writes only the project's `.agents/skills/zeroengine` output.
It preserves other Skills, local modifications and package pins; a version split
or local trial remains explicitly identified rather than silently unified.

This guide is for Unity projects that consume ZeroEngine packages.

The [current consolidation review](packages/2026-11-10-consolidation-review.md)
is an unpublished candidate, not an instruction to replace existing pins. P6's
AutoBattle 1.x, Character 2.x and Data Toolkit 1.x need project migration checks
before adopting their newer major versions. The generic Portrait Speech and
World Shift candidates preserve their original embedded asset GUIDs; POB's own
adapter packages and production references remain project-owned.

Consumer projects using build-aware rewards in ZeroEngine Gameplay 2.2
need the verified cohort with ZeroEngine Core 2.2.2 or newer. See the
[Build tags and reward selection guide](../com.zerogamestudio.zeroengine.gameplay/README.md#build-tags-and-reward-selection-22).

## Standard Source

Use Unity Package Manager Git dependencies that point at this repository:

```text
https://github.com/ZeroGameStudio-CN/zeroengine.git?path=<package-directory>#<tested-commit>
```

The local `zeroengine-git` checkout is the development workspace for
ZeroEngine itself. Consumer projects should not copy a `ZeroEngine` folder into
`Assets` or depend on an uncommitted local checkout for normal work.

## Manifest Example

Add each required ZeroEngine package to `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.zerogamestudio.zeroengine.core": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.core#<tested-commit>",
    "com.zerogamestudio.zeroengine.data": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.data#<tested-commit>",
    "com.zerogamestudio.zeroengine.ui": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.ui#<tested-commit>"
  }
}
```

Use a full commit hash that has been built or tested for the consumer project.
Avoid `#main` in production branches because it makes dependency changes
implicit and hard to reproduce.

Keep all ZeroEngine packages in one consumer project on the same commit unless
you are deliberately testing a split. If Unity reports a missing
`com.zerogamestudio.*` dependency, add that package to the manifest with the
same commit.

Render URP 0.4.3 requires Render 0.4.4, including the existing blood rendering,
body-bounds cache and opacity APIs. Game Feel 0.8.1 retains the adaptive feedback,
channel and visual-effect budget APIs. When unifying previously split pins,
validate those existing consumer integrations as well as the selected commit.
Render declares Audio, Particle System, Physics and Physics 2D itself; a consumer's unrelated
gameplay packages must not supply those production prerequisites implicitly.

Portrait Speech 0.1.2 preserves the consumer's committed expression transitions,
authored bridges and foreground-safe blink rendering. Its existing serialized
profiles and asset GUIDs are retained alongside the consolidated Editor UI route.

Editor-facing packages do not transitively resolve sibling Git packages in
Unity 2022.3. Dashboard 4.6.2 and Formula 0.6.0 consumers must therefore declare
`com.zerogamestudio.zeroengine.editor-ui` 1.4.0 directly at the same tested
commit. Legacy ZeroEngine 2.1.1 consumers declare editor-ui 1.3.0 directly;
Dashboard remains optional. Never mix these package versions across different
Git revisions.

Project Atlas 1.2.2 and Data Toolkit 2.3.1 both require Editor UI 1.5.0.
Pin Editor UI directly at the same tested commit when using these packages via
Git UPM.

For the consolidation candidate, use the versions declared by the selected
commit's manifests and include the full sibling closure. The legacy 3.0 bundle
now requires the neutral ModSystem package; it retains the parser/hot-reload/Lua
and legacy Editor implementation rather than installing a second copy. New
projects can select the neutral package without the compatibility bundle.

JSON, Tilemap, particle and other built-in modules used directly are declared by
their owning packages. Editor Tools also declares Test Framework for its public
test-runner tasks. Test-only prerequisites in a fixture must not substitute for
production package dependencies.

## One player, one input asset and one focus owner

Use UI 2.8, Input 2.2, Settings 1.2 and Input Hints 0.3 together when adopting
the shared rebind page. Keep a single binding owner per runtime player. See [the integration and migration checklist](ui-focus-and-bindings.md).

UI can run independently of Input. Input Hints requires Input. The Settings UI
uses both UI and Input. Install their sibling dependencies from the same cohort.
To migrate an embedded Input Hints copy, verify its asset GUIDs and references,
then switch the package source in a single reversible change. Check actual UPM
resolution before testing. Never install two copies of the same assembly.

## Social package dependencies

Social's gift definitions and runtime assembly require Economy as well as Core and
Persistence. Consumers selecting Social must declare all four sibling Git packages
at the same tested commit. The 3.0 candidate requires Economy 2.1 and Persistence
2.1.1 for joined in-memory commits and explicit participant registration. The
dependency declaration does not establish that a
consumer's save and inventory integration is ready; validate those domain contracts
before adopting the relationship runtime.

## Upgrade Flow

For counted tutorial objectives, use Gameplay 2.3.0 and Narrative 3.2.0 together. Bind the existing quest manager's `GetTutorialState` to `TutorialContext.QueryQuestState`, then select the quest on a **WaitQuest** step. Use verified pins for distribution and the local override procedure below for unreleased candidates.

1. Make the ZeroEngine change in this repository.
2. Run the relevant package tests or manual Unity validation.
3. Commit and push ZeroEngine.
4. Copy the tested commit hash into the consumer project's
   `Packages/manifest.json` for every ZeroEngine package it uses.
5. Open the consumer Unity project and let Package Manager resolve packages.
6. Run the consumer project's relevant EditMode, PlayMode, or smoke tests.
7. Commit the consumer project's `Packages/manifest.json` and
   `Packages/packages-lock.json` if Unity updated the lock file.

## Optional background capture

`com.zerogamestudio.zeroengine.capture` is an independent Editor-only tool.
Install its package path at the reviewed Git commit; it does not require ZE
gameplay packages. Enable its `testables` entry during consumer validation.
Projects supply camera selection and isolated gameplay scenarios; encoding and
delivery remain external. Its README distinguishes still camera screenshots,
fixed-step video frames, and unsupported Editor-window/audio/Player capture.

## Temporary Local Development

Use `file:` dependencies only for short local debugging when you need to edit
ZeroEngine and a consumer project together before a ZeroEngine commit exists:

```json
{
  "dependencies": {
    "com.zerogamestudio.zeroengine.core": "file:../../zeroengine-git/com.zerogamestudio.zeroengine.core"
  }
}
```

Adjust the relative path to your local checkout. Do not commit `file:`
ZeroEngine dependencies to a shared consumer-project branch unless that branch
is explicitly local-only. Before handoff, replace them with Git URLs pinned to
a pushed ZeroEngine commit.

## Optional native Console candidate

The Console slice is a development candidate, separate from adoption of the
frozen gameplay packages. Install `com.zerogamestudio.zeroengine.console` for the
native kernel/Unity host and add `com.zerogamestudio.zeroengine.console.ui` for
the independent UI. Both entries must use the same tested commit and the normal
Git UPM URL pattern above.

`com.zerogamestudio.zeroengine.console.quantum` is an optional third entry with
the same pin; include its Console/UI siblings explicitly. It contains no vendor
SDK or licensed prefab. Without those assets and a verified profile, Auto selects
Native. See the [adapter setup](../com.zerogamestudio.zeroengine.console.quantum/README.md)
for prefab/profile, CJK font and input-lease configuration. Player/IL2CPP support
must be established by matching build evidence before production adoption.

## Troubleshooting

- Confirm the package path matches a top-level package directory in this repo.
- Use the same commit for related ZeroEngine packages.
- If a package cannot be resolved, check for an internal
  `com.zerogamestudio.*` dependency that also needs a manifest entry.
- Do not edit `Library` or cached package contents; change the manifest, then
  let Unity resolve again.
## Standalone interaction candidate

`com.zerogamestudio.zeroengine.interaction` is a package-first candidate with no sibling
UPM dependencies. Pin it to a tested source commit using the same Git URL convention
as other modules. Its runtime assemblies use `.Core` and `.Unity` namespaces and can
coexist with the older Interaction module inside Gameplay during consumer migration.
The optional Interaction Playground sample requires uGUI and the UI module; the
repository's `interaction` test lane imports the sample into an otherwise isolated project.
POB integration and retirement of old Gameplay interaction consumers are follow-up work.


## AI 2.1 shared combat tactics candidate

Consume `com.zerogamestudio.zeroengine.ai` and its Core sibling through fixed tested Git commits, following the cohort rule above. The base AI assembly has no GOAP dependency; the optional `ZeroEngine.AI.GOAP` adapter is enabled only when crashkonijn GOAP is installed.

A host supplies observed threats, available weapon/action capabilities, native attack eligibility and actor-local time to `CombatTacticsModel`. Apply its intents through the host's existing authority and action executor. Navigation retains its traversal controls; the host chooses which tactical intents may override them. Item grades, equipment resource costs, project physics scans, damage, saves and networking stay in the consumer.

For UtilityAI, set `AIContext.TimeProvider` when using an actor clock and pass the same clock's delta to `IAIBrain.Tick`. Existing callers retain Unity scaled time by default. A temporary local or version-split test is a recorded trial, not a normal package installation or release.
