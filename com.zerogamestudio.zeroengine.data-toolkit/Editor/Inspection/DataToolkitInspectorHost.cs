using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    /// <summary>
    /// Single-IMGUIContainer hybrid inspector host for Data Manager 3.0.
    /// Hosts Unity native editors, Odin PropertyTree, SafeSerialized, LazyPreview,
    /// and custom project inspectors with single-layer scrolling, strict ExitGUIException
    /// pass-through, transactional target swaps, exception-safe change checks, and native UITK states.
    /// </summary>
    internal sealed class DataToolkitInspectorHost : VisualElement, IDisposable
    {
        private readonly CompositeAssetInspector compositeInspector = new();
        private readonly SafeSerializedAssetInspector safeInspector = new();
        private readonly LazyPreviewAssetInspector lazyPreviewInspector = new();

        private readonly VisualElement emptyHost;
        private readonly VisualElement deferredHost;
        private readonly Label deferredTitle;
        private readonly Label deferredMessage;
        private readonly Label deferredTypeValue;
        private readonly Label deferredSizeValue;
        private readonly Label deferredPathValue;
        private readonly Button deferredOpenButton;

        private readonly VisualElement errorHost;
        private readonly Label errorLabel;
        private readonly Button errorRetryButton;

        private readonly IMGUIContainer imguiContainer;
        private readonly VisualElement promoteBar;
        private readonly Label promoteHint;
        private readonly Button promoteButton;

        private DataToolkitContext context;
        private IReadOnlyList<IDataToolkitAssetInspectorProvider> customProviders = Array.Empty<IDataToolkitAssetInspectorProvider>();

        // Pending (requested) target state — never mutates activeTargetAsset mid-draw.
        private Object pendingTargetAsset;
        private string pendingTargetAssetPath = string.Empty;
        private bool pendingAllowFullInspector;
        private bool pendingResetScroll;
        private bool hasPendingTarget;

        // Committed (active) target state currently bound into inspectors.
        private Object activeTargetAsset;
        private string activeTargetAssetPath = string.Empty;
        private bool activeAllowFullInspector;
        private DataToolkitInspectorResolution activeResolution;
        private bool activeInspectorReady;

        private Vector2 scrollPosition;
        private bool isDrawingImGui;
        private bool isApplyingTargetSwap;
        private int targetRequestGeneration;
        private string lastErrorKey = string.Empty;
        private string activeErrorMessage = string.Empty;
        private bool disposed;

        public event Action FullInspectorRequested;
        public event Action<Vector2> ScrollChanged;
        public event Action TargetCommitted;

        public DataToolkitInspectorResolution CurrentResolution => hasPendingTarget
            ? DataToolkitInspectorResolver.ResolveForRuntime(
                context,
                customProviders,
                pendingTargetAsset,
                pendingTargetAssetPath,
                pendingAllowFullInspector)
            : activeResolution;

        internal bool IsActiveInspectorReady => activeInspectorReady;
        internal bool HasActiveError => !string.IsNullOrEmpty(activeErrorMessage);
        internal Object ActiveTargetAsset => activeTargetAsset;

        public Vector2 ScrollPosition
        {
            get => scrollPosition;
            set
            {
                if (scrollPosition == value)
                    return;
                scrollPosition = value;
                imguiContainer?.MarkDirtyRepaint();
            }
        }

        public DataToolkitInspectorHost()
        {
            AddToClassList("ze-dt-inspector-host");

            emptyHost = new VisualElement();
            emptyHost.AddToClassList("ze-dt-inspector-state");
            emptyHost.Add(new ZeEmptyState(
                "选择一条数据资产",
                "从左侧类型栏与中栏资产列表选择任意资产，即可在此直接编辑，或按 Ctrl+K 全局快速跳转。",
                ZeIconType.Database));
            Add(emptyHost);

            deferredHost = new VisualElement();
            deferredHost.AddToClassList("ze-dt-inspector-state");
            var card = new VisualElement();
            card.AddToClassList("ze-dt-deferred-card");

            var cardHeader = new VisualElement();
            cardHeader.AddToClassList("ze-dt-deferred-card__header");
            var iconWrap = new VisualElement();
            iconWrap.AddToClassList("ze-dt-deferred-card__icon");
            iconWrap.Add(new ZeIcon(ZeIconType.Info, 16f));
            cardHeader.Add(iconWrap);
            deferredTitle = new Label("延迟加载完整检查器") { enableRichText = false };
            deferredTitle.AddToClassList("ze-dt-deferred-card__title");
            cardHeader.Add(deferredTitle);
            card.Add(cardHeader);

            deferredMessage = new Label { enableRichText = false };
            deferredMessage.AddToClassList("ze-dt-deferred-card__message");
            card.Add(deferredMessage);

            var metaGrid = new VisualElement();
            metaGrid.AddToClassList("ze-dt-deferred-meta");
            deferredTypeValue = AddMetaRow(metaGrid, "类型");
            deferredSizeValue = AddMetaRow(metaGrid, "大小");
            deferredPathValue = AddMetaRow(metaGrid, "路径");
            card.Add(metaGrid);

            var actionRow = new VisualElement();
            actionRow.AddToClassList("ze-dt-deferred-card__actions");
            deferredOpenButton = ZeTheme.CreateButton(
                "打开完整检查器",
                () => FullInspectorRequested?.Invoke(),
                ZeButtonVariant.Primary);
            actionRow.Add(deferredOpenButton);
            card.Add(actionRow);

            deferredHost.Add(card);
            Add(deferredHost);

            errorHost = new VisualElement();
            errorHost.AddToClassList("ze-dt-inspector-error");
            errorHost.style.display = DisplayStyle.None;
            errorHost.style.flexDirection = FlexDirection.Row;
            errorHost.style.alignItems = Align.Center;
            errorHost.style.justifyContent = Justify.SpaceBetween;

            errorLabel = new Label { enableRichText = false };
            errorLabel.AddToClassList("ze-dt-inspector-error__text");
            errorLabel.style.flexGrow = 1;
            errorHost.Add(errorLabel);

            errorRetryButton = ZeTheme.CreateButton(
                "重试",
                RetryCurrentTarget,
                ZeButtonVariant.Secondary,
                small: true);
            errorRetryButton.style.marginLeft = 8;
            errorHost.Add(errorRetryButton);
            Add(errorHost);

            imguiContainer = new IMGUIContainer(OnInspectorImGui)
            {
                focusable = true
            };
            imguiContainer.AddToClassList("ze-dt-inspector-imgui");
            Add(imguiContainer);

            promoteBar = new VisualElement();
            promoteBar.AddToClassList("ze-dt-inspector-promote");
            promoteHint = new Label("当前为安全预览模式，可按需切换完整检查器。") { enableRichText = false };
            promoteHint.AddToClassList("ze-dt-inspector-promote__hint");
            promoteBar.Add(promoteHint);
            promoteButton = ZeTheme.CreateButton(
                "切换完整检查器",
                () => FullInspectorRequested?.Invoke(),
                ZeButtonVariant.Tonal,
                small: true);
            promoteBar.Add(promoteButton);
            Add(promoteBar);

            UpdateVisibility();
        }

        public void Configure(
            DataToolkitContext nextContext,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> providers)
        {
            context = nextContext;
            customProviders = providers ?? Array.Empty<IDataToolkitAssetInspectorProvider>();
            compositeInspector.SetCustomInspectors(context, customProviders);
            if (context != null)
            {
                deferredOpenButton.text = context.Settings.UiText.OpenFullInspector;
                promoteButton.text = context.Settings.UiText.OpenFullInspector;
            }

            pendingTargetAsset = hasPendingTarget ? pendingTargetAsset : activeTargetAsset;
            pendingTargetAssetPath = hasPendingTarget ? pendingTargetAssetPath : activeTargetAssetPath;
            pendingAllowFullInspector = hasPendingTarget ? pendingAllowFullInspector : activeAllowFullInspector;
            pendingResetScroll = false;
            hasPendingTarget = true;
            targetRequestGeneration++;

            if (!isDrawingImGui && !isApplyingTargetSwap)
                ApplyPendingTargetSwap();
        }

        public void SetTarget(Object asset, string assetPath, bool allowFullInspectorOverride, bool resetScroll = true)
        {
            string normalizedPath = assetPath ?? string.Empty;
            Object compareAsset = hasPendingTarget ? pendingTargetAsset : activeTargetAsset;
            string comparePath = hasPendingTarget ? pendingTargetAssetPath : activeTargetAssetPath;
            bool compareAllowFull = hasPendingTarget ? pendingAllowFullInspector : activeAllowFullInspector;

            bool assetChanged = !ReferenceEquals(compareAsset, asset) ||
                                !string.Equals(comparePath, normalizedPath, StringComparison.Ordinal);
            bool modeChanged = compareAllowFull != allowFullInspectorOverride;
            bool needsRetryFromErrorOrInterrupt = !hasPendingTarget &&
                                                  !activeInspectorReady &&
                                                  activeTargetAsset != null &&
                                                  (HasActiveError ||
                                                   (activeResolution.Kind != DataToolkitInspectorKind.None &&
                                                    activeResolution.Kind != DataToolkitInspectorKind.SafeSummary &&
                                                    activeResolution.Kind != DataToolkitInspectorKind.LargeAssetDeferred));
            if (!assetChanged && !modeChanged && !needsRetryFromErrorOrInterrupt)
            {
                if (hasPendingTarget && !isDrawingImGui && !isApplyingTargetSwap)
                    ApplyPendingTargetSwap();
                return;
            }

            pendingTargetAsset = asset;
            pendingTargetAssetPath = normalizedPath;
            pendingAllowFullInspector = allowFullInspectorOverride;
            pendingResetScroll = resetScroll && assetChanged;
            hasPendingTarget = true;
            targetRequestGeneration++;

            if (!isDrawingImGui && !isApplyingTargetSwap)
                ApplyPendingTargetSwap();
        }

        public void RetryCurrentTarget()
        {
            if (disposed)
                return;

            pendingTargetAsset = hasPendingTarget ? pendingTargetAsset : activeTargetAsset;
            pendingTargetAssetPath = hasPendingTarget ? pendingTargetAssetPath : activeTargetAssetPath;
            pendingAllowFullInspector = hasPendingTarget ? pendingAllowFullInspector : activeAllowFullInspector;
            pendingResetScroll = false;
            hasPendingTarget = true;
            targetRequestGeneration++;

            if (!isDrawingImGui && !isApplyingTargetSwap)
                ApplyPendingTargetSwap();
        }

        public void RequestRepaint()
        {
            imguiContainer?.MarkDirtyRepaint();
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            pendingTargetAsset = null;
            pendingTargetAssetPath = string.Empty;
            hasPendingTarget = false;
            activeTargetAsset = null;
            activeTargetAssetPath = string.Empty;
            activeInspectorReady = false;
            compositeInspector.Dispose();
            safeInspector.Dispose();
            lazyPreviewInspector.Dispose();
        }

        private void ClearBoundInspectors()
        {
            activeInspectorReady = false;
            try { compositeInspector.SetTarget(null); } catch { /* ignore teardown failures */ }
            try { safeInspector.SetTarget(null, null); } catch { /* ignore teardown failures */ }
            try { lazyPreviewInspector.SetTarget(null); } catch { /* ignore teardown failures */ }
        }

        private void ApplyPendingTargetSwap()
        {
            if (!hasPendingTarget || disposed || isApplyingTargetSwap)
                return;

            isApplyingTargetSwap = true;
            try
            {
                int swapIterations = 0;
                while (hasPendingTarget && !disposed && swapIterations < 8)
                {
                    swapIterations++;
                    int expectedGeneration = targetRequestGeneration;
                    Object nextAsset = pendingTargetAsset;
                    string nextPath = pendingTargetAssetPath;
                    bool nextAllowFull = pendingAllowFullInspector;
                    bool nextResetScroll = pendingResetScroll;
                    hasPendingTarget = false;
                    pendingResetScroll = false;

                    // Always detach previous inspector before attempting to bind the new target
                    // so a creation failure or re-entrant redirect can never leave an old asset active.
                    ClearBoundInspectors();

                    activeTargetAsset = nextAsset;
                    activeTargetAssetPath = nextPath ?? string.Empty;
                    activeAllowFullInspector = nextAllowFull;
                    activeErrorMessage = string.Empty;
                    lastErrorKey = string.Empty;
                    if (nextResetScroll)
                        scrollPosition = Vector2.zero;

                    try
                    {
                        activeResolution = DataToolkitInspectorResolver.ResolveForRuntime(
                            context,
                            customProviders,
                            activeTargetAsset,
                            activeTargetAssetPath,
                            activeAllowFullInspector);
                    }
                    catch (Exception exception)
                    {
                        ClearBoundInspectors();
                        if (targetRequestGeneration == expectedGeneration)
                        {
                            // Preserve pending swap across ExitGUIException so the next safe UI cycle binds cleanly.
                            pendingTargetAsset = nextAsset;
                            pendingTargetAssetPath = nextPath;
                            pendingAllowFullInspector = nextAllowFull;
                            pendingResetScroll = nextResetScroll;
                            hasPendingTarget = true;
                        }
                        DataToolkitGuiUtility.RethrowIfExitGui(exception);
                        if (targetRequestGeneration != expectedGeneration)
                            continue;
                        hasPendingTarget = false;
                        HandleInspectorException(exception, activeTargetAsset, activeResolution);
                        UpdateVisibility();
                        imguiContainer.MarkDirtyRepaint();
                        continue;
                    }

                    if (targetRequestGeneration != expectedGeneration)
                    {
                        // Re-entrant SetTarget occurred during CanInspect/resolution; discard and bind latest request.
                        ClearBoundInspectors();
                        continue;
                    }

                    if (activeTargetAsset != null &&
                        activeResolution.Kind != DataToolkitInspectorKind.None &&
                        activeResolution.Kind != DataToolkitInspectorKind.SafeSummary &&
                        activeResolution.Kind != DataToolkitInspectorKind.LargeAssetDeferred)
                    {
                        try
                        {
                            switch (activeResolution.Kind)
                            {
                                case DataToolkitInspectorKind.SafeSerialized:
                                    safeInspector.SetTarget(activeTargetAsset, activeResolution.SafeRule);
                                    break;
                                case DataToolkitInspectorKind.LazyPreview:
                                    lazyPreviewInspector.SetTarget(activeTargetAsset);
                                    break;
                                default:
                                    compositeInspector.SetTarget(activeTargetAsset);
                                    break;
                            }

                            if (targetRequestGeneration != expectedGeneration)
                            {
                                // Re-entrant SetTarget occurred inside CreateInspector/SetTarget; discard stale binding!
                                ClearBoundInspectors();
                                continue;
                            }

                            activeInspectorReady = true;
                        }
                        catch (Exception exception)
                        {
                            ClearBoundInspectors();
                            if (targetRequestGeneration == expectedGeneration)
                            {
                                pendingTargetAsset = nextAsset;
                                pendingTargetAssetPath = nextPath;
                                pendingAllowFullInspector = nextAllowFull;
                                pendingResetScroll = nextResetScroll;
                                hasPendingTarget = true;
                            }
                            DataToolkitGuiUtility.RethrowIfExitGui(exception);
                            if (targetRequestGeneration != expectedGeneration)
                                continue;
                            hasPendingTarget = false;
                            HandleInspectorException(exception, activeTargetAsset, activeResolution);
                        }
                    }

                    UpdateDeferredCardText();
                    UpdateVisibility();
                    imguiContainer.MarkDirtyRepaint();
                    TargetCommitted?.Invoke();
                }
            }
            finally
            {
                isApplyingTargetSwap = false;
            }
        }

        private void UpdateDeferredCardText()
        {
            if (activeTargetAsset == null || context == null)
                return;

            var uiText = context.Settings.UiText;
            if (activeResolution.Kind == DataToolkitInspectorKind.LargeAssetDeferred)
            {
                deferredTitle.text = "大资产延迟加载保护";
                deferredMessage.text = uiText.LargeAssetDeferred;
            }
            else if (activeResolution.Kind == DataToolkitInspectorKind.SafeSummary)
            {
                deferredTitle.text = "安全摘要模式";
                deferredMessage.text = uiText.FullInspectorHidden;
            }

            string resolvedPath = !string.IsNullOrEmpty(activeTargetAssetPath)
                ? activeTargetAssetPath
                : AssetDatabase.GetAssetPath(activeTargetAsset);
            deferredTypeValue.text = activeTargetAsset.GetType().Name;
            deferredSizeValue.text = DataToolkitInspectorResolver.FormatByteSize(activeResolution.FileSizeBytes);
            deferredPathValue.text = string.IsNullOrEmpty(resolvedPath) ? uiText.Unknown : resolvedPath;
            deferredPathValue.tooltip = deferredPathValue.text;
        }

        private void UpdateVisibility()
        {
            bool hasTarget = activeTargetAsset != null && activeResolution.Kind != DataToolkitInspectorKind.None;
            bool isDeferredCard = hasTarget &&
                                  (activeResolution.Kind == DataToolkitInspectorKind.LargeAssetDeferred ||
                                   activeResolution.Kind == DataToolkitInspectorKind.SafeSummary);
            bool hasError = !string.IsNullOrEmpty(activeErrorMessage);
            bool isImGuiActive = hasTarget && !isDeferredCard && activeInspectorReady;

            emptyHost.style.display = !hasTarget ? DisplayStyle.Flex : DisplayStyle.None;
            deferredHost.style.display = isDeferredCard ? DisplayStyle.Flex : DisplayStyle.None;
            imguiContainer.style.display = isImGuiActive ? DisplayStyle.Flex : DisplayStyle.None;

            bool showPromote = isImGuiActive && activeResolution.CanPromoteToFullInspector;
            promoteBar.style.display = showPromote ? DisplayStyle.Flex : DisplayStyle.None;
            if (showPromote)
            {
                promoteHint.text = activeResolution.Kind == DataToolkitInspectorKind.SafeSerialized
                    ? "当前使用安全字段过滤视图（已隐藏高负载字段）。"
                    : "当前使用延迟分页预览视图（默认折叠长列表）。";
            }

            errorHost.style.display = hasError ? DisplayStyle.Flex : DisplayStyle.None;
            if (hasError)
                errorLabel.text = activeErrorMessage;
        }

        private void OnInspectorImGui()
        {
            if (disposed)
                return;

            if (hasPendingTarget)
                ApplyPendingTargetSwap();

            if (activeTargetAsset == null || !activeInspectorReady)
                return;

            bool prevEnabled = GUI.enabled;
            Color prevColor = GUI.color;
            Color prevBg = GUI.backgroundColor;
            Color prevContent = GUI.contentColor;
            int prevIndent = EditorGUI.indentLevel;
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            bool prevWideMode = EditorGUIUtility.wideMode;

            Object drawnAsset = activeTargetAsset;
            DataToolkitInspectorResolution drawnResolution = activeResolution;
            isDrawingImGui = true;
            try
            {
                float viewportWidth = imguiContainer.layout.width;
                if (float.IsNaN(viewportWidth) || viewportWidth < 1f)
                    viewportWidth = EditorGUIUtility.currentViewWidth;

                EditorGUIUtility.wideMode = viewportWidth >= 330f;
                EditorGUIUtility.labelWidth = Mathf.Clamp(viewportWidth * 0.36f, 110f, 180f);

                Vector2 prevScroll = scrollPosition;
                // Single-layer IMGUI scroll with stable vertical scrollbar gutter.
                scrollPosition = GUILayout.BeginScrollView(
                    scrollPosition,
                    alwaysShowHorizontal: false,
                    alwaysShowVertical: true,
                    GUILayout.ExpandWidth(true),
                    GUILayout.ExpandHeight(true));

                try
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                    {
                        GUILayout.Space(4f);
                        DrawActiveInspectorProtected();
                        GUILayout.Space(10f);
                    }
                }
                finally
                {
                    GUILayout.EndScrollView();
                }

                if (scrollPosition != prevScroll)
                    ScrollChanged?.Invoke(scrollPosition);
            }
            catch (Exception exception)
            {
                DataToolkitGuiUtility.RethrowIfExitGui(exception);
                HandleInspectorException(exception, drawnAsset, drawnResolution);
            }
            finally
            {
                isDrawingImGui = false;
                GUI.enabled = prevEnabled;
                GUI.color = prevColor;
                GUI.backgroundColor = prevBg;
                GUI.contentColor = prevContent;
                EditorGUI.indentLevel = prevIndent;
                EditorGUIUtility.labelWidth = prevLabelWidth;
                EditorGUIUtility.wideMode = prevWideMode;
            }

            if (hasPendingTarget)
                ApplyPendingTargetSwap();
        }

        internal void DrawActiveInspectorProtected()
        {
            if (disposed)
                return;

            bool prevDrawing = isDrawingImGui;
            if (!prevDrawing && hasPendingTarget)
                ApplyPendingTargetSwap();

            if (activeTargetAsset == null || !activeInspectorReady)
                return;

            Object drawnAsset = activeTargetAsset;
            DataToolkitInspectorResolution drawnResolution = activeResolution;
            isDrawingImGui = true;
            try
            {
                DrawActiveInspectorInner(drawnAsset, drawnResolution);
            }
            catch (Exception exception)
            {
                DataToolkitGuiUtility.RethrowIfExitGui(exception);
                HandleInspectorException(exception, drawnAsset, drawnResolution);
            }
            finally
            {
                isDrawingImGui = prevDrawing;
                if (!prevDrawing && hasPendingTarget)
                    ApplyPendingTargetSwap();
            }
        }

        private void HandleInspectorException(
            Exception exception,
            Object failedAsset,
            DataToolkitInspectorResolution failedResolution)
        {
            if (failedAsset == null)
                return;

            Exception root = exception is TargetInvocationException tie && tie.InnerException != null
                ? tie.InnerException
                : exception;
#if UNITY_6000_4_OR_NEWER
            string targetKey = failedAsset.GetEntityId().ToString();
#else
            string targetKey = failedAsset.GetInstanceID().ToString();
#endif
            string errKey = $"{targetKey}|{failedResolution.Kind}|{root.GetType().Name}|{root.Message}";
            if (!string.Equals(lastErrorKey, errKey, StringComparison.Ordinal))
            {
                lastErrorKey = errKey;
                activeErrorMessage = $"检查器渲染异常：{root.Message}";
                Debug.LogException(root);
                UpdateVisibility();
            }
        }

        private void DrawActiveInspectorInner(Object drawnAsset, DataToolkitInspectorResolution drawnResolution)
        {
            switch (drawnResolution.Kind)
            {
                case DataToolkitInspectorKind.SafeSerialized:
                    if (safeInspector.DrawAndReturnModified() && drawnAsset != null)
                        EditorUtility.SetDirty(drawnAsset);
                    break;

                case DataToolkitInspectorKind.LazyPreview:
                    if (lazyPreviewInspector.DrawAndReturnModified() && drawnAsset != null)
                        EditorUtility.SetDirty(drawnAsset);
                    break;

                case DataToolkitInspectorKind.Custom:
                case DataToolkitInspectorKind.FullComposite:
                    bool changed = false;
                    bool threw = false;
                    EditorGUI.BeginChangeCheck();
                    try
                    {
                        compositeInspector.Draw();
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
                        imguiContainer.MarkDirtyRepaint();
                    }
                    break;
            }
        }

        private static Label AddMetaRow(VisualElement container, string keyText)
        {
            var row = new VisualElement();
            row.AddToClassList("ze-dt-deferred-meta__row");
            var key = new Label(keyText) { enableRichText = false };
            key.AddToClassList("ze-dt-deferred-meta__key");
            var val = new Label { enableRichText = false };
            val.AddToClassList("ze-dt-deferred-meta__val");
            row.Add(key);
            row.Add(val);
            container.Add(row);
            return val;
        }
    }
}
