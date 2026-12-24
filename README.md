# ZeroEngine

[![Unity Tests](https://github.com/ZeroGameStudio-CN/zeroengine/actions/workflows/tests.yml/badge.svg)](https://github.com/ZeroGameStudio-CN/zeroengine/actions/workflows/tests.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![Unity 6000.6+](https://img.shields.io/badge/Unity-6000.6%2B-black.svg)](https://unity.com/releases/editor/archive)

ZeroEngine is the shared Unity codebase I maintain for ZeroGameStudio projects.
It is split into Unity Package Manager packages so a game can pull in only the
systems it needs.

Most of these packages came out of production work on POB: runtime helpers,
editor tooling, data systems, save logic, UI, analytics, and 2D platform
navigation. The repository is kept public so those reusable pieces can be used
and tested outside a single game project.

## Why I Keep This Separate

Unity projects tend to accumulate the same glue code over time: singleton and
event helpers, pooled runtime objects, save data, quests, platform navigation,
UI panels, editor data browsers, and debugging tools. Keeping these systems in
packages makes it easier to reuse them across projects and to test them without
mixing in game-specific content.

## Package Highlights

| Package | Purpose |
| --- | --- |
| `com.zerogamestudio.zeroengine.clock` | Shared UTC estimates, platform and HTTPS calibration, offline guards and Unity transport. |
| `com.zerogamestudio.zeroengine.festival` | Calendar rules, holiday presentation, claims and previews backed by a shared UTC clock. |
| `com.zerogamestudio.zeroengine.core` | Core helpers, logging, pooling, singleton patterns, performance utilities, and device profiles. |
| `com.zerogamestudio.zeroengine.data` | Data and stat systems for game configuration and runtime values. |
| `com.zerogamestudio.zeroengine.data-toolkit` | Editor tooling for browsing, inspecting, and validating project data assets. |
| `com.zerogamestudio.zeroengine.gameplay` | Reusable gameplay mechanics and trigger helpers. |
| `com.zerogamestudio.zeroengine.narrative` | Quest and narrative runtime services. |
| `com.zerogamestudio.zeroengine.particle-catalog` | Editor-only particle catalog schema, search, Ollama classification, and personal DeepSeek recommendations. |
| `com.zerogamestudio.zeroengine.pathfinding2d` | 2D platform navigation, graph generation, jump links, route costs, and diagnostics. |
| `com.zerogamestudio.zeroengine.persistence` | Save and persistence infrastructure. |
| `com.zerogamestudio.zeroengine.ui` | Runtime UI framework and toast notification systems. |
| `com.zerogamestudio.zeroengine.console` | Native command sessions, typed automation, policy and completion; separate native UI and optional Quantum adapters. |
| `com.zerogamestudio.zeroengine.ai-support` | Explicit project Skill synchronization from actual installed module versions. |
| `com.zerogamestudio.analytics` | Self-hostable analytics and bug feedback SDK. |

There are also packages for AI, audio, combat, economy, input, localization,
network, RPG, social, world, and editor dashboard systems.

The [2026-11-10 consolidation review](docs/packages/2026-11-10-consolidation-review.md)
records every package's ownership, candidate version and consumer migration gates.
It is an unpublished integration candidate; existing consumers keep their tested
pins until their corresponding upgrade checks are complete.

## Installation

Add packages through Unity Package Manager using a Git URL with the package
path you need. Consumer projects should use GitHub as the source of truth, not
a copied `ZeroEngine` folder from a local checkout:

```text
https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.core#<tested-commit>
```

For example, a project `Packages/manifest.json` can pin several packages:

```json
{
  "dependencies": {
    "com.zerogamestudio.zeroengine.core": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.core#<tested-commit>",
    "com.zerogamestudio.zeroengine.pathfinding2d": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.pathfinding2d#<tested-commit>",
    "com.zerogamestudio.zeroengine.ui": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.ui#<tested-commit>"
  }
}
```

Keep all ZeroEngine package entries in a consumer project on the same tested
commit unless you are deliberately validating a version split. See
[Consumer Project Setup](docs/consumer-project-setup.md) for the upgrade flow
and the narrow case where a temporary local `file:` dependency is acceptable.

## Repository Layout

Each top-level `com.zerogamestudio.*` directory is a UPM package. Most packages
follow the same structure:

```text
com.zerogamestudio.zeroengine.<module>/
  Runtime/
  Editor/
  Tests/
  Samples~/
  package.json
  README.md
```

Not every package has every folder; small runtime-only packages stay minimal.

Repository tooling that is not a general runtime package lives under `Tools/`.

## Testing

The repository includes a GitHub Actions workflow that builds temporary Unity
projects for compatible package sets on Unity 6000.7.0f1 and runs EditMode and
PlayMode tests through GameCI. All maintained packages require Unity 6000.6 or
newer (active validation baseline: `6000.7.0f1`); a separate static audit checks every package boundary and minimum. See [package tooling](Tools/Packages/README.md).

For local work, use the Editor version required by the package's `package.json`
and run the relevant EditMode or PlayMode tests from Unity Test Runner. Keep
tests narrow and package-scoped. An Editor import does not establish Player,
optional SDK or real consumer compatibility.

## Support and Security

- Use [GitHub issues](https://github.com/ZeroGameStudio-CN/zeroengine/issues) for
  reproducible bugs and focused feature requests.
- See [SUPPORT.md](SUPPORT.md) for the information maintainers need.
- See [SECURITY.md](SECURITY.md) for private security reporting guidance.

## Production Use

POB depends on multiple ZeroEngine packages, including analytics, core, data,
data-toolkit, economy, gameplay, narrative, pathfinding2d, persistence, and UI.
That is the main production feedback loop for this repository.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) before opening issues or pull requests.
Small, tested fixes are preferred over broad rewrites.

## License

ZeroEngine is available under the [MIT License](LICENSE).
