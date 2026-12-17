# ZeroEngine.Localization

Localization utilities and provider-agnostic localization contracts.

## Features

- Unity Localization integration
- Async initialization and runtime language switching with structured results
- Deterministic locale fallback and required-table preload hooks
- Non-blocking missing-key and format diagnostics
- Generic locale/role font routing and placeholder validation

## Dependencies

- `com.zerogamestudio.zeroengine.core` - Core utilities
- `com.unity.localization` (optional)

## Version

2.1.0 - Async localization service, fallback policy, diagnostics, and font routing contracts

## Optional TextMesh Pro Integration (`ZeroEngine.Localization.Tmp`)

Merged from the former `com.zerogamestudio.zeroengine.localization.tmp` companion package in `2.2.0`. Gated via `versionDefines` (`com.unity.ugui` >= 2.0.0 -> `ZEROENGINE_UGUI`) with original assembly names and GUIDs preserved.
