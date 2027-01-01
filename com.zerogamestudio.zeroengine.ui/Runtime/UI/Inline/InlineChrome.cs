using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Project-agnostic TMP inline rich-text chrome renderer (9-slice pills, header/section dividers,
    /// scoped <see cref="TMP_SpriteAsset"/> fallback wrapping, and Canvas-rebuild-safe deferred refresh).
    /// Only actively bound <see cref="TMP_Text"/> instances are observed.
    /// </summary>
    public static class InlineChrome
    {
        readonly struct SpriteWrapperKey : IEquatable<SpriteWrapperKey>
        {
            public readonly TMP_SpriteAsset BaseAsset;
            public readonly TMP_SpriteAsset OverlayAsset;
            public readonly TMP_SpriteAsset DefaultAsset;

            public SpriteWrapperKey(TMP_SpriteAsset baseAsset, TMP_SpriteAsset overlayAsset, TMP_SpriteAsset defaultAsset)
            {
                BaseAsset = baseAsset;
                OverlayAsset = overlayAsset;
                DefaultAsset = defaultAsset;
            }

            public bool Equals(SpriteWrapperKey other) =>
                ReferenceEquals(BaseAsset, other.BaseAsset) &&
                ReferenceEquals(OverlayAsset, other.OverlayAsset) &&
                ReferenceEquals(DefaultAsset, other.DefaultAsset);

            public override bool Equals(object obj) => obj is SpriteWrapperKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = 17;
                    h = h * 31 + RuntimeHelpers.GetHashCode(BaseAsset);
                    h = h * 31 + RuntimeHelpers.GetHashCode(OverlayAsset);
                    h = h * 31 + RuntimeHelpers.GetHashCode(DefaultAsset);
                    return h;
                }
            }
        }

        sealed class InlineChromePump : MonoBehaviour
        {
            void LateUpdate()
            {
                if (!ReferenceEquals(pump, this))
                {
                    DestroyRuntimeObject(gameObject);
                    return;
                }
                FlushPending();
            }

            void OnDestroy()
            {
                if (ReferenceEquals(pump, this))
                    pump = null;
            }
        }

        static readonly Dictionary<TMP_Text, InlineChromeBinding> activeBindings = new();
        static readonly HashSet<InlineChromeBinding> pendingBindings = new();
        static readonly List<InlineChromeBinding> flushBuffer = new();
        static readonly List<TMP_Text> staleBindingKeys = new();

        static readonly Dictionary<SpriteWrapperKey, TMP_SpriteAsset> spriteWrappers = new();
        static readonly HashSet<TMP_SpriteAsset> managedWrappers = new();
        static readonly List<SpriteWrapperKey> staleWrapperKeys = new();

        static Sprite sharedPillFillSprite;
        static Sprite sharedPillBorderSprite;
        static Texture2D sharedPillFillTexture;
        static Texture2D sharedPillBorderTexture;

        static InlineChromePump pump;
        static bool textChangedHooked;
        static bool isForcingMesh;

        internal static bool ForceInsideCanvasRebuildForTests;

        internal static bool IsInsideCanvasRebuild =>
            ForceInsideCanvasRebuildForTests ||
            CanvasUpdateRegistry.IsRebuildingGraphics() ||
            CanvasUpdateRegistry.IsRebuildingLayout();

        internal static bool IsTextChangedEventHookedForTests => textChangedHooked;
        internal static int ActiveBindingCountForTests => activeBindings.Count;
        internal static int PendingCountForTests => pendingBindings.Count;
        internal static int CachedWrapperCountForTests => spriteWrappers.Count;
        internal static bool HasSharedPillResourcesForTests =>
            sharedPillFillSprite || sharedPillBorderSprite || sharedPillFillTexture || sharedPillBorderTexture;
        internal static bool HasPumpForTests => pump != null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            if (textChangedHooked)
            {
                TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(HandleTextChanged);
                textChangedHooked = false;
            }
            activeBindings.Clear();
            pendingBindings.Clear();
            flushBuffer.Clear();
            staleBindingKeys.Clear();
            DestroyAllSpriteWrappers();
            DestroySharedPillResources();
            if (pump)
            {
                DestroyRuntimeObject(pump.gameObject);
                pump = null;
            }
            isForcingMesh = false;
            ForceInsideCanvasRebuildForTests = false;
        }

        /// <summary>
        /// Attaches inline chrome rendering to <paramref name="text"/>. Any existing binding on the same
        /// <see cref="TMP_Text"/> is cleanly disposed first. Dispose the returned binding to restore original state.
        /// </summary>
        public static InlineChromeBinding Attach(TMP_Text text, InlineTheme theme = null)
        {
            if (!text) throw new ArgumentNullException(nameof(text));
            PruneDestroyedBindings();
            if (activeBindings.TryGetValue(text, out var existing))
                existing.Dispose();

            var binding = new InlineChromeBinding(text, theme ?? InlineTheme.Default);
            activeBindings[text] = binding;
            EnsureTextChangedHook();
            return binding;
        }

        /// <summary>Returns the currently active binding for <paramref name="text"/>, or null if unbound.</summary>
        public static InlineChromeBinding GetBinding(TMP_Text text)
        {
            if (!text) return null;
            return activeBindings.TryGetValue(text, out var binding) && !binding.IsDisposed ? binding : null;
        }

        /// <summary>Prunes bindings whose target text was destroyed and releases shared GPU/asset resources when idle.</summary>
        public static void ReleaseUnusedResources()
        {
            PruneDestroyedBindings();
            PruneDestroyedSpriteWrappers();
            OverflowChrome.ReleaseUnusedResources();
        }

        /// <summary>Flushes any chrome updates deferred during a Canvas rebuild.</summary>
        public static void FlushPending()
        {
            PruneDestroyedBindings();
            if (pendingBindings.Count == 0 || IsInsideCanvasRebuild)
                return;

            flushBuffer.Clear();
            foreach (var binding in pendingBindings)
                flushBuffer.Add(binding);
            pendingBindings.Clear();

            for (int i = 0; i < flushBuffer.Count; i++)
            {
                var binding = flushBuffer[i];
                if (binding != null && !binding.IsDisposed)
                    binding.FlushDeferred();
            }
            flushBuffer.Clear();
            PruneDestroyedBindings();
        }

        internal static void UnregisterBinding(InlineChromeBinding binding)
        {
            if (binding == null) return;
            pendingBindings.Remove(binding);
            if (binding.TargetKey is not null &&
                activeBindings.TryGetValue(binding.TargetKey, out var current) &&
                ReferenceEquals(current, binding))
            {
                activeBindings.Remove(binding.TargetKey);
            }
            CleanupSharedResourcesIfIdle();
        }

        internal static void EnqueuePending(InlineChromeBinding binding)
        {
            if (binding == null || binding.IsDisposed) return;
            pendingBindings.Add(binding);
            EnsurePump();
        }

        internal static void ForceMeshUpdateGuarded(TMP_Text text)
        {
            if (!text) return;
            isForcingMesh = true;
            try { text.ForceMeshUpdate(false, false); }
            finally { isForcingMesh = false; }
        }

        internal static bool IsManagedWrapper(TMP_SpriteAsset asset) =>
            asset && managedWrappers.Contains(asset);

        internal static TMP_SpriteAsset TryGetDefaultSpriteAsset()
        {
            var settings = TMP_Settings.LoadDefaultSettings();
            var sheet = settings ? TMP_Settings.defaultSpriteAsset : null;
            return sheet ? sheet : null;
        }

        internal static TMP_SpriteAsset ResolveEffectiveSpriteAsset(TMP_SpriteAsset original, TMP_SpriteAsset overlay)
        {
            if (!overlay || !overlay.material || !overlay.spriteSheet)
                return null;

            PruneDestroyedSpriteWrappers();

            var normalizedOriginal = original ? original : null;
            var defaultSheet = TryGetDefaultSpriteAsset();
            if (!normalizedOriginal && !defaultSheet)
                return overlay;

            if (normalizedOriginal == overlay)
                return overlay;

            var key = new SpriteWrapperKey(normalizedOriginal, overlay, defaultSheet);
            if (spriteWrappers.TryGetValue(key, out var wrapper) && wrapper)
                return wrapper;

            wrapper = CreateSpriteWrapper(normalizedOriginal, overlay, defaultSheet);
            spriteWrappers[key] = wrapper;
            managedWrappers.Add(wrapper);
            return wrapper;
        }

        internal static void PruneDestroyedSpriteWrappers()
        {
            if (spriteWrappers.Count == 0) return;
            staleWrapperKeys.Clear();
            foreach (var kv in spriteWrappers)
            {
                bool deadBase = kv.Key.BaseAsset is not null && !kv.Key.BaseAsset;
                bool deadDefault = kv.Key.DefaultAsset is not null && !kv.Key.DefaultAsset;
                if (deadBase || deadDefault || !kv.Key.OverlayAsset || !kv.Value)
                    staleWrapperKeys.Add(kv.Key);
            }
            for (int i = 0; i < staleWrapperKeys.Count; i++)
            {
                var key = staleWrapperKeys[i];
                if (spriteWrappers.TryGetValue(key, out var wrapper))
                {
                    managedWrappers.Remove(wrapper);
                    DestroyRuntimeObject(wrapper);
                }
                spriteWrappers.Remove(key);
            }
            staleWrapperKeys.Clear();
        }

        internal static void EnsureSharedPillSprites(out Sprite fillSprite, out Sprite borderSprite)
        {
            if (sharedPillFillSprite && sharedPillBorderSprite && sharedPillFillTexture && sharedPillBorderTexture)
            {
                fillSprite = sharedPillFillSprite;
                borderSprite = sharedPillBorderSprite;
                return;
            }
            DestroySharedPillResources();

            const int size = 32;
            const float center = (size - 1) * 0.5f;
            const float halfExtent = 15.0f;
            const float radius = 6.0f;
            const float innerExtent = halfExtent - radius;
            const float strokeWidth = 1.25f;

            var fillTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ZeroEngine_InlinePillFill",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            var borderTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ZeroEngine_InlinePillBorder",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            sharedPillFillTexture = fillTex;
            sharedPillBorderTexture = borderTex;

            for (int y = 0; y < size; y++)
            {
                float vFrac = y / (float)(size - 1);
                float fillShade = Mathf.Lerp(0.86f, 1.0f, vFrac);
                float rimShade = Mathf.Lerp(0.76f, 1.0f, vFrac);
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs(x - center) - innerExtent;
                    float dy = Mathf.Abs(y - center) - innerExtent;
                    float ox = Mathf.Max(dx, 0f);
                    float oy = Mathf.Max(dy, 0f);
                    float sdf = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(dx, dy), 0f) - radius;

                    float fillAlpha = Mathf.Clamp01(0.5f - sdf);
                    fillTex.SetPixel(x, y, new Color(fillShade, fillShade, fillShade, fillAlpha));

                    float outerEdge = Mathf.Clamp01(0.5f - sdf);
                    float innerEdge = Mathf.Clamp01(sdf + strokeWidth + 0.5f);
                    float ringAlpha = outerEdge * innerEdge;
                    borderTex.SetPixel(x, y, new Color(rimShade, rimShade, rimShade, ringAlpha));
                }
            }
            fillTex.Apply();
            borderTex.Apply();

            var sliceBorder = new Vector4(9f, 9f, 9f, 9f);
            sharedPillFillSprite = Sprite.Create(fillTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, sliceBorder);
            sharedPillFillSprite.name = "ZeroEngine_InlinePillFillSprite";
            sharedPillFillSprite.hideFlags = HideFlags.HideAndDontSave;
            sharedPillBorderSprite = Sprite.Create(borderTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, sliceBorder);
            sharedPillBorderSprite.name = "ZeroEngine_InlinePillBorderSprite";
            sharedPillBorderSprite.hideFlags = HideFlags.HideAndDontSave;

            fillSprite = sharedPillFillSprite;
            borderSprite = sharedPillBorderSprite;
        }

        internal static void DestroyRuntimeObject(UnityEngine.Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        static TMP_SpriteAsset CreateSpriteWrapper(TMP_SpriteAsset original, TMP_SpriteAsset overlay, TMP_SpriteAsset defaultSheet)
        {
            var wrapper = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
            wrapper.name = "ZeroEngine_InlineSpriteWrapper_" + overlay.name + (original ? "_" + original.name : string.Empty);
            wrapper.hideFlags = HideFlags.HideAndDontSave;
            InlineProceduralSpriteAssets.InitializeVersion(wrapper);
            wrapper.spriteSheet = overlay.spriteSheet;
            wrapper.material = overlay.material;
            wrapper.hashCode = TMP_TextUtilities.GetSimpleHashCode(wrapper.name);
            wrapper.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(overlay.material.name);

            var glyphByIndex = new Dictionary<uint, TMP_SpriteGlyph>();
            if (overlay.spriteGlyphTable != null)
            {
                for (int i = 0; i < overlay.spriteGlyphTable.Count; i++)
                {
                    var src = overlay.spriteGlyphTable[i];
                    if (src == null) continue;
                    var cloned = new TMP_SpriteGlyph(src.index, src.metrics, src.glyphRect, src.scale, src.atlasIndex);
                    wrapper.spriteGlyphTable.Add(cloned);
                    glyphByIndex[cloned.index] = cloned;
                }
            }

            if (overlay.spriteCharacterTable != null)
            {
                for (int i = 0; i < overlay.spriteCharacterTable.Count; i++)
                {
                    var src = overlay.spriteCharacterTable[i];
                    if (src == null) continue;
                    if (!glyphByIndex.TryGetValue(src.glyphIndex, out var glyph) && src.glyph != null)
                        glyphByIndex.TryGetValue(src.glyph.index, out glyph);
                    if (glyph == null) continue;
                    var clonedChar = new TMP_SpriteCharacter(src.unicode, wrapper, glyph)
                    {
                        name = src.name,
                        scale = src.scale
                    };
                    wrapper.spriteCharacterTable.Add(clonedChar);
                }
            }

            var fallbacks = new List<TMP_SpriteAsset>(4);
            if (original && original != overlay)
                fallbacks.Add(original);
            if (defaultSheet && defaultSheet != overlay && defaultSheet != original)
                fallbacks.Add(defaultSheet);
            if (overlay.fallbackSpriteAssets != null)
            {
                for (int i = 0; i < overlay.fallbackSpriteAssets.Count; i++)
                {
                    var fb = overlay.fallbackSpriteAssets[i];
                    if (fb && fb != overlay && !fallbacks.Contains(fb))
                        fallbacks.Add(fb);
                }
            }
            if (fallbacks.Count > 0)
                wrapper.fallbackSpriteAssets = fallbacks;

            wrapper.UpdateLookupTables();
            return wrapper;
        }

        static void EnsureTextChangedHook()
        {
            if (textChangedHooked) return;
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(HandleTextChanged);
            textChangedHooked = true;
        }

        static void EnsurePump()
        {
            if (pump || !Application.isPlaying) return;
            var go = new GameObject("ZeroEngine_InlineChromePump")
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild
            };
            UnityEngine.Object.DontDestroyOnLoad(go);
            pump = go.AddComponent<InlineChromePump>();
        }

        static void HandleTextChanged(UnityEngine.Object changed)
        {
            if (isForcingMesh || changed is not TMP_Text text)
                return;
            if (!activeBindings.TryGetValue(text, out var binding) || binding.IsDisposed)
                return;
            binding.OnTargetTextChanged();
        }

        static void PruneDestroyedBindings()
        {
            if (activeBindings.Count == 0) return;
            staleBindingKeys.Clear();
            foreach (var kv in activeBindings)
                if (!kv.Key || kv.Value == null || kv.Value.IsDisposed)
                    staleBindingKeys.Add(kv.Key);
            for (int i = 0; i < staleBindingKeys.Count; i++)
            {
                var key = staleBindingKeys[i];
                if (activeBindings.TryGetValue(key, out var binding) && binding != null && !binding.IsDisposed)
                    binding.Dispose();
                else
                    activeBindings.Remove(key);
            }
            staleBindingKeys.Clear();
            CleanupSharedResourcesIfIdle();
        }

        static void CleanupSharedResourcesIfIdle()
        {
            if (activeBindings.Count > 0) return;
            if (textChangedHooked)
            {
                TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(HandleTextChanged);
                textChangedHooked = false;
            }
            pendingBindings.Clear();
            if (pump)
            {
                DestroyRuntimeObject(pump.gameObject);
                pump = null;
            }
            DestroyAllSpriteWrappers();
            DestroySharedPillResources();
        }

        static void DestroyAllSpriteWrappers()
        {
            foreach (var wrapper in spriteWrappers.Values)
                DestroyRuntimeObject(wrapper);
            spriteWrappers.Clear();
            managedWrappers.Clear();
            staleWrapperKeys.Clear();
        }

        static void DestroySharedPillResources()
        {
            DestroyRuntimeObject(sharedPillFillSprite);
            DestroyRuntimeObject(sharedPillBorderSprite);
            DestroyRuntimeObject(sharedPillFillTexture);
            DestroyRuntimeObject(sharedPillBorderTexture);
            sharedPillFillSprite = null;
            sharedPillBorderSprite = null;
            sharedPillFillTexture = null;
            sharedPillBorderTexture = null;
        }
    }

    /// <summary>Scoped inline chrome controller bound to a single <see cref="TMP_Text"/> instance.</summary>
    public sealed class InlineChromeBinding : IDisposable
    {
        readonly TMP_Text target;
        InlineTheme theme;
        InlinePillLayer pillLayer;
        List<RectTransform> dividers;

        TMP_SpriteAsset originalSpriteAsset;
        bool hasOriginalSpriteAsset;
        TMP_SpriteAsset appliedSpriteAsset;
        TMP_SpriteAsset appliedOverlayAsset;

        bool pendingSpriteSync;
        bool pendingChromeSync;
        bool pendingHide;
        bool disposed;

        public TMP_Text Target => target;
        internal TMP_Text TargetKey => target;
        public InlineTheme Theme
        {
            get => theme;
            set => SetTheme(value);
        }
        public bool IsDisposed => disposed;
        public int ActivePillCount => pillLayer ? pillLayer.ActiveCount : 0;
        public int PooledPillCount => pillLayer ? pillLayer.PooledCount : 0;
        public int ActiveDividerCount => CountActiveDividers();

        internal InlinePillLayer PillLayerForTests => pillLayer;
        internal IReadOnlyList<RectTransform> DividersForTests => dividers;

        internal InlineChromeBinding(TMP_Text text, InlineTheme initialTheme)
        {
            target = text;
            theme = initialTheme ?? InlineTheme.Default;
        }

        /// <summary>Updates the theme without destroying pooled chrome objects.</summary>
        public void SetTheme(InlineTheme nextTheme)
        {
            if (disposed) return;
            var resolved = nextTheme ?? InlineTheme.Default;
            if (ReferenceEquals(theme, resolved)) return;
            theme = resolved;
            if (!target) return;
            SyncSpriteAsset(target.text);
            if (ActivePillCount > 0 || ActiveDividerCount > 0 ||
                InlineMarkup.ContainsPills(target.text) || InlineMarkup.ContainsDividers(target.text))
            {
                Refresh(forceMeshUpdate: false);
            }
        }

        /// <summary>
        /// Prepares the scoped <see cref="TMP_SpriteAsset"/> before text measurement (<c>GetPreferredValues</c>)
        /// or assigning <c>text.text</c>. Safe to call during Canvas rebuild (defers automatically).
        /// </summary>
        public void Prepare(string nextText)
        {
            if (disposed || !target) return;
            SyncSpriteAsset(nextText ?? string.Empty);
        }

        /// <summary>Synchronizes sprites, inline dividers, and inline pills for the target's current text.</summary>
        public void Refresh(bool forceMeshUpdate = false)
        {
            if (disposed || !target) return;
            pendingHide = false;
            SyncSpriteAsset(target.text);
            if (InlineChrome.IsInsideCanvasRebuild)
            {
                pendingChromeSync = true;
                InlineChrome.EnqueuePending(this);
                return;
            }
            pendingChromeSync = false;
            SyncDividers(forceMeshUpdate);
            SyncPills(forceMeshUpdate: forceMeshUpdate && !InlineMarkup.ContainsDividers(target.text));
        }

        /// <summary>Queues a deferred post-layout refresh on the next frame's LateUpdate.</summary>
        public void ScheduleRefresh()
        {
            if (disposed || !target) return;
            pendingHide = false;
            pendingChromeSync = true;
            InlineChrome.EnqueuePending(this);
        }

        /// <summary>Hides rendered pills and dividers while keeping pooled objects warm for reuse.</summary>
        public void Hide()
        {
            if (disposed) return;
            if (InlineChrome.IsInsideCanvasRebuild)
            {
                pendingHide = true;
                pendingChromeSync = false;
                InlineChrome.EnqueuePending(this);
                return;
            }
            pendingHide = false;
            pendingChromeSync = false;
            HideDividers();
            pillLayer?.HideAll();
        }

        /// <summary>Idempotently detaches chrome, destroys owned overlay objects, and restores the original sprite asset.</summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            pendingSpriteSync = false;
            pendingChromeSync = false;
            pendingHide = false;

            RestoreSpriteAssetIfManaged();

            if (pillLayer)
            {
                pillLayer.DetachOwner();
                InlineChrome.DestroyRuntimeObject(pillLayer.gameObject);
                pillLayer = null;
            }

            if (dividers != null)
            {
                for (int i = 0; i < dividers.Count; i++)
                    if (dividers[i])
                        InlineChrome.DestroyRuntimeObject(dividers[i].gameObject);
                dividers.Clear();
                dividers = null;
            }

            InlineChrome.UnregisterBinding(this);
        }

        internal void OnTargetTextChanged()
        {
            if (disposed || !target) return;
            pendingHide = false;
            SyncSpriteAsset(target.text);
            bool hasChrome = InlineMarkup.ContainsPills(target.text) || InlineMarkup.ContainsDividers(target.text);
            bool hasExisting = (pillLayer && pillLayer.ActiveCount > 0) || CountActiveDividers() > 0;
            if (hasChrome || hasExisting)
            {
                pendingChromeSync = true;
                InlineChrome.EnqueuePending(this);
            }
        }

        internal void FlushDeferred()
        {
            if (disposed) return;
            if (!target)
            {
                Dispose();
                return;
            }
            if (InlineChrome.IsInsideCanvasRebuild)
            {
                InlineChrome.EnqueuePending(this);
                return;
            }
            if (pendingHide)
            {
                pendingHide = false;
                pendingChromeSync = false;
                HideDividers();
                pillLayer?.HideAll();
                if (pendingSpriteSync)
                    SyncSpriteAsset(target.text);
                return;
            }
            if (pendingSpriteSync)
                SyncSpriteAsset(target.text);
            if (pendingChromeSync)
            {
                pendingChromeSync = false;
                SyncDividers(forceMeshUpdate: false);
                SyncPills(forceMeshUpdate: false);
            }
        }

        void SyncSpriteAsset(string effectiveText)
        {
            if (!target) return;

            var overlay = theme != null ? theme.SpriteAsset : null;
            bool overlayUsable = overlay && overlay.material && overlay.spriteSheet;
            bool needsOverlay = overlayUsable &&
                InlineMarkup.ContainsSpriteReference(effectiveText, theme.SpriteNamePrefix);

            var current = target.spriteAsset;
            bool isApplied = appliedSpriteAsset && current == appliedSpriteAsset;

            if (InlineChrome.IsInsideCanvasRebuild)
            {
                bool needsChange = (needsOverlay && (!isApplied || appliedOverlayAsset != overlay)) ||
                    (!needsOverlay && isApplied);
                if (needsChange)
                {
                    pendingSpriteSync = true;
                    InlineChrome.EnqueuePending(this);
                }
                return;
            }

            pendingSpriteSync = false;

            if (needsOverlay)
            {
                if (hasOriginalSpriteAsset && originalSpriteAsset is not null && !originalSpriteAsset)
                {
                    InlineChrome.PruneDestroyedSpriteWrappers();
                    originalSpriteAsset = null;
                    appliedSpriteAsset = null;
                    appliedOverlayAsset = null;
                    isApplied = false;
                }

                if (!isApplied)
                {
                    if (!InlineChrome.IsManagedWrapper(current))
                    {
                        originalSpriteAsset = current;
                        hasOriginalSpriteAsset = true;
                    }
                }
                else if (appliedOverlayAsset == overlay)
                {
                    return;
                }

                var effective = InlineChrome.ResolveEffectiveSpriteAsset(
                    hasOriginalSpriteAsset ? originalSpriteAsset : null,
                    overlay);
                if (!effective) return;

                target.spriteAsset = effective;
                appliedSpriteAsset = effective;
                appliedOverlayAsset = overlay;
                return;
            }

            RestoreSpriteAssetIfManaged();
        }

        void RestoreSpriteAssetIfManaged()
        {
            if (target && appliedSpriteAsset && target.spriteAsset == appliedSpriteAsset)
                target.spriteAsset = hasOriginalSpriteAsset ? originalSpriteAsset : null;
            appliedSpriteAsset = null;
            appliedOverlayAsset = null;
            originalSpriteAsset = null;
            hasOriginalSpriteAsset = false;
        }

        void SyncPills(bool forceMeshUpdate)
        {
            if (!target) return;
            bool hasPills = InlineMarkup.ContainsPills(target.text);
            if (!pillLayer)
            {
                if (!hasPills) return;
                pillLayer = InlinePillLayer.Create(this, target);
                if (!pillLayer) return;
            }
            if (!hasPills)
            {
                pillLayer.HideAll();
                return;
            }
            pillLayer.Rebuild(theme, forceMeshUpdate);
        }

        void SyncDividers(bool forceMeshUpdate)
        {
            if (!target) return;
            if (!InlineMarkup.ContainsDividers(target.text))
            {
                HideDividers();
                return;
            }
            if (!target.gameObject.activeInHierarchy)
                return;

            if (forceMeshUpdate)
                InlineChrome.ForceMeshUpdateGuarded(target);

            var textInfo = target.textInfo;
            if (textInfo == null || textInfo.linkCount <= 0 || textInfo.characterCount <= 0 || textInfo.lineCount <= 0)
            {
                HideDividers();
                return;
            }

            var rect = target.rectTransform.rect;
            var margin = target.margin;
            float width = rect.width - margin.x - margin.z;
            if (width <= 1f)
            {
                HideDividers();
                return;
            }

            var rootCanvas = target.canvas ? target.canvas.rootCanvas : null;
            float rootLossyY = rootCanvas ? Mathf.Abs(rootCanvas.transform.lossyScale.y) : 0f;
            float scaleFactor = rootCanvas && rootCanvas.scaleFactor > 0.01f ? rootCanvas.scaleFactor : 1f;
            float referenceScaleY = rootLossyY > 0.0001f ? rootLossyY : scaleFactor;
            float relativeScaleY = Mathf.Abs(target.rectTransform.lossyScale.y) / referenceScaleY;
            float effectiveScaleY = Mathf.Clamp(relativeScaleY * scaleFactor, 0.65f, 1f);

            int used = 0;
            int linkLimit = Mathf.Min(textInfo.linkCount, textInfo.linkInfo.Length);
            int charLimit = Mathf.Min(textInfo.characterCount, textInfo.characterInfo.Length);
            int lineLimit = Mathf.Min(textInfo.lineCount, textInfo.lineInfo.Length);

            for (int i = 0; i < linkLimit; i++)
            {
                string linkId = textInfo.linkInfo[i].GetLinkID();
                if (!InlineMarkup.TryParseDividerKind(linkId, out var kind))
                    continue;

                int markerChar = textInfo.linkInfo[i].linkTextfirstCharacterIndex;
                if (markerChar < 0) continue;

                int clampedChar = Mathf.Clamp(markerChar, 0, charLimit - 1);
                int linkLine = Mathf.Clamp(textInfo.characterInfo[clampedChar].lineNumber, 0, lineLimit - 1);

                int prevLine = -1;
                for (int li = linkLine - 1; li >= 0; li--)
                    if (textInfo.lineInfo[li].visibleCharacterCount > 0) { prevLine = li; break; }

                int nextLine = -1;
                for (int li = linkLine; li < lineLimit; li++)
                    if (textInfo.lineInfo[li].visibleCharacterCount > 0) { nextLine = li; break; }

                if (prevLine < 0 || nextLine < 0 || prevLine >= nextLine) continue;

                dividers ??= new List<RectTransform>(2);
                RectTransform rule;
                if (used < dividers.Count && dividers[used])
                {
                    rule = dividers[used];
                }
                else
                {
                    rule = CreateDivider(target.rectTransform, kind == InlineDividerKind.Header ? "Inline Header Rule" : "Inline Section Rule");
                    if (used < dividers.Count) dividers[used] = rule;
                    else dividers.Add(rule);
                }
                used++;

                var style = theme.ResolveDividerStyle(kind);
                float ruleHeight = Mathf.Clamp(style.BaseHeight / effectiveScaleY, style.BaseHeight, style.MaxHeight);
                float prevBottom = textInfo.lineInfo[prevLine].descender;
                float nextTop = textInfo.lineInfo[nextLine].ascender;
                float ruleY = prevBottom > nextTop ? Mathf.Lerp(prevBottom, nextTop, 0.48f) : (prevBottom + nextTop) * 0.5f;

                if (rule.parent != target.rectTransform)
                    rule.SetParent(target.rectTransform, false);
                rule.anchorMin = rule.anchorMax = new Vector2(0f, target.rectTransform.pivot.y);
                rule.pivot = new Vector2(0f, 0.5f);
                rule.sizeDelta = new Vector2(width, ruleHeight);
                rule.localPosition = new Vector3(rect.xMin + margin.x, Mathf.Round(ruleY), 0f);
                rule.localScale = Vector3.one;

                int targetLayer = target.gameObject.layer;
                if (rule.gameObject.layer != targetLayer)
                    rule.gameObject.layer = targetLayer;
                rule.SetAsLastSibling();

                if (rule.TryGetComponent<Image>(out var ruleImg))
                    ruleImg.color = style.LineColor;

                if (rule.childCount > 0 && rule.GetChild(0) is RectTransform accent)
                {
                    if (accent.gameObject.layer != targetLayer)
                        accent.gameObject.layer = targetLayer;
                    bool showAccent = style.HasAccent && style.AccentMaxWidth > 0f && style.AccentColor.a > 0;
                    if (accent.gameObject.activeSelf != showAccent)
                        accent.gameObject.SetActive(showAccent);
                    if (showAccent)
                    {
                        accent.offsetMax = new Vector2(Mathf.Min(style.AccentMaxWidth, width * style.AccentWidthRatio), 0f);
                        if (accent.TryGetComponent<Image>(out var accentImg))
                            accentImg.color = style.AccentColor;
                    }
                }

                if (!rule.gameObject.activeSelf)
                    rule.gameObject.SetActive(true);
            }

            if (dividers != null)
            {
                for (int i = used; i < dividers.Count; i++)
                    if (dividers[i] && dividers[i].gameObject.activeSelf)
                        dividers[i].gameObject.SetActive(false);
            }
        }

        void HideDividers()
        {
            if (dividers == null) return;
            for (int i = 0; i < dividers.Count; i++)
                if (dividers[i] && dividers[i].gameObject.activeSelf)
                    dividers[i].gameObject.SetActive(false);
        }

        int CountActiveDividers()
        {
            if (dividers == null) return 0;
            int count = 0;
            for (int i = 0; i < dividers.Count; i++)
                if (dividers[i] && dividers[i].gameObject.activeSelf)
                    count++;
            return count;
        }

        static RectTransform CreateDivider(RectTransform parent, string name)
        {
            var ruleGo = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement))
            {
                layer = parent.gameObject.layer,
                hideFlags = HideFlags.DontSave
            };
            var rule = (RectTransform)ruleGo.transform;
            rule.SetParent(parent, false);
            ruleGo.GetComponent<LayoutElement>().ignoreLayout = true;
            rule.anchorMin = rule.anchorMax = new Vector2(0f, parent.pivot.y);
            rule.pivot = new Vector2(0f, 0.5f);
            rule.sizeDelta = new Vector2(0f, 1f);
            var ruleImg = ruleGo.GetComponent<Image>();
            ruleImg.raycastTarget = false;

            var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image))
            {
                layer = parent.gameObject.layer,
                hideFlags = HideFlags.DontSave
            };
            var accent = (RectTransform)accentGo.transform;
            accent.SetParent(rule, false);
            accent.anchorMin = new Vector2(0f, 0f);
            accent.anchorMax = new Vector2(0f, 1f);
            accent.pivot = new Vector2(0f, 0.5f);
            accent.offsetMin = Vector2.zero;
            accent.offsetMax = new Vector2(44f, 0f);
            var accentImg = accentGo.GetComponent<Image>();
            accentImg.raycastTarget = false;
            accentGo.SetActive(false);

            ruleGo.SetActive(false);
            return rule;
        }
    }

    internal sealed class InlinePillLayer : MonoBehaviour
    {
        struct PillView
        {
            public RectTransform Root;
            public Image Fill;
            public Image Border;
        }

        InlineChromeBinding owner;
        TMP_Text target;
        RectTransform layerRect;
        Transform anchorSibling;
        readonly List<PillView> pool = new();
        int activeCount;

        public int ActiveCount => activeCount;
        public int PooledCount => pool.Count;

        static bool ResolveHost(TMP_Text text, out Transform hostParent, out Transform behindTarget)
        {
            hostParent = null;
            behindTarget = null;
            if (!text) return false;
            var textParent = text.transform.parent;
            if (!textParent) return false;

            hostParent = textParent;
            behindTarget = text.transform;
            if (textParent.GetComponent<LayoutGroup>() != null && textParent.parent != null)
            {
                hostParent = textParent.parent;
                behindTarget = textParent;
            }
            return true;
        }

        public static InlinePillLayer Create(InlineChromeBinding binding, TMP_Text text)
        {
            if (!ResolveHost(text, out var hostParent, out var behindTarget))
                return null;

            var go = new GameObject("InlinePillLayer", typeof(RectTransform), typeof(LayoutElement))
            {
                layer = text.gameObject.layer,
                hideFlags = HideFlags.DontSave
            };
            var rt = (RectTransform)go.transform;
            rt.SetParent(hostParent, false);
            rt.SetSiblingIndex(behindTarget.GetSiblingIndex());
            go.GetComponent<LayoutElement>().ignoreLayout = true;

            var layer = go.AddComponent<InlinePillLayer>();
            layer.owner = binding;
            layer.target = text;
            layer.layerRect = rt;
            layer.anchorSibling = behindTarget;
            return layer;
        }

        public void DetachOwner() => owner = null;

        public void HideAll()
        {
            for (int i = 0; i < activeCount; i++)
                if (pool[i].Root && pool[i].Root.gameObject.activeSelf)
                    pool[i].Root.gameObject.SetActive(false);
            activeCount = 0;
        }

        public void Rebuild(InlineTheme theme, bool forceMeshUpdate)
        {
            if (!target || !target.gameObject.activeInHierarchy || !target.enabled)
            {
                HideAll();
                return;
            }
            if (!InlineMarkup.ContainsPills(target.text))
            {
                HideAll();
                return;
            }

            if (forceMeshUpdate)
                InlineChrome.ForceMeshUpdateGuarded(target);

            if (!SyncLayerTransform())
                return;

            var textInfo = target.textInfo;
            if (textInfo == null || textInfo.linkCount <= 0 || textInfo.characterCount <= 0)
            {
                HideAll();
                return;
            }

            Sprite defaultFill = null;
            Sprite defaultBorder = null;
            var pivot = target.rectTransform.pivot;
            int used = 0;
            int linkLimit = Mathf.Min(textInfo.linkCount, textInfo.linkInfo.Length);
            int charLimit = Mathf.Min(textInfo.characterCount, textInfo.characterInfo.Length);

            for (int li = 0; li < linkLimit; li++)
            {
                var link = textInfo.linkInfo[li];
                string id = link.GetLinkID();
                if (!InlineMarkup.TryParsePillStyleId(id, out string styleId))
                    continue;

                var style = theme != null ? theme.ResolvePillStyle(styleId) : InlinePillStyle.Default;
                Sprite fillSprite = style.FillSprite;
                Sprite borderSprite = style.BorderSprite;
                if (!fillSprite || !borderSprite)
                {
                    if (!defaultFill || !defaultBorder)
                        InlineChrome.EnsureSharedPillSprites(out defaultFill, out defaultBorder);
                    if (!fillSprite) fillSprite = defaultFill;
                    if (!borderSprite) borderSprite = defaultBorder;
                }

                int first = Mathf.Max(0, link.linkTextfirstCharacterIndex);
                int endExclusive = Mathf.Min(charLimit, first + link.linkTextLength);
                if (first >= endExclusive) continue;

                int segLine = -1;
                float minX = 0f, maxX = 0f, minInkY = 0f, maxInkY = 0f, maxAsc = 0f, minDesc = 0f, maxPt = 0f;
                bool hasSeg = false;

                for (int ci = first; ci < endExclusive; ci++)
                {
                    var ch = textInfo.characterInfo[ci];
                    if (!ch.isVisible) continue;
                    if (hasSeg && ch.lineNumber != segLine)
                    {
                        EmitPill(ref used, pivot, fillSprite, borderSprite, style.FillColor, style.BorderColor,
                            minX, maxX, minInkY, maxInkY, maxAsc, minDesc, maxPt);
                        hasSeg = false;
                    }
                    float cMinX = Mathf.Min(ch.bottomLeft.x, ch.origin);
                    float cMaxX = Mathf.Max(ch.topRight.x, ch.xAdvance);
                    float cMinY = ch.bottomLeft.y;
                    float cMaxY = ch.topRight.y;
                    if (!hasSeg)
                    {
                        segLine = ch.lineNumber;
                        minX = cMinX;
                        maxX = cMaxX;
                        minInkY = cMinY;
                        maxInkY = cMaxY;
                        maxAsc = ch.ascender;
                        minDesc = ch.descender;
                        maxPt = ch.pointSize;
                        hasSeg = true;
                    }
                    else
                    {
                        if (cMinX < minX) minX = cMinX;
                        if (cMaxX > maxX) maxX = cMaxX;
                        if (cMinY < minInkY) minInkY = cMinY;
                        if (cMaxY > maxInkY) maxInkY = cMaxY;
                        if (ch.ascender > maxAsc) maxAsc = ch.ascender;
                        if (ch.descender < minDesc) minDesc = ch.descender;
                        if (ch.pointSize > maxPt) maxPt = ch.pointSize;
                    }
                }

                if (hasSeg)
                {
                    EmitPill(ref used, pivot, fillSprite, borderSprite, style.FillColor, style.BorderColor,
                        minX, maxX, minInkY, maxInkY, maxAsc, minDesc, maxPt);
                }
            }

            for (int i = used; i < pool.Count; i++)
                if (pool[i].Root && pool[i].Root.gameObject.activeSelf)
                    pool[i].Root.gameObject.SetActive(false);
            activeCount = used;
        }

        bool EnsureHostAttachment()
        {
            if (!ResolveHost(target, out var desiredParent, out var desiredSibling))
                return false;
            if (layerRect.parent != desiredParent)
                layerRect.SetParent(desiredParent, false);
            anchorSibling = desiredSibling;
            int desiredLayer = target.gameObject.layer;
            if (gameObject.layer != desiredLayer)
            {
                gameObject.layer = desiredLayer;
                for (int i = 0; i < pool.Count; i++)
                {
                    if (pool[i].Root) pool[i].Root.gameObject.layer = desiredLayer;
                    if (pool[i].Border) pool[i].Border.gameObject.layer = desiredLayer;
                }
            }
            return true;
        }

        bool SyncLayerTransform()
        {
            if (!target || !layerRect) return false;
            if (!EnsureHostAttachment())
            {
                HideAll();
                return false;
            }
            var targetRect = target.rectTransform;
            var parent = layerRect.parent as RectTransform;
            if (!parent)
            {
                HideAll();
                return false;
            }

            if (anchorSibling && anchorSibling.parent == layerRect.parent)
            {
                int targetIdx = anchorSibling.GetSiblingIndex();
                int myIdx = layerRect.GetSiblingIndex();
                if (myIdx > targetIdx)
                    layerRect.SetSiblingIndex(targetIdx);
            }

            layerRect.anchorMin = layerRect.anchorMax = new Vector2(0.5f, 0.5f);
            layerRect.pivot = targetRect.pivot;
            layerRect.sizeDelta = targetRect.rect.size;
            layerRect.position = targetRect.position;
            layerRect.rotation = targetRect.rotation;
            var pScale = parent.lossyScale;
            var tScale = targetRect.lossyScale;
            layerRect.localScale = new Vector3(
                Mathf.Abs(pScale.x) > 1e-5f ? tScale.x / pScale.x : 1f,
                Mathf.Abs(pScale.y) > 1e-5f ? tScale.y / pScale.y : 1f,
                Mathf.Abs(pScale.z) > 1e-5f ? tScale.z / pScale.z : 1f);
            return true;
        }

        void EmitPill(ref int used, Vector2 pivot, Sprite fillSprite, Sprite borderSprite,
            Color32 fillColor, Color32 borderColor,
            float minX, float maxX, float minInkY, float maxInkY, float maxAsc, float minDesc, float maxPt)
        {
            float padX = Mathf.Clamp(maxPt * 0.32f, 4.5f, 7.5f);
            float padY = Mathf.Clamp(maxPt * 0.16f, 2.5f, 4.0f);
            float left = minX - padX;
            float right = maxX + padX;
            float baseH = Mathf.Max(maxAsc - minDesc, maxInkY - minInkY);
            float metricMid = (maxAsc + minDesc) * 0.5f;
            float inkMid = (maxInkY + minInkY) * 0.5f;
            float centerY = Mathf.Lerp(metricMid, inkMid, 0.55f);
            float halfH = baseH * 0.5f + padY;
            float top = Mathf.Max(centerY + halfH, maxInkY + padY * 0.85f);
            float bottom = Mathf.Min(centerY - halfH, minInkY - padY * 0.85f);

            PillView view;
            if (used < pool.Count && pool[used].Root)
            {
                view = pool[used];
            }
            else
            {
                view = CreatePillView(fillSprite, borderSprite);
                if (used < pool.Count) pool[used] = view;
                else pool.Add(view);
            }
            used++;

            view.Root.anchorMin = view.Root.anchorMax = pivot;
            view.Root.pivot = new Vector2(0.5f, 0.5f);
            view.Root.anchoredPosition = new Vector2((left + right) * 0.5f, (top + bottom) * 0.5f);
            view.Root.sizeDelta = new Vector2(Mathf.Max(16f, right - left), Mathf.Max(18f, top - bottom));
            if (view.Fill.sprite != fillSprite)
                view.Fill.sprite = fillSprite;
            if (view.Border.sprite != borderSprite)
                view.Border.sprite = borderSprite;
            view.Fill.color = fillColor;
            view.Border.color = borderColor;
            view.Border.enabled = borderColor.a > 0;
            if (!view.Root.gameObject.activeSelf)
                view.Root.gameObject.SetActive(true);
        }

        PillView CreatePillView(Sprite fillSprite, Sprite borderSprite)
        {
            var rootGo = new GameObject("Pill", typeof(RectTransform), typeof(Image))
            {
                layer = gameObject.layer,
                hideFlags = HideFlags.DontSave
            };
            var root = (RectTransform)rootGo.transform;
            root.SetParent(layerRect, false);
            var fill = rootGo.GetComponent<Image>();
            fill.sprite = fillSprite;
            fill.type = Image.Type.Sliced;
            fill.pixelsPerUnitMultiplier = 1f;
            fill.raycastTarget = false;

            var borderGo = new GameObject("Border", typeof(RectTransform), typeof(Image))
            {
                layer = gameObject.layer,
                hideFlags = HideFlags.DontSave
            };
            var borderRt = (RectTransform)borderGo.transform;
            borderRt.SetParent(root, false);
            borderRt.anchorMin = Vector2.zero;
            borderRt.anchorMax = Vector2.one;
            borderRt.offsetMin = Vector2.zero;
            borderRt.offsetMax = Vector2.zero;
            var border = borderGo.GetComponent<Image>();
            border.sprite = borderSprite;
            border.type = Image.Type.Sliced;
            border.pixelsPerUnitMultiplier = 1f;
            border.raycastTarget = false;

            return new PillView { Root = root, Fill = fill, Border = border };
        }

        void OnDestroy()
        {
            var binding = owner;
            owner = null;
            if (binding != null && !binding.IsDisposed)
                binding.Dispose();
        }

        void LateUpdate()
        {
            if (!target)
            {
                var binding = owner;
                owner = null;
                if (binding != null && !binding.IsDisposed)
                    binding.Dispose();
                else
                    Destroy(gameObject);
                return;
            }
            if (InlineChrome.IsInsideCanvasRebuild) return;
            if (!target.gameObject.activeInHierarchy || !target.enabled)
            {
                if (activeCount > 0) HideAll();
                return;
            }
            if (activeCount > 0)
                SyncLayerTransform();
        }
    }
}
