using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZGS.DataToolkit.Editor
{
    public sealed partial class DataToolkitWindow
    {
        private void DrawBodyLayout(Rect bodyRect)
        {
            var contentWidth = ResolveBodyContentWidth(bodyRect.width);
            if (contentWidth <= bodyRect.width)
            {
                DrawThreeColumnBodyLayout(bodyRect);
                return;
            }

            var contentRect = new Rect(0f, 0f, contentWidth, bodyRect.height);
            bodyHorizontalScroll = GUI.BeginScrollView(
                bodyRect,
                bodyHorizontalScroll,
                contentRect,
                false,
                false);
            try
            {
                DrawThreeColumnBodyLayout(contentRect);
            }
            finally
            {
                GUI.EndScrollView();
            }
        }

        private static float ResolveBodyContentWidth(float bodyWidth)
        {
            return Mathf.Max(bodyWidth, ThreeColumnMinContentWidth);
        }

        private void DrawThreeColumnBodyLayout(Rect bodyRect)
        {
            var layoutRects = CalculateBodyLayoutRects(bodyRect);

            DrawTypeColumn(layoutRects.TypeColumn);
            DrawColumnResizeHandle(
                layoutRects.TypeSplitter,
                ref typeColumnWidth,
                context.Settings.PrefKey("TypeColumnWidth"),
                bodyRect.width - assetColumnWidth - SplitterWidth * 2f - MinInspectorWidth);
            DrawAssetColumn(layoutRects.AssetColumn);
            DrawColumnResizeHandle(
                layoutRects.AssetSplitter,
                ref assetColumnWidth,
                context.Settings.PrefKey("AssetColumnWidth"),
                bodyRect.width - typeColumnWidth - SplitterWidth * 2f - MinInspectorWidth);
            DrawSelectedAssetInspector(layoutRects.InspectorColumn);
        }

        private BodyLayoutRects CalculateBodyLayoutRects(Rect bodyRect)
        {
            var maxTypeWidth = Mathf.Max(MinColumnWidth, bodyRect.width - assetColumnWidth - SplitterWidth * 2f - MinInspectorWidth);
            var resolvedTypeWidth = Mathf.Clamp(typeColumnWidth, MinColumnWidth, Mathf.Min(MaxColumnWidth, maxTypeWidth));
            var maxAssetWidth = Mathf.Max(MinColumnWidth, bodyRect.width - resolvedTypeWidth - SplitterWidth * 2f - MinInspectorWidth);
            var resolvedAssetWidth = Mathf.Clamp(assetColumnWidth, MinColumnWidth, Mathf.Min(MaxColumnWidth, maxAssetWidth));
            var inspectorWidth = Mathf.Max(0f, bodyRect.width - resolvedTypeWidth - resolvedAssetWidth - SplitterWidth * 2f);

            var typeColumn = new Rect(bodyRect.x, bodyRect.y, resolvedTypeWidth, bodyRect.height);
            var typeSplitter = new Rect(typeColumn.xMax, bodyRect.y, SplitterWidth, bodyRect.height);
            var assetColumn = new Rect(typeSplitter.xMax, bodyRect.y, resolvedAssetWidth, bodyRect.height);
            var assetSplitter = new Rect(assetColumn.xMax, bodyRect.y, SplitterWidth, bodyRect.height);
            var inspectorColumn = new Rect(assetSplitter.xMax, bodyRect.y, inspectorWidth, bodyRect.height);

            return new BodyLayoutRects(typeColumn, typeSplitter, assetColumn, assetSplitter, inspectorColumn);
        }

        private void DrawTypeColumn(Rect rect)
        {
            GUILayout.BeginArea(rect);
            try
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                {
                    EditorGUILayout.LabelField(context.Settings.UiText.DataTypes, EditorStyles.boldLabel);
                    string nextTypeSearch = EditorGUILayout.TextField(typeSearch, GUI.skin.FindStyle("ToolbarSearchTextField") ?? EditorStyles.toolbarSearchField);
                    if (!string.Equals(nextTypeSearch, typeSearch, StringComparison.Ordinal))
                    {
                        typeSearch = nextTypeSearch;
                        session?.SetTypeSearch(nextTypeSearch);
                    }

                    typeColumnScroll = EditorGUILayout.BeginScrollView(typeColumnScroll);
                    try
                    {
                        foreach (var type in typesToDisplay.Where(IsTypeVisible))
                        {
                            if (DrawSelectableRow(type.Name, GetAssetCountLabel(type), type == selectedType))
                            {
                                SelectType(type);
                            }
                        }
                    }
                    finally
                    {
                        EditorGUILayout.EndScrollView();
                    }
                }
            }
            finally
            {
                GUILayout.EndArea();
            }
        }

        private void DrawAssetColumn(Rect rect)
        {
            GUILayout.BeginArea(rect);
            try
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                {
                    EditorGUILayout.LabelField(selectedType == null ? context.Settings.UiText.Assets : selectedType.Name, EditorStyles.boldLabel);
                    string nextAssetSearch = EditorGUILayout.TextField(assetSearch, GUI.skin.FindStyle("ToolbarSearchTextField") ?? EditorStyles.toolbarSearchField);
                    if (!string.Equals(nextAssetSearch, assetSearch, StringComparison.Ordinal))
                    {
                        assetSearch = nextAssetSearch;
                        session?.SetAssetSearch(nextAssetSearch);
                    }

                    assetColumnScroll = EditorGUILayout.BeginScrollView(assetColumnScroll);
                    try
                    {
                        foreach (var assetPath in AssetDiscoveryService.GetAssetPathsForType(selectedType, context.Settings).Where(IsAssetVisible))
                        {
                            if (DrawSelectableRow(Path.GetFileNameWithoutExtension(assetPath), null, assetPath == selectedAssetPath))
                            {
                                SelectAssetByPath(assetPath);
                            }
                        }
                    }
                    finally
                    {
                        EditorGUILayout.EndScrollView();
                    }
                }
            }
            finally
            {
                GUILayout.EndArea();
            }
        }

        private void DrawSelectedAssetInspector(Rect rect)
        {
            GUILayout.BeginArea(rect);
            try
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                {
                    if (selectedAsset == null)
                    {
                        DrawEmptyInspectorState();
                    }
                    else
                    {
                        EditorGUILayout.BeginHorizontal();
                        try
                        {
                            EditorGUILayout.LabelField(selectedAsset.name, EditorStyles.boldLabel);
                            if (GUILayout.Button(context.Settings.UiText.Ping, GUILayout.Width(64f), GUILayout.Height(22f)))
                            {
                                EditorGUIUtility.PingObject(selectedAsset);
                            }
                        }
                        finally
                        {
                            EditorGUILayout.EndHorizontal();
                        }

                        if (ShouldUseSafeInspector(selectedAsset, out var safeInspectorRule) &&
                            !HasCustomInspectorFor(selectedAsset) &&
                            !allowFullInspectorForSelectedAsset)
                        {
                            DrawSafeInspector(safeInspectorRule);
                        }
                        else if (ShouldUseLazyPreviewInspector(selectedAsset) && !allowFullInspectorForSelectedAsset)
                        {
                            DrawLazyPreviewInspector();
                        }
                        else if (ShouldUseSafeSummaryInspector(selectedAsset) && !allowFullInspectorForSelectedAsset)
                        {
                            DrawSafeSummaryInspectorState();
                        }
                        else if (ShouldDeferFullInspector(selectedAsset) && !HasCustomInspectorFor(selectedAsset) && !allowFullInspectorForSelectedAsset)
                        {
                            DrawDeferredInspectorState();
                        }
                        else
                        {
                            UnityEngine.Object drawnAsset = selectedAsset;
                            inspector.SetTarget(drawnAsset);
                            inspectorScroll = EditorGUILayout.BeginScrollView(inspectorScroll);
                            try
                            {
                                bool changed = false;
                                bool threw = false;
                                EditorGUI.BeginChangeCheck();
                                try
                                {
                                    inspector.Draw();
                                }
                                catch
                                {
                                    threw = true;
                                    throw;
                                }
                                finally
                                {
                                    changed = EditorGUI.EndChangeCheck();
                                }

                                if (!threw && changed && drawnAsset != null)
                                {
                                    EditorUtility.SetDirty(drawnAsset);
                                    RequestRepaint();
                                }
                            }
                            finally
                            {
                                EditorGUILayout.EndScrollView();
                            }
                        }
                    }
                }
            }
            finally
            {
                GUILayout.EndArea();
            }
        }

        private void DrawSafeInspector(DataToolkitSafeInspectorRule rule)
        {
            UnityEngine.Object drawnAsset = selectedAsset;
            safeInspector.SetTarget(drawnAsset, rule);
            inspectorScroll = EditorGUILayout.BeginScrollView(inspectorScroll);
            try
            {
                bool changed = false;
                bool threw = false;
                EditorGUI.BeginChangeCheck();
                try
                {
                    safeInspector.Draw();
                }
                catch
                {
                    threw = true;
                    throw;
                }
                finally
                {
                    changed = EditorGUI.EndChangeCheck();
                }

                if (!threw && changed && drawnAsset != null)
                {
                    EditorUtility.SetDirty(drawnAsset);
                    RequestRepaint();
                }

                EditorGUILayout.Space(8f);
                if (GUILayout.Button(context.Settings.UiText.OpenFullInspector, GUILayout.Height(28f)))
                {
                    allowFullInspectorForSelectedAsset = true;
                    inspector.SetTarget(drawnAsset);
                    RequestRepaint();
                }
            }
            finally
            {
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawLazyPreviewInspector()
        {
            UnityEngine.Object drawnAsset = selectedAsset;
            lazyPreviewInspector.SetTarget(drawnAsset);
            inspectorScroll = EditorGUILayout.BeginScrollView(inspectorScroll);
            try
            {
                bool changed = false;
                bool threw = false;
                EditorGUI.BeginChangeCheck();
                try
                {
                    lazyPreviewInspector.Draw();
                }
                catch
                {
                    threw = true;
                    throw;
                }
                finally
                {
                    changed = EditorGUI.EndChangeCheck();
                }

                if (!threw && changed && drawnAsset != null)
                {
                    EditorUtility.SetDirty(drawnAsset);
                    RequestRepaint();
                }

                EditorGUILayout.Space(8f);
                if (GUILayout.Button(context.Settings.UiText.OpenFullInspector, GUILayout.Height(28f)))
                {
                    allowFullInspectorForSelectedAsset = true;
                    inspector.SetTarget(drawnAsset);
                    RequestRepaint();
                }
            }
            finally
            {
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawEmptyInspectorState()
        {
            EditorGUILayout.HelpBox(context.Settings.UiText.SelectAssetPrompt, MessageType.Info);
        }

        private void DrawDeferredInspectorState()
        {
            DrawInspectorSummary(
                context.Settings.UiText.LargeAssetDeferred,
                MessageType.Info);
        }

        private void DrawSafeSummaryInspectorState()
        {
            DrawInspectorSummary(
                context.Settings.UiText.FullInspectorHidden,
                MessageType.Info);
        }

        private void DrawInspectorSummary(string message, MessageType messageType)
        {
            var assetPath = ResolveSelectedAssetPath();
            var sizeInBytes = GetAssetFileSize(assetPath);

            EditorGUILayout.HelpBox(message, messageType);
            EditorGUILayout.LabelField(context.Settings.UiText.Type, selectedAsset.GetType().Name);
            EditorGUILayout.LabelField(context.Settings.UiText.Path, string.IsNullOrEmpty(assetPath) ? context.Settings.UiText.Unknown : assetPath);
            EditorGUILayout.LabelField(context.Settings.UiText.Size, FormatByteSize(sizeInBytes));

            EditorGUILayout.Space(8f);
            if (GUILayout.Button(context.Settings.UiText.OpenFullInspector, GUILayout.Height(28f)))
            {
                allowFullInspectorForSelectedAsset = true;
                inspector.SetTarget(selectedAsset);
                RequestRepaint();
            }
        }

        private bool ShouldUseSafeSummaryInspector(UnityEngine.Object asset)
        {
            return asset != null &&
                   context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.SafeSummary &&
                   !HasCustomInspectorFor(asset);
        }

        private bool ShouldUseLazyPreviewInspector(UnityEngine.Object asset)
        {
            return asset != null &&
                   context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.LazyPreview &&
                   !HasCustomInspectorFor(asset);
        }

        private bool ShouldUseSafeInspector(UnityEngine.Object asset, out DataToolkitSafeInspectorRule rule)
        {
            rule = null;
            if (asset == null || !safeInspector.CanInspect(asset))
            {
                return false;
            }

            rule = context.Settings.SafeInspectorRules.FirstOrDefault(candidate => candidate.Matches(asset.GetType()));
            return rule != null;
        }

        private bool ShouldDeferFullInspector(UnityEngine.Object asset)
        {
            if (asset == null)
            {
                return false;
            }

            var assetPath = ResolveSelectedAssetPath();
            return GetAssetFileSize(assetPath) > LargeAssetInspectorThresholdBytes;
        }

        private bool HasCustomInspectorFor(UnityEngine.Object asset)
        {
            return inspector.HasCustomInspectorFor(asset);
        }

        private string ResolveSelectedAssetPath()
        {
            if (!string.IsNullOrEmpty(selectedAssetPath))
            {
                return selectedAssetPath;
            }

            return selectedAsset == null ? null : AssetDatabase.GetAssetPath(selectedAsset);
        }

        private static long GetAssetFileSize(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return 0L;
            }

            if (!File.Exists(assetPath))
            {
                return 0L;
            }

            return new FileInfo(assetPath).Length;
        }

        private static string FormatByteSize(long bytes)
        {
            if (bytes <= 0L)
            {
                return "0 KB";
            }

            if (bytes < 1024L * 1024L)
            {
                return $"{Mathf.CeilToInt(bytes / 1024f)} KB";
            }

            return $"{bytes / (1024f * 1024f):0.0} MB";
        }

        private bool DrawSelectableRow(string title, string countText, bool selected)
        {
            var rect = GUILayoutUtility.GetRect(1f, RowHeight, GUILayout.ExpandWidth(true));
            var currentEvent = Event.current;
            var hovered = rect.Contains(currentEvent.mousePosition);
            var hasCountText = !string.IsNullOrEmpty(countText);
            var titleStyle = new GUIStyle(EditorStyles.label)
            {
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft
            };
            titleStyle.normal.textColor = selected ? Color.white : EditorStyles.label.normal.textColor;
            var countStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleRight
            };
            countStyle.normal.textColor = selected
                ? new Color(0.9f, 0.95f, 1f, 1f)
                : EditorStyles.miniLabel.normal.textColor;

            float countWidth = ResolveSelectableRowCountWidth(
                hasCountText ? countStyle.CalcSize(new GUIContent(countText)).x : 0f);
            bool showCount = ShouldShowSelectableRowCount(
                rect.width,
                titleStyle.CalcSize(new GUIContent(title)).x,
                countWidth,
                hasCountText);
            Rect titleRect = BuildSelectableRowTitleRect(rect, showCount, countWidth);

            if (currentEvent.type == EventType.Repaint)
            {
                if (selected)
                {
                    EditorGUI.DrawRect(rect, new Color(0.24f, 0.42f, 0.72f, 0.35f));
                }
                else if (hovered)
                {
                    EditorGUI.DrawRect(rect, new Color(1f, 1f, 1f, 0.06f));
                }

                GUI.Label(titleRect, title, titleStyle);

                if (showCount)
                {
                    Rect countRect = BuildSelectableRowCountRect(rect, countWidth);
                    GUI.Label(countRect, countText, countStyle);
                }
            }

            return GUI.Button(
                rect,
                new GUIContent(string.Empty, BuildSelectableRowTooltip(title, countText)),
                GUIStyle.none);
        }

        private static float ResolveSelectableRowCountWidth(float preferredWidth)
        {
            return Mathf.Clamp(Mathf.Ceil(preferredWidth) + 4f, 16f, 48f);
        }

        private static bool ShouldShowSelectableRowCount(
            float rowWidth,
            float titlePreferredWidth,
            float countWidth,
            bool hasCountText)
        {
            if (!hasCountText)
            {
                return false;
            }

            const float horizontalInsets = 12f;
            const float titleCountGap = 6f;
            return titlePreferredWidth + titleCountGap + countWidth <= rowWidth - horizontalInsets;
        }

        private static Rect BuildSelectableRowTitleRect(Rect rect, bool showCount, float countWidth)
        {
            const float horizontalInset = 6f;
            const float titleCountGap = 6f;
            float reservedWidth = showCount ? titleCountGap + countWidth : 0f;
            return new Rect(
                rect.x + horizontalInset,
                rect.y + 2f,
                Mathf.Max(0f, rect.width - horizontalInset * 2f - reservedWidth),
                rect.height - 4f);
        }

        private static Rect BuildSelectableRowCountRect(Rect rect, float countWidth)
        {
            return new Rect(rect.xMax - 6f - countWidth, rect.y + 2f, countWidth, rect.height - 4f);
        }

        private static string BuildSelectableRowTooltip(string title, string countText)
        {
            return string.IsNullOrEmpty(countText) ? title : title + " · " + countText;
        }

        private void DrawColumnResizeHandle(Rect rect, ref float width, string prefsKey, float maxWidthByLayout)
        {
            EditorGUI.DrawRect(new Rect(rect.x + 2f, rect.y, 1f, rect.height), new Color(0.28f, 0.28f, 0.28f, 1f));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);

            var currentEvent = Event.current;
            if (currentEvent.type == EventType.MouseDown && rect.Contains(currentEvent.mousePosition))
            {
                activeResizeKey = prefsKey;
                currentEvent.Use();
            }

            if (activeResizeKey == prefsKey && currentEvent.type == EventType.MouseDrag)
            {
                var maxWidth = Mathf.Max(MinColumnWidth, Mathf.Min(MaxColumnWidth, maxWidthByLayout));
                width = Mathf.Clamp(width + currentEvent.delta.x, MinColumnWidth, maxWidth);
                RequestRepaint();
                currentEvent.Use();
            }

            if (activeResizeKey == prefsKey && currentEvent.rawType == EventType.MouseUp)
            {
                activeResizeKey = null;
                EditorPrefs.SetFloat(prefsKey, Mathf.Clamp(width, MinColumnWidth, MaxColumnWidth));
                currentEvent.Use();
            }
        }
    }
}
