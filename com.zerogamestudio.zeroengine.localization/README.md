# ZeroEngine Localization

Unified multi-language localization platform, terminology governance, linguistic quality gates, TMP font routing, and provider-agnostic async localization for ZeroEngine.

## Architecture

- **`ZeroEngine.Localization.Core` (`Runtime/Core`, pure C# `noEngineReferences: true`)**:
  - `LocaleId` / `LocaleProfile` / `LocaleRegistry`: Compact table-driven BCP-47 metadata across 17 built-in locales (including `nl-NL`) with authoritative native endonyms (`"繁體中文"`, `"简体中文"`, `"한국어"`, `"Nederlands"`, etc.), `CultureInfo`, typography rules, `SystemLanguage` mapping, and **strict Simplified/Traditional script separation** (`zh-TW`/`zh-Hant` never silently degrade to `zh-CN`/`zh-Hans`).
  - `LocKey`, `ILocalizationTableSnapshot`, `ILocalizationCatalog`, `InMemoryLocalizationTable`, `InMemoryLocalizationCatalog`, `CompositeLocalizationCatalog`: Synchronous snapshot reads, exact zero-fallback audit reads, and layered multi-source overlays (Base + DLC / Mod / Hotfix / incremental migration).
  - `LocalizationCsvCodec`, `LocalizationSyncCodec`, `LocalizationJsonCodec`: Strict RFC-4180 CSV & zero-dependency RFC-8259 JSON codecs plus incremental translator delta CSV export & safe per-locale column merging.
  - `LocalizationGlossary` & `LocalizationGlossaryCodec`: Multi-anchor `SourceAnchors` terminology verification, forbidden-synonym scanning, opt-in body-text drift enforcement, and lossless JSON + CSV spreadsheet round-tripping.
  - `KoreanGrammar`, `FrenchGrammar`, `CldrPluralRules`, `LocalizationMessageFormatter`, `LinguisticLinters`: Unified UI message formatter (`{0}`, `{0:fmt}`, `{plural:...}`, `{ko:...}`, `{fr:...}`), calibrated linguistic linters (489 verified GB2312-minus-Big5 Simplified-only chars for `zh-TW`, TMP rich-text tag balance, unfinished markers, Korean tag-particle & oblique-case risks).
  - `LocalizationStyleGuide`, `LocalizationVoiceSheet`, `LocalizationPromptPackCodec`, `LocalizationReviewDiffCodec`: Declarative `style-guide.json` + `voice-sheet.csv` codecs, context-rich JSONL AI prompt pack exporter (speaker/listener voice, ±N context window, matched glossary hits, protected tokens, Gate 12 style flags), and two-pass review diff CSV/Markdown serializer with `SourceHash` & protected-token safety guards.
  - `LocalizationAuditRunner` & `ILocalizationAuditRule`: Composable 12-gate deterministic audit engine (Gates 1–11 + **Gate 12 `gate.style-deai`** built-in de-AI/MT/regional-term hygiene rules & `LocalizationStyleDensityReport`).
- **`ZeroEngine.Localization` (`Runtime/`)**:
  - `RuntimeLocalizationHub`: Single runtime source of truth for active locale, script-safe `DetectBootLocale`, unified multi-language formatted lookup (`TryGetFormatted` / `GetFormattedOrFallback`), diagnostic telemetry (`DiagnosticRaised`), and `CatalogLocalizationProvider` unifying 2.1/2.2 async `LocalizedTextService` with `ILocalizationCatalog`.
  - `LocalizationTableAsset`, `LocalizationCatalogAsset` (with `WithOverlays(...)`), `LocalizationGlossaryAsset`, plus `ILocalizationTableAdapter` & `ILocalizationRequiredKeysProvider`.
- **`ZeroEngine.Localization.Tmp` & `ZeroEngine.Localization.Tmp.Editor` (`Runtime/TMP`, `Editor/TMP`)**:
  - Auto-enabled via `versionDefines` (`com.unity.ugui >= 2.0.0` -> `ZEROENGINE_UGUI`).
  - Includes `LocalizedTmpText`, `RuntimeLocalizationTmpSync` (with idempotent `Bind()`/`Unbind()`), `LocalizedTmpFontRouter`, `TmpFontLocaleConfig`, `TmpFontCoverageValidator`, `TmpFontGovernanceRules`, and **`[InitializeOnLoad]` zero-glue Gate 10 auto-wiring** (`TmpFontCoverageAuditSource`).
- **`ZeroEngine.Localization.Editor` (`Editor/Audit`)**:
  - `LocalizationProjectManifestAsset` (explicit bindings + `TableDiscoveryFolder` + orphan scanning), `LocalizationTableCompiler` (CSV -> Asset + delta CSV export/merge), `LocalizationAuditService` (with composable `RegisterRule` & zero-glue auto-contributors), `LocalizationBuildGate`, `LocalizationEditorMenus`, `LocalizationCliRunner`, and `LocalizationWorkbenchWindow`.

## Portable CI Testing

```bash
dotnet test com.zerogamestudio.zeroengine.localization/Tools~/PortableTests/ZeroEngine.Localization.Core.Tests.csproj
```

## Version

`2.5.0` - Standardized AI localization & de-AI quality pipeline: declarative `LocalizationStyleGuide` (`style-guide.json`) + `LocalizationVoiceSheet` (`voice-sheet.csv`), context-rich JSONL `LocalizationPromptPackCodec`, **Gate 12 (`gate.style-deai`)** built-in cross-game de-AI & regional-term rules (non-blocking `Warning` by default) + `LocalizationStyleDensityReport`, `LocalizationReviewDiffCodec` with `SourceHash` & protected-token merge guards, Editor Workbench prompt-pack export, and reusable `Documentation~/AI-Localization-Workflow.md` SOP (100% backward-compatible with `2.4.0`).

`2.4.0` - AI-safe incremental delta sync (`SourceHash` concurrency guard, header target-locale validation, duplicate-key rejection, BOM & `Default` header preservation), glossary `:BodyAllowed` separation & dead-anchor detection & domain-scoped dialogue validation, real audit execution coverage counters (`LocalizationAuditReport.Coverage`), player vs non-player dialogue menu severity separation + dialogue body/linguistic completeness, and fail-closed foreign-asset overwrite guard + `syncCatalogAsset` in `LocalizationTableCompiler` (100% backward-compatible with `2.3.0`).

`2.3.0` - Pure-C# `ZeroEngine.Localization.Core` platform layer, unified `LocalizationMessageFormatter`, `CompositeLocalizationCatalog`, translator delta CSV sync, composable 11-gate audit engine, zero-glue Editor auto-wiring, and unified `RuntimeLocalizationHub` (100% backward-compatible with `2.2.0`).
