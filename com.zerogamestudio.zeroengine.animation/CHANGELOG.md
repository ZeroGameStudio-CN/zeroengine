# Changelog

## [1.0.0] - 2026-12-30

### Added
- Pure C# zero-GC 3-layer deterministic animation core (`ZeroEngine.Animation.Core`) with `.animlib` Schema v1 parser and static validator.
- Unity Hero pose source (`PixelAnimationPlayerBehaviour`, `IActorAnimationDriver`, `IPixelFramePoseSource`), ref-counted `AtlasResidencyService`, and 64-byte `CrowdGpuAnimBatcher` with 4-pass URP Bayer-dithered shader (`ZeroEngine/HD2D/CrowdGpuInstanced`).
- Optional `ZeroEngine.Animation.Timeline` (`PixelAnimTrack`) and `ZeroEngine.Animation.Addressables` adapters gated by `versionDefines`.
- Single-source `.animlib` `[ScriptedImporter(1, "animlib")]`, zero-dep Aseprite geometry parser, and `AnimLibAuditUtility`.
- Portable `.NET` Core + NUnit test projects under `Tools~/PortableCore` and `Tools~/PortableTests`.
