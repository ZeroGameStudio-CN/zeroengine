using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.Toast;

namespace ZeroEngine.UI.Hud
{
    /// <summary>
    /// Three-slot editorial toast presenter (Milestone, Callout/Critical, and TopRight Telemetry).
    /// Shares ZeroEngine.UI.Toast arbitration and hold policies without any game-specific dependencies.
    /// </summary>
    public sealed class EditorialToastPresenter : MonoBehaviour, IToastPresenter, IToastAnchorLayoutProvider
    {
        private const int LegacySortingOrder = short.MaxValue;
        private const float TelemetryLeft = 27f;
        private const float TelemetryRight = 19f;

        private enum Archetype
        {
            Milestone = 0,
            Callout = 1,
            Critical = 2,
            Telemetry = 3
        }

        private sealed class SlotItem
        {
            public ToastHandle Handle;
            public Archetype Kind;
            public float ShownAt;
            public float CurrentY;
            public bool Settled;
            public ToastItemView View;
            public RectTransform Root;
            public Image Icon;
            public Material Mat;
            public TMP_Text Label;
            public Vector2 Size;
        }

        private readonly Dictionary<int, SlotItem> byId = new Dictionary<int, SlotItem>();
        private readonly Dictionary<int, (ToastHandle Handle, string Text, ToastStyle Style, ToastAnimationTimings Timings, float ShownAt)> snapshots =
            new Dictionary<int, (ToastHandle, string, ToastStyle, ToastAnimationTimings, float)>();
        private readonly List<UnityEngine.Object> ownedAssets = new List<UnityEngine.Object>();

        private EditorialHudTheme theme;
        private Canvas targetCanvas;
        private RectTransform canvasRect;
        private ToastRootPresenter fallbackPresenter;
        private ToastSettings fallbackSettings;
        private ToastSettings editorialSettings;
        private ToastContainer topCenter;
        private ToastContainer topRight;
        private ToastContainer bottomCenter;
        private Vector2 legacyTopCenterPos = new Vector2(0f, -96f);
        private Vector2 legacyTopRightPos = new Vector2(-290f, -74f);
        private Vector2 legacyBottomCenterPos = new Vector2(0f, 96f);
        private bool capturedLegacyPositions;
        private Shader hudShader;
        private ToastAnchorHold ambientTopCenterHold;
        private SlotItem mainSlot;
        private SlotItem feedbackSlot;
        private SlotItem telemetrySlot;
        private bool desiredActive = true;
        private bool appliedEditorialMode;
        private bool cachedMobile;
        private bool hasCachedMobile;
        private float? cachedCommsBottomY;

        public EditorialHudTheme Theme => theme ?? (theme = EditorialHudTheme.CreateDefault());
        public bool IsEditorialModeActive => appliedEditorialMode;

        public void Bind(
            Canvas canvas,
            ToastRootPresenter fallback,
            ToastSettings defaultSettings,
            ToastContainer topCenterContainer,
            ToastContainer topRightContainer,
            ToastContainer bottomCenterContainer,
            EditorialHudTheme hudTheme = null,
            bool active = true)
        {
            targetCanvas = canvas;
            canvasRect = canvas ? (RectTransform)canvas.transform : null;
            fallbackPresenter = fallback;
            fallbackSettings = defaultSettings;
            topCenter = topCenterContainer;
            topRight = topRightContainer;
            bottomCenter = bottomCenterContainer;
            theme = hudTheme ?? theme ?? EditorialHudTheme.CreateDefault();
            desiredActive = active;

            if (!capturedLegacyPositions)
            {
                capturedLegacyPositions = true;
                if (topCenter) legacyTopCenterPos = ((RectTransform)topCenter.transform).anchoredPosition;
                if (topRight) legacyTopRightPos = ((RectTransform)topRight.transform).anchoredPosition;
                if (bottomCenter) legacyBottomCenterPos = ((RectTransform)bottomCenter.transform).anchoredPosition;
            }

            SyncMode(force: true);
        }

        public void SetEditorialMode(bool active)
        {
            desiredActive = active;
            SyncMode(force: false);
        }

