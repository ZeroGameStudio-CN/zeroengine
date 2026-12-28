using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Playtest.Unity
{
    public enum UiHealthIssueSeverity
    {
        Warning = 0,
        Error = 1
    }

    [Serializable]
    public sealed class UiHealthIssue
    {
        public string Kind;
        public string Path;
        public string Detail;
        public UiHealthIssueSeverity Severity;
    }

    [Serializable]
    public sealed class UiHealthReport
    {
        public int CheckedTextCount;
        public int CheckedButtonCount;
        public int CheckedScrollRectCount;
        public List<UiHealthIssue> Issues = new();

        public bool HasErrors
        {
            get
            {
                for (int i = 0; i < Issues.Count; i++)
                {
                    if (Issues[i] != null && Issues[i].Severity == UiHealthIssueSeverity.Error)
                        return true;
                }
                return false;
            }
        }
    }

    public sealed class UiHealthProbeOptions
    {
        public bool CheckMissingGlyphs { get; set; } = true;
        public bool CheckTextOverflow { get; set; } = true;
        public bool CheckZeroSizeButtons { get; set; } = true;
        public bool CheckScrollRectClipping { get; set; } = true;
        public float MinInteractiveDimensionPx { get; set; } = 2f;
        public float OverflowTolerancePx { get; set; } = 2f;
        public Func<GameObject, bool> IgnorePredicate { get; set; }
    }

    /// <summary>
    /// Reusable UI health probe for packaged Playtest validation: detects missing TMP glyphs,
    /// unexpected text overflow, zero-size interactive buttons, and broken ScrollRect viewports.
    /// </summary>
    public static class PlaytestUiHealthProbe
    {
        public static UiHealthReport InspectHierarchy(GameObject root, UiHealthProbeOptions options = null)
        {
            var report = new UiHealthReport();
            if (root == null) return report;
            options ??= new UiHealthProbeOptions();

            InspectTexts(root.GetComponentsInChildren<TMP_Text>(includeInactive: false), report, options);
            InspectButtons(root.GetComponentsInChildren<Button>(includeInactive: false), report, options);
            InspectScrollRects(root.GetComponentsInChildren<ScrollRect>(includeInactive: false), report, options);
            return report;
        }

        public static UiHealthReport InspectActiveScene(UiHealthProbeOptions options = null)
        {
            var report = new UiHealthReport();
            options ??= new UiHealthProbeOptions();
            var canvases = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var seenTexts = new HashSet<TMP_Text>();
            var seenButtons = new HashSet<Button>();
            var seenScrolls = new HashSet<ScrollRect>();

            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas canvas = canvases[i];
                if (canvas == null || !canvas.isActiveAndEnabled) continue;

                var texts = canvas.GetComponentsInChildren<TMP_Text>(includeInactive: false);
                var filteredTexts = new List<TMP_Text>(texts.Length);
                for (int t = 0; t < texts.Length; t++)
                {
                    if (texts[t] != null && seenTexts.Add(texts[t]))
                        filteredTexts.Add(texts[t]);
                }
                InspectTexts(filteredTexts, report, options);

                var buttons = canvas.GetComponentsInChildren<Button>(includeInactive: false);
                var filteredButtons = new List<Button>(buttons.Length);
                for (int b = 0; b < buttons.Length; b++)
                {
                    if (buttons[b] != null && seenButtons.Add(buttons[b]))
                        filteredButtons.Add(buttons[b]);
                }
                InspectButtons(filteredButtons, report, options);

                var scrolls = canvas.GetComponentsInChildren<ScrollRect>(includeInactive: false);
                var filteredScrolls = new List<ScrollRect>(scrolls.Length);
                for (int s = 0; s < scrolls.Length; s++)
                {
                    if (scrolls[s] != null && seenScrolls.Add(scrolls[s]))
                        filteredScrolls.Add(scrolls[s]);
                }
                InspectScrollRects(filteredScrolls, report, options);
            }

            return report;
        }

        private static void InspectTexts(IReadOnlyList<TMP_Text> texts, UiHealthReport report, UiHealthProbeOptions options)
        {
            for (int i = 0; i < texts.Count; i++)
            {
                TMP_Text text = texts[i];
                if (text == null || !text.isActiveAndEnabled) continue;
                if (options.IgnorePredicate != null && options.IgnorePredicate(text.gameObject)) continue;
                if (!IsVisuallyOpaque(text.transform)) continue;

                report.CheckedTextCount++;
                string raw = text.text;
                if (string.IsNullOrEmpty(raw)) continue;

                string path = BuildHierarchyPath(text.transform);

                if (options.CheckMissingGlyphs)
                {
                    if (raw.IndexOf('\uFFFD') >= 0)
                    {
                        report.Issues.Add(new UiHealthIssue
                        {
                            Kind = "tmp_replacement_char",
                            Path = path,
                            Detail = "Text contains U+FFFD replacement character.",
                            Severity = UiHealthIssueSeverity.Error
                        });
                    }
                    else if (text.font != null)
                    {
                        string missing = FindMissingGlyphSample(text.font, raw);
                        if (!string.IsNullOrEmpty(missing))
                        {
                            report.Issues.Add(new UiHealthIssue
                            {
                                Kind = "tmp_missing_glyph",
                                Path = path,
                                Detail = $"Missing glyph(s) in font '{text.font.name}': {missing}",
                                Severity = UiHealthIssueSeverity.Error
                            });
                        }
                    }
                }

                if (options.CheckTextOverflow && text.overflowMode != TextOverflowModes.Overflow &&
                    text.overflowMode != TextOverflowModes.Ellipsis &&
                    text.overflowMode != TextOverflowModes.Truncate &&
                    text.overflowMode != TextOverflowModes.ScrollRect)
                {
                    text.ForceMeshUpdate(ignoreActiveState: false, forceTextReparsing: false);
                    Rect rect = text.rectTransform.rect;
                    if (rect.width > 1f && rect.height > 1f && text.isTextOverflowing)
                    {
                        report.Issues.Add(new UiHealthIssue
                        {
                            Kind = "tmp_text_overflow",
                            Path = path,
                            Detail = $"TMP text overflows rect ({rect.width:0.#}x{rect.height:0.#}), mode={text.overflowMode}.",
                            Severity = UiHealthIssueSeverity.Warning
                        });
                    }
                }
            }
        }

        private static void InspectButtons(IReadOnlyList<Button> buttons, UiHealthReport report, UiHealthProbeOptions options)
        {
            if (!options.CheckZeroSizeButtons) return;
            for (int i = 0; i < buttons.Count; i++)
            {
                Button btn = buttons[i];
                if (btn == null || !btn.isActiveAndEnabled || !btn.interactable) continue;
                if (options.IgnorePredicate != null && options.IgnorePredicate(btn.gameObject)) continue;
                if (!IsVisuallyOpaque(btn.transform)) continue;

                report.CheckedButtonCount++;
                var rt = btn.transform as RectTransform;
                if (rt == null) continue;
                Rect r = rt.rect;
                if (r.width < options.MinInteractiveDimensionPx || r.height < options.MinInteractiveDimensionPx)
                {
                    report.Issues.Add(new UiHealthIssue
                    {
                        Kind = "button_zero_size",
                        Path = BuildHierarchyPath(btn.transform),
                        Detail = $"Interactable button has degenerate rect ({r.width:0.##}x{r.height:0.##}).",
                        Severity = UiHealthIssueSeverity.Error
                    });
                }
            }
        }

        private static void InspectScrollRects(IReadOnlyList<ScrollRect> scrolls, UiHealthReport report, UiHealthProbeOptions options)
        {
            if (!options.CheckScrollRectClipping) return;
            for (int i = 0; i < scrolls.Count; i++)
            {
                ScrollRect scroll = scrolls[i];
                if (scroll == null || !scroll.isActiveAndEnabled) continue;
                if (options.IgnorePredicate != null && options.IgnorePredicate(scroll.gameObject)) continue;
                if (!IsVisuallyOpaque(scroll.transform)) continue;

                report.CheckedScrollRectCount++;
                if (scroll.content == null)
                {
                    report.Issues.Add(new UiHealthIssue
                    {
                        Kind = "scrollrect_missing_content",
                        Path = BuildHierarchyPath(scroll.transform),
                        Detail = "Active ScrollRect has null content RectTransform.",
                        Severity = UiHealthIssueSeverity.Error
                    });
                    continue;
                }

                RectTransform vp = scroll.viewport != null ? scroll.viewport : scroll.transform as RectTransform;
                if (vp != null && (vp.rect.width < 1f || vp.rect.height < 1f))
                {
                    report.Issues.Add(new UiHealthIssue
                    {
                        Kind = "scrollrect_zero_viewport",
                        Path = BuildHierarchyPath(scroll.transform),
                        Detail = $"Active ScrollRect viewport has degenerate rect ({vp.rect.width:0.##}x{vp.rect.height:0.##}).",
                        Severity = UiHealthIssueSeverity.Warning
                    });
                }
            }
        }

        private static bool IsVisuallyOpaque(Transform transform)
        {
            Transform cur = transform;
            while (cur != null)
            {
                if (cur.TryGetComponent<CanvasGroup>(out var cg) && cg.alpha <= 0.01f)
                    return false;
                cur = cur.parent;
            }
            return true;
        }

        private static string FindMissingGlyphSample(TMP_FontAsset font, string rawText)
        {
            bool inRichTag = false;
            var missing = new List<string>(4);
            var seen = new HashSet<char>();
            for (int i = 0; i < rawText.Length; i++)
            {
                char ch = rawText[i];
                if (ch == '<') { inRichTag = true; continue; }
                if (inRichTag)
                {
                    if (ch == '>') inRichTag = false;
                    continue;
                }
                if (char.IsWhiteSpace(ch) || char.IsControl(ch) || char.IsSurrogate(ch))
                    continue;
                if (!seen.Add(ch)) continue;
                if (!font.HasCharacter(ch, searchFallbacks: true, tryAddCharacter: true))
                {
                    missing.Add($"'{ch}'(U+{(int)ch:X4})");
                    if (missing.Count >= 4) break;
                }
            }
            return missing.Count == 0 ? null : string.Join(", ", missing);
        }

        private static string BuildHierarchyPath(Transform transform)
        {
            var segments = new Stack<string>();
            Transform cur = transform;
            while (cur != null)
            {
                segments.Push(cur.name);
                cur = cur.parent;
            }
            var sb = new StringBuilder();
            bool first = true;
            foreach (string seg in segments)
            {
                if (!first) sb.Append('/');
                first = false;
                sb.Append(seg);
            }
            return sb.ToString();
        }
    }
}
