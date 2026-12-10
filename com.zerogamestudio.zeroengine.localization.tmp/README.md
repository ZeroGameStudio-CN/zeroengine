# ZeroEngine Localization TMP

`com.zerogamestudio.zeroengine.localization.tmp` provides reusable TextMesh Pro multi-locale font routing, shutdown submesh safety, static/dynamic atlas generation, glyph coverage validation, and release font atlas governance for ZeroEngine projects.

## Runtime (`ZeroEngine.Localization.Tmp`)

- `TmpFontLocaleConfig`: ScriptableObject declaring default primary font, locale primary fonts (`zh-CN`, `zh-TW`, `ja-JP`, `ko-KR`, etc.), fallback entries (such as `font.fallback.emoji`), routing mode (`AllExceptSkipped` / `ExplicitAllowList`), and skipped font/material names. Resolves exact locale -> unique language prefix -> default fallback.
- `LocalizedTmpFontRouter`: Routes `TMP_Text` components or UI hierarchies to the active locale font while respecting `ITmpFontTextAnnotation` authoring skip markers and material synchronization.
- `TmpFontRouteRegistry`: Single-owner active `TmpFontLocaleConfig` registry with `SubsystemRegistration` reset and `ConfigChanged` notification.
- `TmpSubMeshShutdownGuard`: Hooks `Application.quitting` to deactivate active live-scene `TMP_SubMeshUI` objects before native font teardown.

## Editor (`ZeroEngine.Localization.Tmp.Editor`)

- `TmpFontAssetTools`:
  - `CreateOrUpdateStaticFontAsset`: Bakes static TMP font assets (supports single-file `.ttf`/`.otf` and multi-face `.ttc` via `faceIndex`), preserves existing asset GUIDs and sub-asset references on Unity 6, cleans stray material keywords, and optionally detaches source font file dependencies (`ClearStaticFontSourceReferences`).
  - `EnsureDynamicFontRuntimeData`: Ensures dynamic TMP fonts keep `m_ClearDynamicDataOnBuild = false`.
  - `PruneUnusedAtlasTextures`: Removes detached orphaned `Texture2D` sub-assets from persistent TMP font assets.
  - `EnsureFallbackFont`: Wires a fallback `TMP_FontAsset` into a primary font's `fallbackFontAssetTable`.
- `TmpFontCoverageValidator`: Inspects glyph coverage across primary + fallback chains using `characterTable` and `FontEngine` without populating or dirtying persistent font atlases.
- `TmpFontGovernanceRules`: Reusable release/framework validation rules for atlas dimensions, texture counts, static/dynamic mode, placeholder rejection, disk budget, and fallback table membership.