        public static ToastSettings CreateDefaultSettings()
        {
            var settings = ScriptableObject.CreateInstance<ToastSettings>();
            settings.hideFlags = HideFlags.HideAndDontSave;
            settings.ResetToDefaults();
            settings.ConfigureRuntime(
                maxVisibleCount: 5,
                maxQueuedCount: 12,
                intervalSeconds: 0f,
                itemSpacing: 64f,
                overflow: ToastOverflowPolicy.ReplaceLowestPriority,
                duplicate: ToastDuplicatePolicy.RefreshExisting,
                anchor: ToastAnchor.TopCenter,
                timings: new ToastAnimationTimings
                {
                    fadeInSeconds = 0.09f,
                    holdSeconds = 2.0f,
                    fadeOutSeconds = 0.18f,
                    moveSeconds = 0.12f
                });
            return settings;
        }

        public static ToastAnchorHoldOptions CreateTopCenterHoldOptions(
            ToastPriority maxSuppressedPriority = ToastPriority.Normal,
            EditorialHudTheme hudTheme = null) => new ToastAnchorHoldOptions
        {
            MaxSuppressedPriority = maxSuppressedPriority,
            MaxSuppressedSeverity = ToastSeverity.Warning,
            Mode = ToastAnchorHoldMode.DeferLatest,
            DeferredFreshnessSeconds = hudTheme != null ? hudTheme.DeferredFreshnessSeconds : 6f,
            HideNonPiercingVisible = true,
            PiercingOffset = Vector2.zero,
            PiercingSortingOrderOverride = hudTheme != null ? hudTheme.CriticalSortingOrder : 305
        };

        public static float ComputeTopCenterScreenY(Rect safe, bool mobile, bool shiftBelowComms, EditorialHudTheme hudTheme = null) =>
            EditorialHudCoord.ComputeTopCenterScreenY(safe, mobile, shiftBelowComms, hudTheme);

