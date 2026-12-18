using System;
using System.Collections;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Feedback
{
    public sealed partial class DefaultFeedbackPanelView
    {
        public bool TryAddAttachment(string path) =>
            TryAddAttachment(path, ownedByDraft: false, isInGameScreenshot: false, isAutoCaptureOnOpen: false);

        internal bool TryAddAttachment(
            string path,
            bool ownedByDraft,
            bool isInGameScreenshot = false,
            bool isAutoCaptureOnOpen = false)
        {
            if (IsBusy || string.IsNullOrWhiteSpace(path) || _attachments.Count >= _configuration.AttachmentLimit)
                return false;
            if (_attachments.Contains(path, StringComparer.OrdinalIgnoreCase))
                return false;

            _attachments.Add(path);
            if (ownedByDraft)
            {
                _ownedTempFiles.Add(path);
                FeedbackScreenshotService.RegisterActiveManagedFile(path);
            }
            if (isInGameScreenshot)
                _inGameCapturedPaths.Add(path);
            if (isAutoCaptureOnOpen)
                _autoCapturedPaths.Add(path);

            RebuildAttachmentPreviews();
            return true;
        }

        private IFeedbackAttachmentPicker ResolveAttachmentPicker()
        {
            if (_configuration.AttachmentPicker != null)
                return _configuration.AttachmentPicker;
            if (_configuration.EnableNativeFilePicker && FeedbackNativeAttachmentPicker.IsAvailableOnCurrentPlatform())
                return FeedbackNativeAttachmentPicker.Default;
            return null;
        }

        private void UpdateAttachmentsHeaderText()
        {
            if (_attachmentsLabel == null)
                return;

            string baseText = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AttachmentsLabel, Language);
            _attachmentsLabel.text = $"{baseText} {_attachments.Count}/{_configuration.AttachmentLimit}";
        }

        private void HandleAddSlotClicked()
        {
            if (IsBusy || _isPicking || _attachments.Count >= _configuration.AttachmentLimit)
                return;

            if (ResolveAttachmentPicker() != null)
            {
                PickAttachments();
            }
            else if (_configuration.EnableInGameScreenshot && FeedbackScreenshotService.CanCaptureScreen())
            {
                StartCoroutine(CaptureScreenshotRoutine(isSilentAutoCapture: false));
            }
        }

        internal bool AttachCapturedFrame(
            FeedbackScreenshotService.FeedbackCapturedFrame frame,
            bool isAutoCaptureOnOpen)
        {
            if (frame == null)
                return false;

            string path = frame.FilePath;
            bool canAdd = !IsBusy &&
                          !string.IsNullOrWhiteSpace(path) &&
                          _attachments.Count < _configuration.AttachmentLimit &&
                          !_attachments.Contains(path, StringComparer.OrdinalIgnoreCase);
            if (!canAdd)
            {
                if (frame.PendingEncode != null)
                {
                    frame.PendingEncode.CancelAndCleanup();
                    FeedbackScreenshotService.UnregisterActiveManagedFile(frame.PendingEncode.TargetPath);
                }
                else if (!string.IsNullOrEmpty(path))
                {
                    FeedbackScreenshotService.DeleteManagedCapture(path);
                }

                if (frame.PreviewTexture != null)
                    FeedbackScreenshotService.DestroyTextureSafe(frame.PreviewTexture);
                return false;
            }

            _attachments.Add(path);
            _ownedTempFiles.Add(path);
            _inGameCapturedPaths.Add(path);
            if (isAutoCaptureOnOpen)
                _autoCapturedPaths.Add(path);

            if (frame.PreviewTexture != null)
            {
                if (_previewCache.TryGetValue(path, out Texture2D oldPreview) && oldPreview != null)
                    FeedbackScreenshotService.DestroyTextureSafe(oldPreview);
                _previewCache[path] = frame.PreviewTexture;
            }

            if (frame.PendingEncode != null)
            {
                if (frame.PendingEncode.NeedsMainThreadFallback)
                    frame.PendingEncode.CompleteMainThreadFallbackIfNeeded();

                if (!frame.PendingEncode.IsCompleted)
                {
                    _pendingEncodes[path] = frame.PendingEncode;
                }
                else if (frame.PendingEncode.Succeeded)
                {
                    _fileSizeCache[path] = frame.PendingEncode.ByteSize;
                }
                else
                {
                    _attachments.Remove(path);
                    _ownedTempFiles.Remove(path);
                    _inGameCapturedPaths.Remove(path);
                    _autoCapturedPaths.Remove(path);
                    ReleaseCachedPreview(path);
                    FeedbackScreenshotService.UnregisterActiveManagedFile(path);
                    FeedbackScreenshotService.DeleteManagedCapture(path);
                    return false;
                }
            }

            RebuildAttachmentPreviews();
            return true;
        }

        private void PollPendingEncodes()
        {
            if (_pendingEncodes.Count == 0)
                return;

            _completedEncodeScratch.Clear();
            foreach (var pair in _pendingEncodes)
            {
                FeedbackScreenshotService.FeedbackPendingEncode encode = pair.Value;
                if (encode == null)
                {
                    _completedEncodeScratch.Add(pair.Key);
                    continue;
                }

                if (encode.NeedsMainThreadFallback)
                    encode.CompleteMainThreadFallbackIfNeeded();

                if (encode.IsCompleted || encode.IsCancelled)
                    _completedEncodeScratch.Add(pair.Key);
            }

            if (_completedEncodeScratch.Count == 0)
                return;

            bool needsRebuild = false;
            for (int i = 0; i < _completedEncodeScratch.Count; i++)
            {
                string path = _completedEncodeScratch[i];
                if (!_pendingEncodes.TryGetValue(path, out FeedbackScreenshotService.FeedbackPendingEncode encode))
                    continue;

                if (encode != null && encode.Succeeded && !encode.IsCancelled && File.Exists(path))
                {
                    _pendingEncodes.Remove(path);
                    _fileSizeCache[path] = encode.ByteSize;
                    if (_attachmentCaptions.TryGetValue(path, out TMP_Text capText) && capText != null)
                        capText.text = FormatAttachmentCaption(path, encode.ByteSize);
                }
                else if (_inFlightSubmissionOwnedFiles.Contains(path))
                {
                    // Keep the failed encode record until in-flight submission releases ownership so retry never sees a stale path.
                    continue;
                }
                else
                {
                    _pendingEncodes.Remove(path);
                    if (_attachments.Remove(path))
                    {
                        _ownedTempFiles.Remove(path);
                        _inGameCapturedPaths.Remove(path);
                        _autoCapturedPaths.Remove(path);
                        ReleaseCachedPreview(path);
                        FeedbackScreenshotService.UnregisterActiveManagedFile(path);
                        FeedbackScreenshotService.DeleteManagedCapture(path);
                        needsRebuild = true;
                    }
                }
            }

            _completedEncodeScratch.Clear();
            if (needsRebuild)
                RebuildAttachmentPreviews();
        }

        private void PruneMissingSubmittedAttachments(FeedbackScreenshotService.FeedbackPendingEncode[] encodesSnapshot)
        {
            if (encodesSnapshot == null || encodesSnapshot.Length == 0)
                return;

            bool needsRebuild = false;
            for (int i = 0; i < encodesSnapshot.Length; i++)
            {
                FeedbackScreenshotService.FeedbackPendingEncode encode = encodesSnapshot[i];
                if (encode == null || string.IsNullOrEmpty(encode.TargetPath))
                    continue;

                // Preserve still-running encodes so the user can retry once encoding finishes.
                if (!encode.IsCompleted && !encode.IsCancelled)
                    continue;

                string path = encode.TargetPath;
                if (_inFlightSubmissionOwnedFiles.Contains(path))
                    continue;

                bool valid = encode.Succeeded && !encode.IsCancelled && File.Exists(path);
                if (valid)
                    continue;

                _pendingEncodes.Remove(path);
                if (_attachments.Remove(path))
                {
                    _ownedTempFiles.Remove(path);
                    _inGameCapturedPaths.Remove(path);
                    _autoCapturedPaths.Remove(path);
                    ReleaseCachedPreview(path);
                    FeedbackScreenshotService.UnregisterActiveManagedFile(path);
                    FeedbackScreenshotService.DeleteManagedCapture(path);
                    needsRebuild = true;
                }
            }

            if (needsRebuild)
                RebuildAttachmentPreviews();
        }

        private IEnumerator CaptureScreenshotRoutine(bool isSilentAutoCapture)
        {
            // Keep inputs & raycasts immediately responsive on frame 0 during silent open auto-capture.
            if (!isSilentAutoCapture)
            {
                _isCapturing = true;
                UpdateControlsInteractable();
            }

            bool wantAttach;
            bool wantBackdrop;
            if (isSilentAutoCapture)
            {
                ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out wantAttach, out wantBackdrop);
            }
            else
            {
                wantAttach = _configuration.EnableInGameScreenshot && _attachments.Count < _configuration.AttachmentLimit;
                wantBackdrop = false;
            }

            if (!wantAttach && !wantBackdrop)
            {
                if (!isSilentAutoCapture)
                {
                    _isCapturing = false;
                    UpdateControlsInteractable();
                }
                yield break;
            }

            int captureGen = _draftGeneration;

            // Hide ONLY our own feedback CanvasGroup via alpha so shared host game HUD canvases are never disabled.
            CanvasGroup ownGroup = GetComponent<CanvasGroup>();
            FeedbackScreenshotService.FeedbackCapturedFrame captured = null;
            yield return FeedbackScreenshotService.CaptureFrameHidingCanvasGroup(
                ownGroup,
                frame => captured = frame,
                buildBlurredBackdrop: wantBackdrop,
                blurStrength: _theme != null ? _theme.BackdropBlurStrength : 0.42f,
                desaturate: _theme != null ? _theme.BackdropDesaturation : 0.62f,
                saveToFile: wantAttach);

            if (!isSilentAutoCapture)
                _isCapturing = false;

            if (!this || !gameObject || captureGen != _draftGeneration)
            {
                if (captured != null)
                {
                    FeedbackScreenshotService.DestroyTextureSafe(captured.BlurredBackdrop);
                    FeedbackScreenshotService.DestroyTextureSafe(captured.PreviewTexture);
                    if (captured.PendingEncode != null)
                    {
                        captured.PendingEncode.CancelAndCleanup();
                        FeedbackScreenshotService.UnregisterActiveManagedFile(captured.PendingEncode.TargetPath);
                    }
                    else if (!string.IsNullOrEmpty(captured.FilePath))
                    {
                        FeedbackScreenshotService.DeleteManagedCapture(captured.FilePath);
                    }
                }
                yield break;
            }

            if (captured != null)
            {
                if (captured.BlurredBackdrop != null)
                    ApplyBackdropTexture(captured.BlurredBackdrop);

                if (wantAttach && !string.IsNullOrEmpty(captured.FilePath))
                {
                    if (!isSilentAutoCapture)
                        FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Capture);
                    AttachCapturedFrame(captured, isAutoCaptureOnOpen: isSilentAutoCapture);
                }
                else if (captured.PreviewTexture != null)
                {
                    FeedbackScreenshotService.DestroyTextureSafe(captured.PreviewTexture);
                }
            }

            if (!isSilentAutoCapture)
                UpdateControlsInteractable();
        }

        private void PickAttachments()
        {
            IFeedbackAttachmentPicker picker = ResolveAttachmentPicker();
            if (IsBusy || _isPicking || picker == null)
                return;

            int remaining = _configuration.AttachmentLimit - _attachments.Count;
            if (remaining <= 0)
                return;

            _isPicking = true;
            int pickGeneration = _draftGeneration;
            bool completedOnce = false;
            UpdateControlsInteractable();

            try
            {
                picker.PickAttachments(remaining, selected =>
                {
                    if (completedOnce)
                        return;
                    completedOnce = true;

                    if (!this || !gameObject || pickGeneration != _draftGeneration)
                    {
                        DeleteUnmanagedOrRejectedStagingFiles(selected, keepExistingAttachments: false);
                        return;
                    }

                    _isPicking = false;
                    if (IsBusy || selected == null)
                    {
                        DeleteUnmanagedOrRejectedStagingFiles(selected, keepExistingAttachments: true);
                        UpdateControlsInteractable();
                        return;
                    }

                    foreach (string path in selected)
                    {
                        if (string.IsNullOrWhiteSpace(path))
                            continue;
                        bool isManaged = FeedbackScreenshotService.IsManagedCapturePath(path);
                        bool alreadyAttached = _attachments.Contains(path, StringComparer.OrdinalIgnoreCase);
                        if (_attachments.Count >= _configuration.AttachmentLimit || alreadyAttached)
                        {
                            if (isManaged && !alreadyAttached)
                                FeedbackScreenshotService.DeleteManagedCapture(path);
                            continue;
                        }

                        _attachments.Add(path);
                        if (isManaged)
                        {
                            // Staged gallery photos are temp-owned for deletion, NOT marked as in-game screenshots.
                            _ownedTempFiles.Add(path);
                            FeedbackScreenshotService.RegisterActiveManagedFile(path);
                        }
                    }

                    RebuildAttachmentPreviews();
                    UpdateControlsInteractable();
                });
            }
            catch (Exception ex)
            {
                _isPicking = false;
                Debug.LogWarning($"[ZeroEngine.Feedback] AttachmentPicker threw {ex.GetType().Name}");
                UpdateControlsInteractable();
            }
        }

        private void DeleteUnmanagedOrRejectedStagingFiles(string[] paths, bool keepExistingAttachments)
        {
            if (paths == null || paths.Length == 0)
                return;

            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (!FeedbackScreenshotService.IsManagedCapturePath(path))
                    continue;
                if (keepExistingAttachments && _attachments.Contains(path, StringComparer.OrdinalIgnoreCase))
                    continue;
                FeedbackScreenshotService.DeleteManagedCapture(path);
            }
        }

        private void RemoveAttachmentByPath(string path)
        {
            if (IsBusy || _isPicking || string.IsNullOrEmpty(path))
                return;

            int index = _attachments.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return;

            string removed = _attachments[index];
            _attachments.RemoveAt(index);
            _inGameCapturedPaths.Remove(removed);
            _autoCapturedPaths.Remove(removed);

            if (_pendingEncodes.TryGetValue(removed, out FeedbackScreenshotService.FeedbackPendingEncode pending))
            {
                _pendingEncodes.Remove(removed);
                pending?.CancelAndCleanup();
            }

            if (_ownedTempFiles.Remove(removed))
            {
                FeedbackScreenshotService.UnregisterActiveManagedFile(removed);
                FeedbackScreenshotService.DeleteManagedCapture(removed);
            }

            ReleaseCachedPreview(removed);
            FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Click);
            RebuildAttachmentPreviews();
        }

        private float ComputeTileWidth()
        {
            float panelW = _panelRect != null && _panelRect.sizeDelta.x > 0f
                ? _panelRect.sizeDelta.x
                : DefaultPanelWidth;
            float contentW = Mathf.Max(260f, panelW - 56f);
            return Mathf.Clamp(Mathf.Floor((contentW - 28f) / 3f), 116f, 218f);
        }

        private void RebuildAttachmentPreviews()
        {
            UpdateAttachmentsHeaderText();
            _attachmentButton = null;
            _removeButtons.Clear();
            _attachmentCaptions.Clear();

            if (_attachmentSummary != null)
            {
                _attachmentSummary.text = _attachments.Count == 0
                    ? string.Empty
                    : string.Join(" · ", _attachments.Select(Path.GetFileName));
            }

            if (_attachmentGrid == null)
                return;

            for (int i = _attachmentGrid.childCount - 1; i >= 0; i--)
            {
                GameObject child = _attachmentGrid.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }

            float tileW = ComputeTileWidth();
            float tileH = Mathf.Round(tileW * 9f / 16f);
            var gridLe = _attachmentGrid.GetComponent<LayoutElement>();
            if (gridLe != null)
                gridLe.preferredHeight = tileH + 28f;

            TMP_FontAsset font = FeedbackVisualResources.ResolveFont(_theme, Language);
            for (int i = 0; i < _attachments.Count; i++)
                CreateThumbnailItem(_attachmentGrid, _attachments[i], i, tileW, tileH, font);

            bool canAddMore = _attachments.Count < _configuration.AttachmentLimit &&
                              (ResolveAttachmentPicker() != null || _configuration.EnableInGameScreenshot);
            if (canAddMore)
                _attachmentButton = CreateAddSlotTile(_attachmentGrid, tileW, tileH, font);

            UpdateControlsInteractable();
            ApplyFeatureVisibility();
        }

        private Button CreateAddSlotTile(RectTransform parent, float tileW, float tileH, TMP_FontAsset font)
        {
            RectTransform item = CreateRect("AddAttachmentSlot", parent);
            var itemLayout = item.gameObject.AddComponent<VerticalLayoutGroup>();
            itemLayout.spacing = 6f;
            itemLayout.childControlWidth = true;
            itemLayout.childControlHeight = true;
            itemLayout.childForceExpandWidth = true;
            itemLayout.childForceExpandHeight = false;

            var itemLe = item.gameObject.AddComponent<LayoutElement>();
            itemLe.minWidth = tileW;
            itemLe.preferredWidth = tileW;
            itemLe.flexibleWidth = 0f;

            RectTransform tile = CreateRect("AddAttachment", item);
            var tileBg = tile.gameObject.AddComponent<Image>();
            tileBg.sprite = FeedbackVisualResources.RoundedFill4;
            tileBg.type = Image.Type.Sliced;
            tileBg.color = Color.white;
            tile.gameObject.AddComponent<LayoutElement>().preferredHeight = tileH;

            FeedbackHistoryCardBuilder.AddBorderOverlay(tile, FeedbackVisualResources.RoundedBorder4, _theme.BorderColor);

            var btn = tile.gameObject.AddComponent<Button>();
            btn.targetGraphic = tileBg;
            Color tileNormal = Color.Lerp(_theme.InputColor, _theme.SurfaceColor, 0.48f);
            btn.colors = new ColorBlock
            {
                normalColor = tileNormal,
                highlightedColor = _theme.SurfaceColor,
                pressedColor = Color.Lerp(_theme.SurfaceColor, Color.black, 0.12f),
                selectedColor = _theme.SurfaceColor,
                disabledColor = new Color(tileNormal.r, tileNormal.g, tileNormal.b, 0.45f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            tileBg.CrossFadeColor(tileNormal, 0f, ignoreTimeScale: true, useAlpha: true);
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            btn.onClick.AddListener(HandleAddSlotClicked);

            RectTransform plusRect = CreateRect("PlusIcon", tile);
            plusRect.anchorMin = plusRect.anchorMax = new Vector2(0.5f, 0.5f);
            plusRect.sizeDelta = new Vector2(26f, 26f);
            var plusImg = plusRect.gameObject.AddComponent<Image>();
            plusImg.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Plus);
            plusImg.color = _theme.MutedTextColor;
            plusImg.raycastTarget = false;

            string caption = ResolveAttachmentPicker() != null
                ? FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AddImage, Language)
                : FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.CaptureScreenshot, Language);
            TMP_Text capText = CreateText("Caption", item, font, 12.5f, _theme.MutedTextColor, TextAlignmentOptions.MidlineLeft);
            capText.textWrappingMode = TextWrappingModes.NoWrap;
            capText.overflowMode = ResolveEllipsisOverflowMode(font);
            capText.text = caption;
            capText.gameObject.AddComponent<LayoutElement>().preferredHeight = 22f;

            return btn;
        }

        private void CreateThumbnailItem(
            RectTransform parent,
            string path,
            int index,
            float tileW,
            float tileH,
            TMP_FontAsset font)
        {
            RectTransform item = CreateRect("Thumbnail_" + index, parent);
            var itemLayout = item.gameObject.AddComponent<VerticalLayoutGroup>();
            itemLayout.spacing = 6f;
            itemLayout.childControlWidth = true;
            itemLayout.childControlHeight = true;
            itemLayout.childForceExpandWidth = true;
            itemLayout.childForceExpandHeight = false;

            var itemLe = item.gameObject.AddComponent<LayoutElement>();
            itemLe.minWidth = tileW;
            itemLe.preferredWidth = tileW;
            itemLe.flexibleWidth = 0f;

            RectTransform frame = CreateRect("Frame", item);
            var frameBg = frame.gameObject.AddComponent<Image>();
            frameBg.sprite = FeedbackVisualResources.RoundedFill4;
            frameBg.type = Image.Type.Sliced;
            frameBg.color = _theme.InputColor;
            frameBg.raycastTarget = false;
            frame.gameObject.AddComponent<LayoutElement>().preferredHeight = tileH;

            RectTransform maskRoot = CreateRect("PreviewMask", frame);
            Stretch(maskRoot, new Vector2(1f, 1f), new Vector2(-1f, -1f));
            maskRoot.gameObject.AddComponent<RectMask2D>();

            Texture2D preview = GetOrLoadPreviewTexture(path, out long byteSize);
            if (preview != null)
            {
                RectTransform rawRect = CreateRect("PreviewImage", maskRoot);
                Stretch(rawRect);
                var raw = rawRect.gameObject.AddComponent<RawImage>();
                raw.texture = preview;
                raw.raycastTarget = false;
                var fitter = rawRect.gameObject.AddComponent<AspectRatioFitter>();
                fitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
                fitter.aspectRatio = preview.height > 0 ? preview.width / (float)preview.height : 16f / 9f;
            }
            else
            {
                RectTransform fallbackIcon = CreateRect("FallbackIcon", maskRoot);
                fallbackIcon.anchorMin = fallbackIcon.anchorMax = new Vector2(0.5f, 0.5f);
                fallbackIcon.sizeDelta = new Vector2(24f, 24f);
                var img = fallbackIcon.gameObject.AddComponent<Image>();
                img.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Image);
                img.color = _theme.MutedTextColor;
                img.raycastTarget = false;
            }

            // 40x40 invisible touch hit area framing the crisp 22x22 visual × badge in the top-right corner
            RectTransform removeHit = CreateRect("RemoveButton", frame);
            removeHit.anchorMin = removeHit.anchorMax = new Vector2(1f, 1f);
            removeHit.pivot = new Vector2(1f, 1f);
            removeHit.sizeDelta = new Vector2(40f, 40f);
            removeHit.anchoredPosition = Vector2.zero;
            var hitImg = removeHit.gameObject.AddComponent<Image>();
            hitImg.color = Color.clear;

            RectTransform badgeRect = CreateRect("VisualBadge", removeHit);
            badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(1f, 1f);
            badgeRect.pivot = new Vector2(1f, 1f);
            badgeRect.sizeDelta = new Vector2(22f, 22f);
            badgeRect.anchoredPosition = new Vector2(-6f, -6f);

            var remBg = badgeRect.gameObject.AddComponent<Image>();
            remBg.sprite = FeedbackVisualResources.RoundedFill4;
            remBg.type = Image.Type.Sliced;
            remBg.color = Color.white;
            remBg.raycastTarget = false;

            var remBtn = removeHit.gameObject.AddComponent<Button>();
            remBtn.targetGraphic = remBg;
            Color remBase = new Color(0.055f, 0.055f, 0.063f, 0.84f);
            remBtn.colors = new ColorBlock
            {
                normalColor = remBase,
                highlightedColor = new Color(0.14f, 0.14f, 0.16f, 0.96f),
                pressedColor = Color.black,
                selectedColor = new Color(0.14f, 0.14f, 0.16f, 0.96f),
                disabledColor = new Color(remBase.r, remBase.g, remBase.b, 0.35f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            remBg.CrossFadeColor(remBase, 0f, ignoreTimeScale: true, useAlpha: true);
            string capturedPath = path;
            remBtn.onClick.AddListener(() => RemoveAttachmentByPath(capturedPath));
            _removeButtons.Add(remBtn);

            RectTransform xRect = CreateRect("XIcon", badgeRect);
            xRect.anchorMin = xRect.anchorMax = new Vector2(0.5f, 0.5f);
            xRect.sizeDelta = new Vector2(9f, 9f);
            var xImg = xRect.gameObject.AddComponent<Image>();
            xImg.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Close);
            xImg.color = new Color(0.92f, 0.92f, 0.94f, 1f);
            xImg.raycastTarget = false;

            FeedbackHistoryCardBuilder.AddBorderOverlay(frame, FeedbackVisualResources.RoundedBorder4, _theme.BorderColor);

            string infoText = FormatAttachmentCaption(path, byteSize);
            TMP_Text capText = CreateText("Caption", item, font, 12.5f, _theme.MutedTextColor, TextAlignmentOptions.MidlineLeft);
            capText.textWrappingMode = TextWrappingModes.NoWrap;
            capText.overflowMode = ResolveEllipsisOverflowMode(font);
            capText.text = infoText;
            capText.gameObject.AddComponent<LayoutElement>().preferredHeight = 22f;
            _attachmentCaptions[path] = capText;
        }

        private string FormatAttachmentCaption(string path, long byteSize)
        {
            string displayName = _inGameCapturedPaths.Contains(path)
                ? FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AutoCapturedScreenshot, Language)
                : Path.GetFileName(path);
            return byteSize > 0
                ? $"{displayName} · {FeedbackScreenshotService.FormatFileSize(byteSize)}"
                : displayName;
        }

        private Texture2D GetOrLoadPreviewTexture(string path, out long byteSize)
        {
            if (_previewCache.TryGetValue(path, out Texture2D cached))
            {
                _fileSizeCache.TryGetValue(path, out byteSize);
                if (cached != null)
                    return cached;
            }

            if (_pendingEncodes.ContainsKey(path))
            {
                byteSize = 0;
                return null;
            }

            Texture2D loaded = FeedbackScreenshotService.LoadPreviewTexture(path, 384, out byteSize);
            if (loaded != null)
                _previewCache[path] = loaded;
            _fileSizeCache[path] = byteSize;
            return loaded;
        }

        private void ReleaseCachedPreview(string path)
        {
            if (_previewCache.TryGetValue(path, out Texture2D tex))
            {
                _previewCache.Remove(path);
                if (tex != null)
                {
                    if (Application.isPlaying) Destroy(tex);
                    else DestroyImmediate(tex);
                }
            }
            _fileSizeCache.Remove(path);
        }

        private void ReleaseAllPreviewTextures()
        {
            foreach (Texture2D tex in _previewCache.Values)
            {
                if (tex != null)
                {
                    if (Application.isPlaying) Destroy(tex);
                    else DestroyImmediate(tex);
                }
            }
            _previewCache.Clear();
            _fileSizeCache.Clear();
        }

        private void DeleteAllOwnedTempFiles()
        {
            foreach (var pair in _pendingEncodes)
                pair.Value?.CancelAndCleanup();
            _pendingEncodes.Clear();

            foreach (string ownedPath in _ownedTempFiles)
            {
                FeedbackScreenshotService.UnregisterActiveManagedFile(ownedPath);
                FeedbackScreenshotService.DeleteManagedCapture(ownedPath);
            }
            _ownedTempFiles.Clear();
            _inGameCapturedPaths.Clear();
            _autoCapturedPaths.Clear();
        }

        private void DeleteUnsubmittedOwnedTempFiles()
        {
            foreach (var pair in _pendingEncodes)
            {
                if (_inFlightSubmissionOwnedFiles.Contains(pair.Key))
                    continue;
                pair.Value?.CancelAndCleanup();
            }
            _pendingEncodes.Clear();

            foreach (string ownedPath in _ownedTempFiles)
            {
                if (_inFlightSubmissionOwnedFiles.Contains(ownedPath))
                    continue;
                FeedbackScreenshotService.UnregisterActiveManagedFile(ownedPath);
                FeedbackScreenshotService.DeleteManagedCapture(ownedPath);
            }
            _ownedTempFiles.Clear();
            _inGameCapturedPaths.Clear();
            _autoCapturedPaths.Clear();
        }
    }
}
