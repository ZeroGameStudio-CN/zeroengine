using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace ZeroEngine.Feedback
{
    internal enum FeedbackIconId
    {
        Bug,
        Camera,
        Image,
        Close,
        Check,
        Warning,
        Clock,
        Copy,
        Retry,
        Send,
        History,
        Plus
    }

    /// <summary>
    /// Runtime procedural anti-aliased 9-slice shapes and crisp stroked icons.
    /// Zero external sprite assets required so ZeroEngine.Feedback renders
    /// consistently in every Unity project without maintenance or missing references.
    /// </summary>
    internal static class FeedbackVisualResources
    {
        private static readonly List<UnityEngine.Object> OwnedAssets = new();
        private static readonly Dictionary<FeedbackIconId, Sprite> IconCache = new();
        private static Sprite _roundedFill16;
        private static Sprite _roundedBorder16;
        private static Sprite _roundedFill10;
        private static Sprite _roundedBorder10;
        private static Sprite _roundedFill4;
        private static Sprite _roundedBorder4;
        private static Sprite _roundedPillFill;
        private static Sprite _roundedPillBorder;
        private static Sprite _circleDot;
        private static Sprite _dropShadow;
        private static Sprite _accentGradient;
        private static readonly Dictionary<string, TMP_FontAsset> OsFallbackCache = new(StringComparer.Ordinal);
        private static readonly HashSet<string> OsFallbackAttempted = new(StringComparer.Ordinal);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            ReleaseAll();
        }

        internal static void ReleaseAll()
        {
            for (int i = OwnedAssets.Count - 1; i >= 0; i--)
            {
                UnityEngine.Object asset = OwnedAssets[i];
                if (asset == null)
                    continue;
                if (asset is TMP_FontAsset ownedFont)
                    DestroyFontAssetComplete(ownedFont);
                else
                    UnityEngine.Object.DestroyImmediate(asset);
            }
            OwnedAssets.Clear();
            IconCache.Clear();
            _roundedFill16 = null;
            _roundedBorder16 = null;
            _roundedFill10 = null;
            _roundedBorder10 = null;
            _roundedFill4 = null;
            _roundedBorder4 = null;
            _roundedPillFill = null;
            _roundedPillBorder = null;
            _circleDot = null;
            _dropShadow = null;
            _accentGradient = null;
            OsFallbackCache.Clear();
            OsFallbackAttempted.Clear();
        }

        internal static Sprite RoundedFill16 => _roundedFill16 != null ? _roundedFill16 : (_roundedFill16 = CreateRoundedRectSprite(64, 16f, 0f));
        internal static Sprite RoundedBorder16 => _roundedBorder16 != null ? _roundedBorder16 : (_roundedBorder16 = CreateRoundedRectSprite(64, 16f, 1.6f));
        internal static Sprite RoundedFill10 => _roundedFill10 != null ? _roundedFill10 : (_roundedFill10 = CreateRoundedRectSprite(48, 10f, 0f));
        internal static Sprite RoundedBorder10 => _roundedBorder10 != null ? _roundedBorder10 : (_roundedBorder10 = CreateRoundedRectSprite(48, 10f, 1.5f));
        internal static Sprite RoundedFill4 => _roundedFill4 != null ? _roundedFill4 : (_roundedFill4 = CreateRoundedRectSprite(32, 4f, 0f));
        internal static Sprite RoundedBorder4 => _roundedBorder4 != null ? _roundedBorder4 : (_roundedBorder4 = CreateRoundedRectSprite(32, 4f, 1.2f));
        internal static Sprite RoundedPillFill => _roundedPillFill != null ? _roundedPillFill : (_roundedPillFill = CreateRoundedRectSprite(48, 23f, 0f));
        internal static Sprite RoundedPillBorder => _roundedPillBorder != null ? _roundedPillBorder : (_roundedPillBorder = CreateRoundedRectSprite(48, 23f, 1.5f));
        internal static Sprite CircleDot => _circleDot != null ? _circleDot : (_circleDot = CreateCircleSprite(24));
        internal static Sprite DropShadow => _dropShadow != null ? _dropShadow : (_dropShadow = CreateDropShadowSprite(96, 22f));
        internal static Sprite AccentGradient => _accentGradient != null ? _accentGradient : (_accentGradient = CreateHorizontalGradientSprite(64));

        internal static Sprite GetIcon(FeedbackIconId icon)
        {
            if (IconCache.TryGetValue(icon, out Sprite cached) && cached != null)
                return cached;
            Sprite created = CreateIconSprite(icon);
            IconCache[icon] = created;
            return created;
        }

        internal static void ApplyButtonColors(Button button, Color baseColor, bool isPrimary = false)
        {
            if (button == null)
                return;
            ColorBlock colors = CreateButtonColors(baseColor, isPrimary);
            button.colors = colors;
            if (button.targetGraphic != null)
            {
                Color target = button.interactable ? colors.normalColor : colors.disabledColor;
                button.targetGraphic.CrossFadeColor(target, 0f, ignoreTimeScale: true, useAlpha: true);
            }
        }

        internal static ColorBlock CreateButtonColors(Color baseColor, bool isPrimary = false)
        {
            float lum = baseColor.r * 0.299f + baseColor.g * 0.587f + baseColor.b * 0.114f;
            bool isLightBase = lum > 0.65f;
            Color hover = isLightBase
                ? Color.Lerp(baseColor, Color.black, 0.10f)
                : Color.Lerp(baseColor, Color.white, isPrimary ? 0.12f : 0.08f);
            Color pressed = isLightBase
                ? Color.Lerp(baseColor, Color.black, 0.18f)
                : Color.Lerp(baseColor, Color.black, 0.14f);
            Color selected = isLightBase
                ? Color.Lerp(baseColor, Color.black, 0.08f)
                : Color.Lerp(baseColor, Color.white, 0.10f);
            Color disabled = new Color(baseColor.r, baseColor.g, baseColor.b, baseColor.a * 0.36f);
            return new ColorBlock
            {
                normalColor = baseColor,
                highlightedColor = hover,
                pressedColor = pressed,
                selectedColor = selected,
                disabledColor = disabled,
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
        }

        internal static TMP_FontAsset ResolveFont(FeedbackUiTheme theme, string languageCode)
        {
            if (theme != null && theme.Font != null)
                return theme.Font;

            TMP_FontAsset baseFont = TryGetDefaultTmpFont();
            char probe = GetProbeCharacter(languageCode);
            if (probe == '\0')
                return baseFont != null ? baseFont : GetOrCreateOsCjkFallbackFont(languageCode, 'A');

            if (baseFont != null)
            {
                if (baseFont.HasCharacter(probe, searchFallbacks: false, tryAddCharacter: true))
                    return baseFont;

                // Prefer a direct fallback font that covers both the target script and ASCII so empty
                // TMP_InputField carets (\u200B) share identical ascender metrics with localized text.
                TMP_FontAsset unifiedFallback = FindUnifiedFallbackFont(baseFont, probe);
                if (unifiedFallback != null)
                    return unifiedFallback;

                if (baseFont.HasCharacter(probe, searchFallbacks: true, tryAddCharacter: true))
                    return baseFont;
            }

            TMP_FontAsset fallback = GetOrCreateOsCjkFallbackFont(languageCode, probe);
            return fallback != null ? fallback : baseFont;
        }

        private static TMP_FontAsset FindUnifiedFallbackFont(TMP_FontAsset baseFont, char probe)
        {
            if (baseFont == null || baseFont.fallbackFontAssetTable == null)
                return null;

            for (int i = 0; i < baseFont.fallbackFontAssetTable.Count; i++)
            {
                TMP_FontAsset candidate = baseFont.fallbackFontAssetTable[i];
                if (candidate == null)
                    continue;
                if (candidate.HasCharacter(probe, searchFallbacks: false, tryAddCharacter: true) &&
                    candidate.HasCharacter('A', searchFallbacks: false, tryAddCharacter: true))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static TMP_FontAsset TryGetDefaultTmpFont()
        {
            try
            {
                return TMP_Settings.instance != null ? TMP_Settings.defaultFontAsset : null;
            }
            catch
            {
                return null;
            }
        }

        private static char GetProbeCharacter(string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
            {
                return Application.systemLanguage switch
                {
                    SystemLanguage.Chinese or SystemLanguage.ChineseSimplified or SystemLanguage.ChineseTraditional => '反',
                    SystemLanguage.Japanese => '報',
                    SystemLanguage.Korean => '제',
                    SystemLanguage.Russian => 'О',
                    _ => '\0'
                };
            }

            string code = languageCode.Trim().ToLowerInvariant();
            if (code.StartsWith("zh", StringComparison.Ordinal)) return '反';
            if (code.StartsWith("ja", StringComparison.Ordinal)) return '報';
            if (code.StartsWith("ko", StringComparison.Ordinal)) return '제';
            if (code.StartsWith("ru", StringComparison.Ordinal)) return 'О';
            return '\0';
        }

        internal static string GetLocaleCacheKey(string languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
            {
                return Application.systemLanguage switch
                {
                    SystemLanguage.Chinese or SystemLanguage.ChineseSimplified or SystemLanguage.ChineseTraditional => "zh",
                    SystemLanguage.Japanese => "ja",
                    SystemLanguage.Korean => "ko",
                    SystemLanguage.Russian => "ru",
                    _ => "default"
                };
            }

            string code = languageCode.Trim().ToLowerInvariant();
            if (code.StartsWith("zh", StringComparison.Ordinal)) return "zh";
            if (code.StartsWith("ja", StringComparison.Ordinal)) return "ja";
            if (code.StartsWith("ko", StringComparison.Ordinal)) return "ko";
            if (code.StartsWith("ru", StringComparison.Ordinal)) return "ru";
            return "default";
        }

        private static TMP_FontAsset GetOrCreateOsCjkFallbackFont(string languageCode, char probeChar)
        {
            string cacheKey = GetLocaleCacheKey(languageCode);
            if (OsFallbackCache.TryGetValue(cacheKey, out TMP_FontAsset cached) && cached != null)
            {
                if (probeChar == '\0' || cached.HasCharacter(probeChar, searchFallbacks: false, tryAddCharacter: true))
                    return cached;
            }
            if (!OsFallbackAttempted.Add(cacheKey))
                return null;

            // Strategy 1: direct OS font file path (true dynamic SDFAA atlas on Unity 6).
            try
            {
                foreach (string fontPath in FindPreferredOsFontPaths(cacheKey))
                {
                    TMP_FontAsset sdfFont = null;
                    try
                    {
                        sdfFont = TMP_FontAsset.CreateFontAsset(
                            fontPath,
                            faceIndex: 0,
                            samplingPointSize: 48,
                            atlasPadding: 4,
                            renderMode: GlyphRenderMode.SDFAA,
                            atlasWidth: 1024,
                            atlasHeight: 1024);

                        if (sdfFont != null &&
                            (probeChar == '\0' || sdfFont.HasCharacter(probeChar, searchFallbacks: false, tryAddCharacter: true)))
                        {
                            MarkOwnedFontHideFlags(sdfFont);
                            OwnedAssets.Add(sdfFont);
                            OsFallbackCache[cacheKey] = sdfFont;
                            return sdfFont;
                        }
                    }
                    catch
                    {
                        // Try next candidate path.
                    }

                    if (sdfFont != null)
                        DestroyFontAssetComplete(sdfFont);
                }
            }
            catch
            {
                // Fall through cleanly to OS installed font names below.
            }

            // Strategy 2: fallback for sandboxed/mobile platforms where OS font paths are restricted.
            try
            {
                string[] preferredNames = cacheKey switch
                {
                    "ja" => new[] { "Yu Gothic UI", "Yu Gothic", "Meiryo", "Hiragino Sans", "Noto Sans CJK JP", "Microsoft YaHei UI", "Arial Unicode MS" },
                    "ko" => new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Microsoft YaHei UI", "Arial Unicode MS" },
                    "ru" => new[] { "Segoe UI", "Arial", "Helvetica Neue", "Noto Sans", "Microsoft YaHei UI", "Arial Unicode MS" },
                    "default" => new[] { "Segoe UI", "Arial", "Helvetica Neue", "San Francisco", "Roboto", "Noto Sans", "Microsoft YaHei UI" },
                    _ => new[] { "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Hiragino Sans GB", "Noto Sans CJK SC", "Noto Sans SC", "SimHei", "Arial Unicode MS" }
                };
                string[] installed = Font.GetOSInstalledFontNames();
                if (installed == null || installed.Length == 0)
                    return null;

                for (int i = 0; i < preferredNames.Length; i++)
                {
                    string match = null;
                    for (int j = 0; j < installed.Length; j++)
                    {
                        if (string.Equals(installed[j], preferredNames[i], StringComparison.OrdinalIgnoreCase))
                        {
                            match = installed[j];
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(match))
                        continue;

                    Font osFont = Font.CreateDynamicFontFromOSFont(match, 32);
                    if (osFont == null)
                        continue;
                    osFont.hideFlags = HideFlags.HideAndDontSave;

                    TMP_FontAsset tmpFont = TMP_FontAsset.CreateFontAsset(osFont);
                    if (tmpFont != null &&
                        (probeChar == '\0' || tmpFont.HasCharacter(probeChar, searchFallbacks: false, tryAddCharacter: true)))
                    {
                        MarkOwnedFontHideFlags(tmpFont);
                        OwnedAssets.Add(osFont);
                        OwnedAssets.Add(tmpFont);
                        OsFallbackCache[cacheKey] = tmpFont;
                        return tmpFont;
                    }

                    if (tmpFont != null)
                        DestroyFontAssetComplete(tmpFont);
                    DestroyAsset(osFont);
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static IEnumerable<string> FindPreferredOsFontPaths(string cacheKey)
        {
            string[] paths = Font.GetPathsToOSFonts();
            if (paths == null || paths.Length == 0)
                yield break;

            string[] preferredFiles = cacheKey switch
            {
                "ja" => new[]
                {
                    "YuGothR.ttc", "meiryo.ttc", "Hiragino Sans GB.ttc", "NotoSansCJK-Regular.ttc",
                    "msyh.ttc", "PingFang.ttc", "arialuni.ttf"
                },
                "ko" => new[]
                {
                    "malgun.ttf", "AppleSDGothicNeo.ttc", "NotoSansCJK-Regular.ttc",
                    "msyh.ttc", "PingFang.ttc", "arialuni.ttf"
                },
                _ => new[]
                {
                    "msyh.ttc", "msyhl.ttc", "msyhbd.ttc", "PingFang.ttc", "PingFangSC-Regular.otf",
                    "Hiragino Sans GB.ttc", "NotoSansCJK-Regular.ttc", "NotoSansSC-Regular.otf",
                    "NotoSansCJKsc-Regular.otf", "SourceHanSansSC-Regular.otf", "simhei.ttf",
                    "malgun.ttf", "YuGothR.ttc", "meiryo.ttc", "arialuni.ttf"
                }
            };

            for (int i = 0; i < preferredFiles.Length; i++)
            {
                string target = preferredFiles[i];
                for (int j = 0; j < paths.Length; j++)
                {
                    string p = paths[j];
                    if (!string.IsNullOrEmpty(p) &&
                        string.Equals(Path.GetFileName(p), target, StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(p))
                    {
                        yield return p;
                    }
                }
            }
        }

        private static void MarkOwnedFontHideFlags(TMP_FontAsset font)
        {
            if (font == null)
                return;
            font.hideFlags = HideFlags.HideAndDontSave;
            if (font.material != null)
                font.material.hideFlags = HideFlags.HideAndDontSave;
            if (font.atlasTextures != null)
            {
                for (int i = 0; i < font.atlasTextures.Length; i++)
                {
                    if (font.atlasTextures[i] != null)
                        font.atlasTextures[i].hideFlags = HideFlags.HideAndDontSave;
                }
            }
        }

        private static void DestroyFontAssetComplete(TMP_FontAsset font)
        {
            if (font == null)
                return;

            Material mat = font.material;
            Texture2D[] atlases = font.atlasTextures;
            DestroyAsset(font);

            if (mat != null)
                DestroyAsset(mat);
            if (atlases != null)
            {
                for (int i = 0; i < atlases.Length; i++)
                {
                    if (atlases[i] != null)
                        DestroyAsset(atlases[i]);
                }
            }
        }

        private static void DestroyAsset(UnityEngine.Object asset)
        {
            if (asset == null)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(asset);
            else
                UnityEngine.Object.DestroyImmediate(asset);
        }

        internal static Color GetContrastTextColor(Color background)
        {
            float luminance = background.r * 0.299f + background.g * 0.587f + background.b * 0.114f;
            return luminance > 0.58f
                ? new Color(0.08f, 0.10f, 0.14f, 1f)
                : new Color(0.98f, 0.99f, 1f, 1f);
        }

        private static Sprite CreateRoundedRectSprite(int size, float radius, float borderThickness)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = borderThickness > 0f ? $"ZE_RoundedBorder_{radius}" : $"ZE_RoundedFill_{radius}"
            };

            float half = size * 0.5f;
            float innerHalf = half - radius - 1f;
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float py = y + 0.5f - half;
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - half;
                    float dist = SdRoundedBox(px, py, innerHalf, innerHalf, radius);
                    float alpha;
                    if (borderThickness <= 0f)
                    {
                        alpha = Mathf.Clamp01(0.5f - dist);
                    }
                    else
                    {
                        float outer = Mathf.Clamp01(0.5f - dist);
                        float inner = Mathf.Clamp01(0.5f - (dist + borderThickness));
                        alpha = Mathf.Clamp01(outer - inner);
                    }
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            OwnedAssets.Add(tex);

            float border = Mathf.Min(size * 0.48f, radius + 2f);
            Sprite sprite = Sprite.Create(
                tex,
                new Rect(0, 0, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(border, border, border, border));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            OwnedAssets.Add(sprite);
            return sprite;
        }

        private static Sprite CreateCircleSprite(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "ZE_CircleDot"
            };
            float half = size * 0.5f;
            float radius = half - 1.5f;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float dy = y + 0.5f - half;
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float alpha = Mathf.Clamp01(0.5f - dist);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            OwnedAssets.Add(tex);

            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            OwnedAssets.Add(sprite);
            return sprite;
        }

        private static Sprite CreateDropShadowSprite(int size, float spread)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "ZE_DropShadow"
            };

            float half = size * 0.5f;
            float boxHalf = half - spread;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float py = y + 0.5f - half;
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - half;
                    float dist = SdRoundedBox(px, py, boxHalf - 10f, boxHalf - 10f, 10f);
                    float alpha;
                    if (dist <= 0f)
                    {
                        // Hollow interior so drop shadow never dims light or translucent panels.
                        alpha = 0f;
                    }
                    else
                    {
                        float t = Mathf.Clamp01(1f - dist / spread);
                        alpha = t * t * 0.48f;
                    }
                    pixels[y * size + x] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            OwnedAssets.Add(tex);

            float b = spread + 10f;
            Sprite sprite = Sprite.Create(
                tex,
                new Rect(0, 0, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(b, b, b, b));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            OwnedAssets.Add(sprite);
            return sprite;
        }

        private static Sprite CreateHorizontalGradientSprite(int width)
        {
            var tex = new Texture2D(width, 4, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "ZE_AccentStrip"
            };

            var pixels = new Color32[width * 4];
            for (int x = 0; x < width; x++)
            {
                float u = x / (float)(width - 1);
                float bell = Mathf.Sin(u * Mathf.PI);
                byte a = (byte)Mathf.RoundToInt(Mathf.Lerp(0.18f, 1f, bell) * 255f);
                var c = new Color32(255, 255, 255, a);
                for (int y = 0; y < 4; y++)
                    pixels[y * width + x] = c;
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            OwnedAssets.Add(tex);

            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, width, 4), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            OwnedAssets.Add(sprite);
            return sprite;
        }

        private static Sprite CreateIconSprite(FeedbackIconId icon)
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "ZE_Icon_" + icon
            };

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                // Normalized [-1, 1] space with +Y up
                float ny = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2f - 1f;
                    float d = EvalIconSdf(icon, nx, ny);
                    float alpha = Mathf.Clamp01(0.5f - d * (size * 0.5f));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            OwnedAssets.Add(tex);

            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            OwnedAssets.Add(sprite);
            return sprite;
        }

        private static float EvalIconSdf(FeedbackIconId icon, float x, float y)
        {
            const float stroke = 0.098f;
            switch (icon)
            {
                case FeedbackIconId.Close:
                    return Mathf.Min(
                        SdSegment(x, y, -0.46f, -0.46f, 0.46f, 0.46f) - stroke,
                        SdSegment(x, y, -0.46f, 0.46f, 0.46f, -0.46f) - stroke);

                case FeedbackIconId.Plus:
                    return Mathf.Min(
                        SdSegment(x, y, -0.48f, 0f, 0.48f, 0f) - stroke * 0.78f,
                        SdSegment(x, y, 0f, -0.48f, 0f, 0.48f) - stroke * 0.78f);

                case FeedbackIconId.Check:
                    return Mathf.Min(
                        SdSegment(x, y, -0.52f, -0.02f, -0.14f, -0.40f) - stroke,
                        SdSegment(x, y, -0.14f, -0.40f, 0.54f, 0.36f) - stroke);

                case FeedbackIconId.Camera:
                {
                    float body = Mathf.Abs(SdRoundedBox(x, y + 0.08f, 0.54f, 0.34f, 0.14f)) - stroke * 0.9f;
                    float topCap = Mathf.Abs(SdRoundedBox(x, y - 0.38f, 0.22f, 0.10f, 0.05f)) - stroke * 0.8f;
                    float lens = Mathf.Abs(Mathf.Sqrt(x * x + (y + 0.08f) * (y + 0.08f)) - 0.21f) - stroke * 0.85f;
                    return Mathf.Min(Mathf.Min(body, topCap), lens);
                }

                case FeedbackIconId.Image:
                {
                    float frame = Mathf.Abs(SdRoundedBox(x, y, 0.52f, 0.42f, 0.12f)) - stroke * 0.9f;
                    float sun = Mathf.Sqrt((x + 0.24f) * (x + 0.24f) + (y - 0.16f) * (y - 0.16f)) - 0.11f;
                    float m1 = SdSegment(x, y, -0.42f, -0.32f, -0.05f, 0.06f) - stroke * 0.85f;
                    float m2 = SdSegment(x, y, -0.05f, 0.06f, 0.18f, -0.16f) - stroke * 0.85f;
                    float m3 = SdSegment(x, y, 0.12f, -0.10f, 0.30f, 0.10f) - stroke * 0.85f;
                    float m4 = SdSegment(x, y, 0.30f, 0.10f, 0.50f, -0.30f) - stroke * 0.85f;
                    return Mathf.Min(Mathf.Min(frame, sun), Mathf.Min(Mathf.Min(m1, m2), Mathf.Min(m3, m4)));
                }

                case FeedbackIconId.Send:
                {
                    float a = SdSegment(x, y, -0.54f, 0.42f, 0.58f, 0.0f) - stroke * 0.85f;
                    float b = SdSegment(x, y, 0.58f, 0.0f, -0.54f, -0.42f) - stroke * 0.85f;
                    float c = SdSegment(x, y, -0.54f, 0.42f, -0.30f, 0.0f) - stroke * 0.85f;
                    float d = SdSegment(x, y, -0.54f, -0.42f, -0.30f, 0.0f) - stroke * 0.85f;
                    float e = SdSegment(x, y, -0.30f, 0.0f, 0.36f, 0.0f) - stroke * 0.78f;
                    return Mathf.Min(Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d)), e);
                }

                case FeedbackIconId.Copy:
                {
                    float front = Mathf.Abs(SdRoundedBox(x - 0.12f, y + 0.12f, 0.34f, 0.40f, 0.09f)) - stroke * 0.85f;
                    float backTop = SdSegment(x, y, -0.46f, 0.52f, 0.22f, 0.52f) - stroke * 0.85f;
                    float backLeft = SdSegment(x, y, -0.46f, 0.52f, -0.46f, -0.26f) - stroke * 0.85f;
                    return Mathf.Min(front, Mathf.Min(backTop, backLeft));
                }

                case FeedbackIconId.Retry:
                {
                    float r = Mathf.Sqrt(x * x + y * y);
                    float angle = Mathf.Atan2(y, x);
                    float arc = (angle > -0.45f && angle < 0.75f) ? 1f : Mathf.Abs(r - 0.48f) - stroke * 0.9f;
                    float arrow1 = SdSegment(x, y, 0.34f, 0.36f, 0.56f, 0.24f) - stroke * 0.85f;
                    float arrow2 = SdSegment(x, y, 0.34f, 0.36f, 0.24f, 0.60f) - stroke * 0.85f;
                    return Mathf.Min(arc, Mathf.Min(arrow1, arrow2));
                }

                case FeedbackIconId.Clock:
                {
                    float ring = Mathf.Abs(Mathf.Sqrt(x * x + y * y) - 0.54f) - stroke * 0.88f;
                    float hand1 = SdSegment(x, y, 0f, 0f, 0f, 0.30f) - stroke * 0.85f;
                    float hand2 = SdSegment(x, y, 0f, 0f, 0.24f, -0.14f) - stroke * 0.85f;
                    return Mathf.Min(ring, Mathf.Min(hand1, hand2));
                }

                case FeedbackIconId.Warning:
                {
                    float s1 = SdSegment(x, y, 0f, 0.56f, -0.58f, -0.46f) - stroke * 0.85f;
                    float s2 = SdSegment(x, y, 0f, 0.56f, 0.58f, -0.46f) - stroke * 0.85f;
                    float s3 = SdSegment(x, y, -0.58f, -0.46f, 0.58f, -0.46f) - stroke * 0.85f;
                    float stem = SdSegment(x, y, 0f, 0.20f, 0f, -0.12f) - stroke * 0.85f;
                    float dot = Mathf.Sqrt(x * x + (y + 0.30f) * (y + 0.30f)) - 0.085f;
                    return Mathf.Min(Mathf.Min(Mathf.Min(s1, s2), s3), Mathf.Min(stem, dot));
                }

                case FeedbackIconId.History:
                {
                    float l1 = SdSegment(x, y, -0.44f, 0.34f, 0.48f, 0.34f) - stroke * 0.85f;
                    float l2 = SdSegment(x, y, -0.44f, 0.0f, 0.48f, 0.0f) - stroke * 0.85f;
                    float l3 = SdSegment(x, y, -0.44f, -0.34f, 0.24f, -0.34f) - stroke * 0.85f;
                    return Mathf.Min(l1, Mathf.Min(l2, l3));
                }

                case FeedbackIconId.Bug:
                default:
                {
                    // Clean stylized bug/diagnostics beetle icon
                    float body = Mathf.Abs(SdRoundedBox(x, y + 0.06f, 0.22f, 0.34f, 0.20f)) - stroke * 0.85f;
                    float head = Mathf.Abs(Mathf.Sqrt(x * x + (y - 0.34f) * (y - 0.34f)) - 0.16f) - stroke * 0.8f;
                    float spine = SdSegment(x, y, 0f, 0.16f, 0f, -0.42f) - stroke * 0.68f;
                    float ax = Mathf.Abs(x);
                    float ant = SdSegment(ax, y, 0.08f, 0.46f, 0.26f, 0.64f) - stroke * 0.72f;
                    float leg1 = SdSegment(ax, y, 0.30f, 0.16f, 0.56f, 0.28f) - stroke * 0.72f;
                    float leg2 = SdSegment(ax, y, 0.32f, -0.06f, 0.60f, -0.06f) - stroke * 0.72f;
                    float leg3 = SdSegment(ax, y, 0.30f, -0.28f, 0.56f, -0.42f) - stroke * 0.72f;
                    return Mathf.Min(
                        Mathf.Min(Mathf.Min(body, head), spine),
                        Mathf.Min(Mathf.Min(ant, leg1), Mathf.Min(leg2, leg3)));
                }
            }
        }

        private static float SdRoundedBox(float px, float py, float bx, float by, float r)
        {
            float qx = Mathf.Abs(px) - bx;
            float qy = Mathf.Abs(py) - by;
            float outLen = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
            float inDist = Mathf.Min(Mathf.Max(qx, qy), 0f);
            return outLen + inDist - r;
        }

        private static float SdSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float pax = px - ax;
            float pay = py - ay;
            float bax = bx - ax;
            float bay = by - ay;
            float denom = bax * bax + bay * bay;
            float h = denom > 1e-6f ? Mathf.Clamp01((pax * bax + pay * bay) / denom) : 0f;
            float dx = pax - bax * h;
            float dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}