        public bool TryResolveAnchorPlacement(in ToastAnchorLayoutContext context, out ToastAnchorPlacement placement)
        {
            if (!appliedEditorialMode || !canvasRect)
            {
                placement = default;
                return false;
            }

            var activeTheme = Theme;
            bool mobile = activeTheme.EvaluateIsMobile();
            Camera cam = targetCanvas && targetCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? targetCanvas.worldCamera : null;
            Rect safe = cam && cam.pixelRect.width > 1f && cam.pixelRect.height > 1f
                ? cam.pixelRect
                : UnityEngine.Device.Screen.safeArea;
            if (safe.width <= 1f || safe.height <= 1f) safe = context.SafeArea;

            Vector2 anchored = context.BaseAnchoredPosition;
            if (context.Anchor == ToastAnchor.TopCenter)
            {
                float screenY = ComputeTopCenterScreenY(safe, mobile, context.HoldState.ShouldApplyPiercingLayout, activeTheme);
                float topOffset = mobile ? activeTheme.DefaultTopMobile : activeTheme.DefaultTopDesktop;
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, new Vector2(safe.center.x, screenY), cam, out var pt))
                    topOffset = Mathf.Max(18f, canvasRect.rect.yMax - pt.y);
                anchored = new Vector2(0f, -topOffset);
            }
            else if (context.Anchor == ToastAnchor.TopRight)
            {
                float rightScreen = safe.xMax - (mobile ? 176f : 32f);
                float? customRight = activeTheme.ResolveTopRightScreenX?.Invoke(safe, mobile);
                if (customRight.HasValue) rightScreen = Mathf.Min(rightScreen, customRight.Value);
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, new Vector2(rightScreen, safe.yMax - (mobile ? 106f : 98f)), cam, out var pt))
                    anchored = new Vector2(pt.x - canvasRect.rect.xMax, pt.y - canvasRect.rect.yMax);
            }
            else if (context.Anchor == ToastAnchor.BottomCenter &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, new Vector2(safe.center.x, safe.yMin + (mobile ? 36f : 44f)), cam, out var pt))
            {
                anchored = new Vector2(0f, Mathf.Max(24f, pt.y - canvasRect.rect.yMin));
            }

            bool hidden = context.HoldState.ShouldHideContainer;
            placement = new ToastAnchorPlacement(anchored, null, hidden ? 0f : 1f, !hidden);
            return true;
        }

        public void ShowToast(ToastHandle handle, string resolvedText, ToastStyle style, ToastAnimationTimings timings)
        {
            if (handle == null) return;
            RecordSnapshot(handle, resolvedText, style, timings);
            if (!OwnsAnchor(handle.Request.Anchor))
            {
                fallbackPresenter?.ShowToast(handle, resolvedText, style, timings);
                return;
            }
            PresentEditorial(handle, resolvedText, style, timings);
        }

        public void RefreshToast(ToastHandle handle, string resolvedText, ToastStyle style, ToastAnimationTimings timings)
        {
            if (handle == null) return;
            RecordSnapshot(handle, resolvedText, style, timings);
            if (!OwnsAnchor(handle.Request.Anchor))
            {
                if (byId.Remove(handle.Id, out var old)) ReleaseSlotItem(old);
                fallbackPresenter?.RefreshToast(handle, resolvedText, style, timings);
                return;
            }
            PresentEditorial(handle, resolvedText, style, timings);
        }

        public void DismissToast(ToastHandle handle, ToastDismissReason reason)
        {
            if (handle == null) return;
            snapshots.Remove(handle.Id);
            if (byId.Remove(handle.Id, out var item)) ReleaseSlotItem(item);
            else fallbackPresenter?.DismissToast(handle, reason);
        }

        public void RepositionToast(ToastHandle handle, int index, float spacing)
        {
            if (handle != null && !byId.ContainsKey(handle.Id))
                fallbackPresenter?.RepositionToast(handle, index, spacing);
        }

        public void ClearAll()
        {
            snapshots.Clear();
            ReleaseAllEditorialViews();
            fallbackPresenter?.ClearAll();
        }

        private void OnEnable()
        {
            Toast.Toast.Runtime.ToastDismissed += OnToastDismissed;
            SyncMode(force: true);
        }

        private void OnDisable()
        {
            Toast.Toast.Runtime.ToastDismissed -= OnToastDismissed;
            ReleaseAmbientHold(replay: false);
        }

        private void OnDestroy()
        {
            ReleaseAmbientHold(replay: false);
            ReleaseAllEditorialViews();
            for (int i = 0; i < ownedAssets.Count; i++)
            {
                if (!ownedAssets[i]) continue;
                if (Application.isPlaying) Destroy(ownedAssets[i]);
                else DestroyImmediate(ownedAssets[i]);
            }
            ownedAssets.Clear();
        }

        private void OnToastDismissed(ToastHandle handle, ToastDismissReason _)
        {
            if (handle != null) snapshots.Remove(handle.Id);
        }

        private void LateUpdate()
        {
            if (desiredActive != appliedEditorialMode) SyncMode(force: true);
            if (!appliedEditorialMode) return;

            var activeTheme = Theme;
            bool occupied = activeTheme.IsAmbientTopCenterOccupied != null && activeTheme.IsAmbientTopCenterOccupied();
            if (occupied && ambientTopCenterHold == null)
                ambientTopCenterHold = Toast.Toast.HoldAnchor(ToastAnchor.TopCenter, CreateTopCenterHoldOptions(ToastPriority.Normal, activeTheme));
            else if (!occupied && ambientTopCenterHold != null)
                ReleaseAmbientHold(replay: true);

            bool mobile = activeTheme.EvaluateIsMobile();
            float? commsBottom = activeTheme.ResolveCommsBottomY();
            if (!hasCachedMobile || mobile != cachedMobile || commsBottom != cachedCommsBottomY)
            {
                hasCachedMobile = true;
                cachedMobile = mobile;
                cachedCommsBottomY = commsBottom;
                fallbackPresenter?.RefreshAnchorLayouts(force: true);
            }

            TickEditorialSlots(Time.unscaledTime, Time.unscaledDeltaTime);
        }

        public void TickNow(float unscaledTime, float deltaTime) => TickEditorialSlots(unscaledTime, deltaTime);

        private void SyncMode(bool force)
        {
            if (!force && desiredActive == appliedEditorialMode) return;
            bool wasEnabled = appliedEditorialMode;
            appliedEditorialMode = desiredActive;
            var activeTheme = Theme;
            hasCachedMobile = true;
            cachedMobile = activeTheme.EvaluateIsMobile();

            if (!desiredActive)
            {
                ReleaseAmbientHold(replay: false);
                ReleaseAllEditorialViews();
                if (fallbackPresenter)
                {
                    if (wasEnabled && fallbackSettings) Toast.Toast.Configure(fallbackSettings, null, fallbackPresenter);
                    fallbackPresenter.SetLayoutProvider(null);
                    fallbackPresenter.SetBaseSortingOrder(LegacySortingOrder);
                }
                else if (targetCanvas) targetCanvas.sortingOrder = LegacySortingOrder;

                if (capturedLegacyPositions)
                {
                    if (topCenter) ((RectTransform)topCenter.transform).anchoredPosition = legacyTopCenterPos;
                    if (topRight) ((RectTransform)topRight.transform).anchoredPosition = legacyTopRightPos;
                    if (bottomCenter) ((RectTransform)bottomCenter.transform).anchoredPosition = legacyBottomCenterPos;
                }

                if (wasEnabled) MigrateActiveHandlesTo(fallbackPresenter);
                return;
            }

            if (!editorialSettings) editorialSettings = Track(CreateDefaultSettings());
            if (fallbackPresenter)
            {
                fallbackPresenter.ClearAll();
                fallbackPresenter.SetBaseSortingOrder(activeTheme.EditorialSortingOrder);
                fallbackPresenter.SetLayoutProvider(this);
                Toast.Toast.Configure(editorialSettings, null, this);
                fallbackPresenter.RefreshAnchorLayouts(force: true);
            }
            else
            {
                if (targetCanvas) targetCanvas.sortingOrder = activeTheme.EditorialSortingOrder;
                Toast.Toast.Configure(editorialSettings, null, this);
            }

            if (snapshots.Count > 0) MigrateActiveHandlesTo(this);
        }

        private void MigrateActiveHandlesTo(IToastPresenter target)
        {
            if (target == null || snapshots.Count == 0) return;
            float now = Time.unscaledTime;
            var list = new List<(ToastHandle Handle, string Text, ToastStyle Style, ToastAnimationTimings Timings, float ShownAt)>(snapshots.Values);
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                if (s.Handle == null || s.Handle.IsDismissed)
                {
                    snapshots.Remove(s.Handle != null ? s.Handle.Id : 0);
                    continue;
                }
                var t = s.Timings;
                if (!float.IsInfinity(t.holdSeconds))
                    t.holdSeconds = Mathf.Max(0.15f, t.holdSeconds - Mathf.Max(0f, now - s.ShownAt));
                target.ShowToast(s.Handle, s.Text, s.Style, t);
            }
        }

        private void PresentEditorial(ToastHandle handle, string text, ToastStyle style, ToastAnimationTimings timings)
        {
            Archetype kind = Classify(handle.Request);
            if (kind == Archetype.Milestone && mainSlot != null && mainSlot.Kind == Archetype.Critical && mainSlot.Handle != handle)
            {
                handle.Dismiss(ToastDismissReason.Overflow);
                return;
            }

            if (byId.TryGetValue(handle.Id, out var existing) && existing.Kind == kind)
            {
                BindSlotVisuals(existing, text, style, timings);
                TickEditorialSlots(Time.unscaledTime, 0f);
                return;
            }
            if (existing != null)
            {
                byId.Remove(handle.Id);
                ReleaseSlotItem(existing);
            }

            SlotItem prev = kind == Archetype.Telemetry
                ? telemetrySlot
                : (kind == Archetype.Milestone || kind == Archetype.Critical ? mainSlot : feedbackSlot);
            if (prev != null && prev.Handle != handle)
            {
                byId.Remove(prev.Handle.Id);
                var prevHandle = prev.Handle;
                ReleaseSlotItem(prev);
                if (!prevHandle.IsDismissed) prevHandle.Dismiss(ToastDismissReason.Replaced);
            }

            var container = kind == Archetype.Telemetry ? topRight : topCenter;
            if (!container) return;

            var item = CreateSlotItem(handle, kind, style, container.ItemRoot);
            byId[handle.Id] = item;
            if (kind == Archetype.Telemetry) telemetrySlot = item;
            else if (kind == Archetype.Milestone || kind == Archetype.Critical) mainSlot = item;
            else feedbackSlot = item;

            BindSlotVisuals(item, text, style, timings);
            TickEditorialSlots(Time.unscaledTime, 0f);
        }

        private SlotItem CreateSlotItem(ToastHandle handle, Archetype kind, ToastStyle style, RectTransform parent)
        {
            var activeTheme = Theme;
            var go = new GameObject($"Editorial_{kind}", typeof(RectTransform), typeof(CanvasGroup), typeof(ToastItemView));
            go.SetActive(false);
            go.layer = parent.gameObject.layer;
            var root = (RectTransform)go.transform;
            root.SetParent(parent, false);
            root.anchorMin = root.anchorMax = root.pivot = kind == Archetype.Telemetry ? Vector2.one : new Vector2(0.5f, 1f);
            root.localScale = Vector3.one;

            var plate = new GameObject("Plate", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            plate.gameObject.layer = go.layer;
            plate.transform.SetParent(root, false);
            plate.raycastTarget = false;
            SetStretch(plate.rectTransform, 0f, 0f, 0f);
            var shader = hudShader ? hudShader : (hudShader = EditorialHudShader.Load());
            Material mat = shader && shader.isSupported ? new Material(shader) { hideFlags = HideFlags.HideAndDontSave } : null;
            if (mat)
            {
                mat.SetFloat(EditorialHudShader.PropMode, EditorialHudShader.ModeHudPlate);
                plate.material = mat;
                plate.color = Color.white;
            }
            else
            {
                plate.color = activeTheme.InkSurface;
            }

            Image iconImg = null;
            if (handle.Request.Icon != null || style.Icon != null)
            {
                iconImg = new GameObject("Icon", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                iconImg.gameObject.layer = go.layer;
                iconImg.transform.SetParent(root, false);
                iconImg.preserveAspect = true;
                iconImg.raycastTarget = false;
                var ir = iconImg.rectTransform;
                ir.anchorMin = ir.anchorMax = ir.pivot = new Vector2(0f, 0.5f);
                ir.sizeDelta = new Vector2(24f, 24f);
            }

            var tmp = new GameObject("Alert Text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            tmp.gameObject.layer = go.layer;
            tmp.transform.SetParent(root, false);
            tmp.raycastTarget = false;
            activeTheme.ApplyFont?.Invoke(tmp);
            if (kind == Archetype.Telemetry && mat)
            {
                mat.SetVector(EditorialHudShader.PropEdgeParams, new Vector4(TelemetryLeft, TelemetryRight, 0f, 0f));
                tmp.OnPreRenderText += info => AlignTelemetryNode(tmp, info, mat);
            }

            var cg = go.GetComponent<CanvasGroup>();
            cg.blocksRaycasts = cg.interactable = false;
            var view = go.GetComponent<ToastItemView>();
            view.Configure(cg, null, null, iconImg, tmp, null);
            go.SetActive(true);

            return new SlotItem
            {
                Handle = handle,
                Kind = kind,
                ShownAt = Time.unscaledTime,
                View = view,
                Root = root,
                Icon = iconImg,
                Mat = mat,
                Label = tmp
            };
        }

        private static float Even(float pixels) => 2f * Mathf.Ceil(pixels * 0.5f);

        private static void AlignTelemetryNode(TMP_Text label, TMP_TextInfo info, Material mat)
        {
            if (!mat) return;
            float edge = float.NegativeInfinity;
            for (int i = 0; i < info.characterCount; i++)
            {
                ref readonly var glyph = ref info.characterInfo[i];
                if (glyph.isVisible) edge = Mathf.Max(edge, Mathf.Max(glyph.topRight.x, glyph.bottomRight.x));
            }
            if (float.IsNegativeInfinity(edge)) return;
            float inset = Mathf.Max(0f, Mathf.Round(label.rectTransform.rect.xMax - edge));
            mat.SetVector(EditorialHudShader.PropEdgeParams, new Vector4(TelemetryLeft, TelemetryRight, inset, 0f));
        }

        private void BindSlotVisuals(SlotItem item, string text, ToastStyle style, ToastAnimationTimings timings)
        {
            var activeTheme = Theme;
            bool mobile = activeTheme.EvaluateIsMobile();
            bool title = item.Kind == Archetype.Milestone;
            bool critical = item.Kind == Archetype.Critical;
            bool quiet = item.Kind == Archetype.Telemetry;
            var request = item.Handle.Request;
            if (critical && request.Duration < 0f) timings.holdSeconds = 3.2f;
            item.View.Show(item.Handle, text, style, timings);

            var tmp = item.Label;
            tmp.enableAutoSizing = false;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.fontStyle = title ? FontStyles.Bold : FontStyles.Normal;
            tmp.color = quiet ? (Color)activeTheme.InkTelemetry : (Color)activeTheme.InkIvory;
            tmp.alignment = title ? TextAlignmentOptions.Midline : quiet ? TextAlignmentOptions.MidlineRight : TextAlignmentOptions.MidlineLeft;
            tmp.fontSize = item.Kind switch
            {
                Archetype.Milestone => mobile ? 35f : 39f,
                Archetype.Telemetry => mobile ? 19f : 20f,
                Archetype.Critical => mobile ? 25f : 27f,
                _ => mobile ? 23f : 25f
            };
            tmp.characterSpacing = title ? 10f : quiet ? 0.6f : 1.6f;
            tmp.lineSpacing = 3f;

            bool icon = item.Icon && item.Icon.sprite;
            float mark = icon ? 34f : 0f;
            float left = title ? mark : quiet ? TelemetryLeft + mark : critical ? 74f : 58f;
            float right = title ? 0f : quiet ? TelemetryRight : critical ? 56f : 42f;
            float maxWidth = item.Kind switch
            {
                Archetype.Milestone => mobile ? 404f : 460f,
                Archetype.Telemetry => (mobile ? 428f : 394f) + TelemetryLeft + TelemetryRight,
                Archetype.Critical => mobile ? 740f : 800f,
                _ => mobile ? 580f : 640f
            };
            float available = maxWidth - left - right;
            string message = tmp.text ?? string.Empty;
            Vector2 pref = tmp.GetPreferredValues(message);
            float textWidth = Mathf.Min(available, Even(pref.x + 4f));
            if (pref.x > available) pref = tmp.GetPreferredValues(message, available, Mathf.Infinity);
            float w = left + textWidth + right;
            float h = Even(pref.y + (title ? 36f : quiet ? 16f : critical ? 24f : 18f));
            float titleHalf = w * 0.5f;
            if (title)
            {
                float wing = mobile ? 134f : 154f;
                w += 2f * wing;
                h = Mathf.Max(h, mobile ? 82f : 88f);
                left += wing;
                right += wing;
            }
            else if (!quiet)
            {
                h = Mathf.Max(h, critical ? 66f : 54f);
            }

            item.Root.sizeDelta = item.Size = new Vector2(w, h);
            SetStretch(tmp.rectTransform, left, right, 0f);
            if (title) tmp.rectTransform.anchoredPosition += Vector2.down * 4f;
            if (icon)
            {
                float x = title ? left - mark : quiet ? TelemetryLeft - 4f : critical ? 20f : 13f;
                item.Icon.rectTransform.anchoredPosition = new Vector2(x, title ? -4f : 0f);
            }
            if (!item.Mat) return;

            bool warning = request.Severity == ToastSeverity.Warning;
            bool success = request.Severity == ToastSeverity.Success;
            Color accent = item.Kind switch
            {
                Archetype.Milestone => activeTheme.Champagne,
                Archetype.Critical => activeTheme.CriticalRed,
                Archetype.Telemetry => activeTheme.InfoSilver,
                _ => warning ? (Color)activeTheme.WarningAmber : success ? (Color)activeTheme.Champagne : (Color)activeTheme.InfoSilver
            };
            item.Mat.SetVector(EditorialHudShader.PropSize, new Vector4(w, h, 0f, (float)item.Kind));
            item.Mat.SetColor(EditorialHudShader.PropColorA, activeTheme.InkSurface);
            item.Mat.SetColor(EditorialHudShader.PropAccentTop, accent);
            item.Mat.SetColor(EditorialHudShader.PropAccentBottom, activeTheme.InkIvory);
            if (!quiet)
                item.Mat.SetVector(EditorialHudShader.PropEdgeParams, new Vector4(titleHalf, warning ? 1f : success ? 2f : 0f, icon ? 1f : 0f, 0f));
        }

        private void TickEditorialSlots(float now, float dt)
        {
            bool mainVisible = SyncHoldVisibility(mainSlot, false);
            bool feedbackVisible = SyncHoldVisibility(feedbackSlot, mainVisible && mainSlot.Kind == Archetype.Critical);
            if (mainVisible) Animate(mainSlot, now);
            if (feedbackVisible)
            {
                feedbackSlot.CurrentY = mainVisible
                    ? -(mainSlot.Size.y + Theme.SlotGapPx)
                    : feedbackSlot.CurrentY * Mathf.Exp(-24f * dt);
                if (feedbackSlot.CurrentY > -0.1f) feedbackSlot.CurrentY = 0f;
                Animate(feedbackSlot, now);
            }
            if (SyncHoldVisibility(telemetrySlot, false)) Animate(telemetrySlot, now);
        }

        private static void Animate(SlotItem item, float now)
        {
            float age = Mathf.Max(0f, now - item.ShownAt);
            float open = Mathf.SmoothStep(0f, 1f, age / (item.Kind == Archetype.Milestone ? 0.32f : 0.21f));
            float settle = item.Kind == Archetype.Callout ? -8f * (1f - open) * (1f - open) : 0f;
            item.Root.anchoredPosition = new Vector2(settle, item.CurrentY);
            if (!item.Mat || item.Settled) return;
            item.Mat.SetVector(EditorialHudShader.PropSignalParams, new Vector4(now, 1f - open, open, 0f));
            item.Settled = open >= 1f && item.Kind != Archetype.Telemetry;
        }

        private static bool SyncHoldVisibility(SlotItem slot, bool suppressByCritical)
        {
            if (slot == null || !slot.Root) return false;
            bool hide = suppressByCritical || Toast.Toast.Runtime.IsRequestSuppressedByHold(slot.Handle.Request);
            if (slot.Root.gameObject.activeSelf == hide) slot.Root.gameObject.SetActive(!hide);
            return !hide;
        }

        private void ReleaseSlotItem(SlotItem item)
        {
            if (item == null) return;
            if (mainSlot == item) mainSlot = null;
            if (feedbackSlot == item) feedbackSlot = null;
            if (telemetrySlot == item) telemetrySlot = null;
            if (item.Mat)
            {
                if (Application.isPlaying) Destroy(item.Mat);
                else DestroyImmediate(item.Mat);
            }
            if (item.View) item.View.DismissImmediate();
        }

        private void ReleaseAllEditorialViews()
        {
            var items = new List<SlotItem>(byId.Values);
            byId.Clear();
            mainSlot = feedbackSlot = telemetrySlot = null;
            for (int i = 0; i < items.Count; i++) ReleaseSlotItem(items[i]);
        }

        private void RecordSnapshot(ToastHandle h, string txt, ToastStyle st, ToastAnimationTimings tm) =>
            snapshots[h.Id] = (h, txt, st, tm, Time.unscaledTime);

        private static bool OwnsAnchor(ToastAnchor anchor) =>
            anchor == ToastAnchor.TopCenter || anchor == ToastAnchor.TopRight;

        private Archetype Classify(ToastRequest request)
        {
            if (request.Anchor == ToastAnchor.TopRight) return Archetype.Telemetry;
            if (request.Severity == ToastSeverity.Error || request.Severity == ToastSeverity.Critical) return Archetype.Critical;
            if (Theme.IsMilestoneRequest != null && Theme.IsMilestoneRequest(request)) return Archetype.Milestone;
            if (string.Equals(request.GroupKey, "milestone", StringComparison.OrdinalIgnoreCase)) return Archetype.Milestone;
            return Archetype.Callout;
        }

        private static void SetStretch(RectTransform rt, float l, float r, float v)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(l, v);
            rt.offsetMax = new Vector2(-r, -v);
            rt.localScale = Vector3.one;
        }

        private void ReleaseAmbientHold(bool replay)
        {
            var hold = ambientTopCenterHold;
            ambientTopCenterHold = null;
            if (hold == null) return;
            if (replay) hold.Dispose();
            else hold.Cancel();
        }

        private T Track<T>(T asset) where T : UnityEngine.Object
        {
            if (asset) ownedAssets.Add(asset);
            return asset;
        }
    }
}
