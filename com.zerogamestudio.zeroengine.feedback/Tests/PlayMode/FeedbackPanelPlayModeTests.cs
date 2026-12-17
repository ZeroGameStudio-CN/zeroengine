using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using ZGS.Analytics;
using Object = UnityEngine.Object;

namespace ZeroEngine.Feedback.Tests.PlayMode
{
    public sealed class FeedbackPanelPlayModeTests
    {
        [UnityTest]
        public IEnumerator DeliveryStatuses_ReplaceTheVisibleToastInsteadOfStacking()
        {
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true, ShowUploadingStatus = true, ShowUploadFailureCodes = true,
                    LanguageCodeResolver = () => "en-US"
                });
                FeedbackStatusCoordinator.HandleSubmitting();
                Assert.AreEqual(1, ZeroEngine.UI.Toast.Toast.Runtime.ActiveCount);
                FeedbackStatusCoordinator.HandleLocalResult(new ZGS.Analytics.FeedbackSubmissionResult(
                    "synthetic-visible-state", true, ZGS.Analytics.FeedbackSubmissionFailure.None));
                FeedbackStatusCoordinator.HandleUploadSucceeded(new ZGS.Analytics.FeedbackUploadCompletion("synthetic-visible-state"));
                Assert.AreEqual(1, ZeroEngine.UI.Toast.Toast.Runtime.ActiveCount);
                FeedbackStatusCoordinator.HandleLocalResult(new ZGS.Analytics.FeedbackSubmissionResult(
                    "synthetic-local-failure", false, ZGS.Analytics.FeedbackSubmissionFailure.QueuePersistenceFailed));
                Assert.AreEqual(1, ZeroEngine.UI.Toast.Toast.Runtime.ActiveCount);
                yield return null;
                Assert.AreEqual(1, Object.FindObjectsOfType<ZeroEngine.UI.Toast.ToastItemView>().Length);
            }
            finally
            {
                ZeroEngine.UI.Toast.Toast.ClearGroup("feedback-submission");
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator Open_WithExistingEventSystem_CreatesAndClosesDefaultView()
        {
            var eventSystem = new GameObject("Feedback Test EventSystem", typeof(EventSystem));
            FeedbackPanel.Configure(new FeedbackUiConfiguration());

            FeedbackPanel.Open();
            yield return null;

            DefaultFeedbackPanelView view = Object.FindObjectOfType<DefaultFeedbackPanelView>();
            Assert.IsNotNull(view);
            Assert.IsFalse(view.IsSubmitting);
            Assert.IsNotNull(view.GetComponentInParent<Canvas>());

            FeedbackPanel.Close();
            yield return null;

            Assert.IsNull(Object.FindObjectOfType<DefaultFeedbackPanelView>());
            Object.Destroy(eventSystem);
        }

        [UnityTest]
        public IEnumerator SubmissionDetails_CloseRestoresFocusAndStaleOwnerCannotCloseReplacement()
        {
            Assert.IsNotNull(TMPro.TMP_Settings.defaultFontAsset, "The host must provide TMP resources.");
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Detail EventSystem", typeof(EventSystem)) : null;
            EventSystem system = EventSystem.current;
            GameObject previous = system.currentSelectedGameObject;
            var host = new GameObject("Feedback Host Selection", typeof(RectTransform), typeof(UnityEngine.UI.Button));
            FeedbackUiConfiguration previousConfiguration = FeedbackPanel.CurrentConfiguration;
            FeedbackSubmissionHistoryView first = null;
            FeedbackSubmissionHistoryView second = null;
            try
            {
                system.SetSelectedGameObject(host);
                FeedbackPanel.Configure(new FeedbackUiConfiguration { LanguageCodeResolver = () => "en-US" });
                first = FeedbackPanel.OpenSubmissionDetails();
                yield return null;
                var scroll = first.GetComponentInChildren<UnityEngine.UI.ScrollRect>();
                Assert.IsNotNull(scroll);
                Assert.IsTrue(scroll.content.IsChildOf(scroll.viewport));
                Assert.IsNotNull(scroll.viewport.GetComponent<UnityEngine.UI.Mask>());
                Assert.IsTrue(system.currentSelectedGameObject.transform.IsChildOf(first.transform));
                second = FeedbackPanel.OpenSubmissionDetails();
                FeedbackPanel.CloseSubmissionDetails(first);
                yield return null;
                Assert.IsNotNull(second, "A replaced owner must not close the current details view.");
                FeedbackPanel.CloseSubmissionDetails(second);
                yield return null;
                Assert.AreEqual(host, system.currentSelectedGameObject);
            }
            finally
            {
                FeedbackPanel.CloseSubmissionDetails();
                FeedbackPanel.Configure(previousConfiguration);
                if (system != null) system.SetSelectedGameObject(previous);
                Object.Destroy(host);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
            }
        }

        [UnityTest]
        public IEnumerator SubmissionDetails_RefreshPreservesSelectedRowActionAndScroll()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Focus EventSystem", typeof(EventSystem)) : null;
            EventSystem system = EventSystem.current;
            GameObject previous = system.currentSelectedGameObject;
            FeedbackUiConfiguration configuration = FeedbackPanel.CurrentConfiguration;
            try
            {
                for (int i = 0; i < 12; i++) queue.Enqueue();
                FeedbackPanel.Configure(new FeedbackUiConfiguration { UseDeliveryStatus = true, LanguageCodeResolver = () => "en-US" });
                FeedbackSubmissionHistoryView view = FeedbackPanel.OpenSubmissionDetails();
                yield return null;
                Canvas.ForceUpdateCanvases();
                ScrollRect scroll = view.GetComponentInChildren<ScrollRect>();
                Button retry = view.GetComponentsInChildren<Button>().First(button =>
                    button.GetComponentInChildren<TMPro.TMP_Text>().text == "Retry");
                string id = retry.transform.parent.parent.GetComponentsInChildren<TMPro.TMP_Text>()
                    .Select(label => label.text).First(text => text.Length == 32);
                system.SetSelectedGameObject(retry.gameObject);
                scroll.verticalNormalizedPosition = 0.4f;
                float position = scroll.verticalNormalizedPosition;

                view.Refresh();
                yield return null;
                Assert.IsNotNull(system.currentSelectedGameObject);
                Assert.AreEqual("Retry", system.currentSelectedGameObject.GetComponentInChildren<TMPro.TMP_Text>().text);
                Assert.IsTrue(system.currentSelectedGameObject.transform.parent.parent.GetComponentsInChildren<TMPro.TMP_Text>()
                    .Any(label => label.text == id), "The same submission must retain focus after its buttons are rebuilt.");
                Assert.That(scroll.verticalNormalizedPosition, Is.EqualTo(position).Within(0.025f));
            }
            finally
            {
                FeedbackPanel.CloseSubmissionDetails();
                if (system != null) system.SetSelectedGameObject(previous);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(configuration);
            }
        }

        [UnityTest]
        public IEnumerator SubmissionDetails_ReceiptMovesRetryFocusToTheSameSubmissionCopyButton()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Receipt EventSystem", typeof(EventSystem)) : null;
            EventSystem system = EventSystem.current;
            GameObject previous = system.currentSelectedGameObject;
            FeedbackUiConfiguration configuration = FeedbackPanel.CurrentConfiguration;
            try
            {
                string id = queue.Enqueue();
                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed, false)));
                yield return FeedbackUploadQueue.ProcessPendingUploads();
                Assert.IsTrue(FeedbackSubmissionService.RetrySubmission(id));
                FeedbackPanel.Configure(new FeedbackUiConfiguration { UseDeliveryStatus = true, LanguageCodeResolver = () => "en-US" });
                FeedbackSubmissionHistoryView view = FeedbackPanel.OpenSubmissionDetails();
                yield return null;
                Assert.IsTrue(view.GetComponentsInChildren<TMPro.TMP_Text>().Any(label =>
                    label.text.EndsWith("Retrying feedback…", StringComparison.Ordinal)),
                    "The dated history row must show its retry status.");
                Button retry = view.GetComponentsInChildren<Button>().First(button =>
                    button.GetComponentInChildren<TMPro.TMP_Text>().text == "Retry");
                system.SetSelectedGameObject(retry.gameObject);
                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed)));
                yield return FeedbackUploadQueue.ProcessPendingUploads();
                yield return null;

                Assert.AreEqual(FeedbackDeliveryState.Received, FeedbackUploadQueue.GetRecentSubmissions()[0].State);
                Assert.IsNotNull(system.currentSelectedGameObject);
                Assert.AreEqual("Copy ID", system.currentSelectedGameObject.GetComponentInChildren<TMPro.TMP_Text>().text);
                Assert.IsTrue(system.currentSelectedGameObject.transform.parent.parent.GetComponentsInChildren<TMPro.TMP_Text>()
                    .Any(label => label.text == id));
                Assert.IsFalse(view.GetComponentsInChildren<Button>().Any(button =>
                    button.GetComponentInChildren<TMPro.TMP_Text>().text == "Retry"));
            }
            finally
            {
                FeedbackPanel.CloseSubmissionDetails();
                if (system != null) system.SetSelectedGameObject(previous);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(configuration);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_ScrollsWhenThePointerIsOverTheGapBetweenInputs()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Scroll EventSystem", typeof(EventSystem)) : null;
            EventSystem system = EventSystem.current;
            GameObject previous = system.currentSelectedGameObject;
            FeedbackUiConfiguration configuration = FeedbackPanel.CurrentConfiguration;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration { UseDeliveryStatus = true });
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView view = Object.FindObjectOfType<DefaultFeedbackPanelView>();
                var panel = (RectTransform)view.transform.Find("SafeArea/Panel");
                panel.sizeDelta = new Vector2(720, 500);
                Canvas.ForceUpdateCanvases();
                ScrollRect scroll = view.GetComponentInChildren<ScrollRect>();
                var description = (RectTransform)scroll.content.Find("Description");
                var pointer = new PointerEventData(system)
                {
                    position = RectTransformUtility.WorldToScreenPoint(null,
                        description.TransformPoint(new Vector3(description.rect.center.x, description.rect.yMin - 6, 0))),
                    scrollDelta = new Vector2(0, -1)
                };
                var hits = new List<RaycastResult>();
                system.RaycastAll(pointer, hits);
                Assert.IsNotEmpty(hits);
                GameObject handler = ExecuteEvents.GetEventHandler<IScrollHandler>(hits[0].gameObject);
                Assert.AreEqual(scroll.gameObject, handler, "Blank form space must route wheel input to its scroll view.");
                float before = scroll.verticalNormalizedPosition;
                ExecuteEvents.Execute(handler, pointer, ExecuteEvents.scrollHandler);
                yield return null;
                Assert.Less(scroll.verticalNormalizedPosition, before);
            }
            finally
            {
                FeedbackPanel.Close();
                if (system != null) system.SetSelectedGameObject(previous);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(configuration);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_ReleasesOnlyItsRuntimeCreatedTheme()
        {
            var queue = new IsolatedQueueScope();
            FeedbackUiConfiguration configuration = FeedbackPanel.CurrentConfiguration;
            FeedbackUiTheme supplied = ScriptableObject.CreateInstance<FeedbackUiTheme>();
            try
            {
                foreach (bool custom in new[] { false, true })
                {
                    FeedbackPanel.Configure(new FeedbackUiConfiguration { Theme = custom ? supplied : null });
                    FeedbackPanel.Open();
                    yield return null;
                    DefaultFeedbackPanelView view = Object.FindObjectOfType<DefaultFeedbackPanelView>();
                    var theme = (FeedbackUiTheme)typeof(DefaultFeedbackPanelView)
                        .GetField("_theme", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                    FeedbackPanel.Close();
                    yield return null;
                    yield return null;
                    Assert.AreEqual(custom, theme != null, "Closing must release runtime themes and preserve supplied assets.");
                }
            }
            finally
            {
                FeedbackPanel.Close();
                Object.Destroy(supplied);
                queue.Dispose();
                FeedbackPanel.Configure(configuration);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_CategorySelectionAndInlineHistoryTabWorkTogether()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Tab EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                string id = queue.Enqueue();
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true,
                    ShowCategorySelector = true,
                    LanguageCodeResolver = () => "zh-CN"
                });

                FeedbackPanel.Open();
                yield return null;
                Canvas.ForceUpdateCanvases();

                Assert.IsTrue(FeedbackPanel.IsOpen);
                DefaultFeedbackPanelView view = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsNotNull(view);
                Assert.AreEqual(FeedbackCategory.Bug, view.SelectedCategory);
                Assert.IsFalse(view.IsShowingHistoryTab);

                Button crashChip = view.GetComponentsInChildren<Button>(true)
                    .First(b => b.name == "Category_Crash");
                crashChip.onClick.Invoke();
                Assert.AreEqual(FeedbackCategory.Crash, view.SelectedCategory);

                Button historyTab = view.GetComponentsInChildren<Button>(true)
                    .First(b => b.name == "HistoryTab");
                historyTab.onClick.Invoke();
                yield return null;
                Canvas.ForceUpdateCanvases();

                Assert.IsTrue(view.IsShowingHistoryTab);
                Assert.IsTrue(view.GetComponentsInChildren<TMPro.TMP_Text>().Any(t => t.text == id),
                    "Inline history tab must render queued submission receipts.");

                Button formTab = view.GetComponentsInChildren<Button>(true)
                    .First(b => b.name == "FormTab");
                formTab.onClick.Invoke();
                yield return null;
                Assert.IsFalse(view.IsShowingHistoryTab);
            }
            finally
            {
                FeedbackPanel.Close();
                FeedbackPanel.ClearDraft();
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_BrandLogoRendersOnlyWhenConfigured()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Logo EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            var logoTex = new Texture2D(64, 32, TextureFormat.RGBA32, false);
            Sprite logoSprite = Sprite.Create(logoTex, new Rect(0, 0, 64, 32), new Vector2(0.5f, 0.5f), 100f);
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration { AutoCaptureScreenshotOnOpen = false });
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView plainView = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsNull(plainView.transform.Find("SafeArea/Panel/Header/BrandLogo"));
                FeedbackPanel.Close();
                yield return null;

                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BrandLogo = logoSprite
                });
                FeedbackPanel.Open();
                yield return null;
                Canvas.ForceUpdateCanvases();
                DefaultFeedbackPanelView brandedView = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                var logoRt = brandedView.transform.Find("SafeArea/Panel/Header/BrandLogo") as RectTransform;
                Assert.IsNotNull(logoRt);
                Assert.Greater(logoRt.rect.width, 0f);
                Assert.Greater(logoRt.rect.height, 0f);
                Assert.IsNotNull(brandedView.transform.Find("SafeArea/Panel/Header/BrandDivider"));
            }
            finally
            {
                FeedbackPanel.Close();
                Object.Destroy(logoSprite);
                Object.Destroy(logoTex);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_OwnedCaptureDeletedOnCloseWhileUserFileAndLatePickerStaySafe()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Owned EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            string userFile = Path.Combine(Application.temporaryCachePath, "ze-user-photo-" + Guid.NewGuid().ToString("N") + ".png");
            Directory.CreateDirectory(FeedbackScreenshotService.CaptureDirectory);
            string ownedCapture = Path.Combine(FeedbackScreenshotService.CaptureDirectory, "shot_owned_" + Guid.NewGuid().ToString("N") + ".jpg");
            Action<string[]> deferredPickerCallback = null;
            try
            {
                File.WriteAllBytes(userFile, new byte[] { 1, 2, 3, 4 });
                File.WriteAllBytes(ownedCapture, new byte[] { 5, 6, 7, 8 });

                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    PreserveDraftOnClose = false,
                    AttachmentPicker = new DeferredPicker(cb => deferredPickerCallback = cb),
                    OnInteractionSound = _ => throw new InvalidOperationException("Synthetic audio fault")
                });
                LogAssert.ignoreFailingMessages = true;
                FeedbackPanel.Open();
                yield return null;

                DefaultFeedbackPanelView view = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsTrue(view.TryAddAttachment(userFile, ownedByDraft: false));
                Assert.IsTrue(view.TryAddAttachment(ownedCapture, ownedByDraft: true));

                Button addSlot = view.GetComponentsInChildren<Button>().First(b => b.name == "AddAttachment");
                addSlot.onClick.Invoke();
                Assert.IsNotNull(deferredPickerCallback);

                FeedbackPanel.Close();
                yield return null;

                Assert.IsFalse(File.Exists(ownedCapture), "Draft-owned temp capture must be removed on close.");
                Assert.IsTrue(File.Exists(userFile), "User-picked original file must never be deleted.");
                Assert.DoesNotThrow(() => deferredPickerCallback(new[] { userFile }),
                    "Late picker completion after close must be safely ignored.");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
                FeedbackPanel.Close();
                if (File.Exists(userFile)) File.Delete(userFile);
                if (File.Exists(ownedCapture)) File.Delete(ownedCapture);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        private sealed class DeferredPicker : IFeedbackAttachmentPicker
        {
            private readonly Action<Action<string[]>> _capture;
            public DeferredPicker(Action<Action<string[]>> capture) => _capture = capture;
            public void PickAttachments(int remainingSlots, Action<string[]> completed) => _capture?.Invoke(completed);
        }

        [UnityTest]
        public IEnumerator DefaultForm_AttachmentThumbnailRendersAndRemovesCleanly()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Thumb EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            string tempPng = Path.Combine(Application.temporaryCachePath, "ze-thumb-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                var tex = new Texture2D(64, 36, TextureFormat.RGBA32, false);
                var cols = new Color32[64 * 36];
                for (int i = 0; i < cols.Length; i++) cols[i] = new Color32(42, 118, 224, 255);
                tex.SetPixels32(cols);
                tex.Apply();
                File.WriteAllBytes(tempPng, tex.EncodeToPNG());
                Object.Destroy(tex);

                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    LanguageCodeResolver = () => "en-US"
                });
                FeedbackPanel.Open();
                yield return null;

                DefaultFeedbackPanelView view = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsTrue(view.TryAddAttachment(tempPng));
                yield return null;
                Canvas.ForceUpdateCanvases();

                Assert.AreEqual(1, view.AttachmentCount);
                Transform thumbsRoot = view.transform.Find("SafeArea/Panel/FormScroll/Viewport/Content/Attachments/AttachmentThumbnails");
                Assert.IsNotNull(thumbsRoot);
                RawImage preview = thumbsRoot.GetComponentInChildren<RawImage>();
                Assert.IsNotNull(preview);
                Assert.IsNotNull(preview.texture);

                Button removeButton = thumbsRoot.GetComponentsInChildren<Button>()
                    .First(b => b.name == "RemoveButton");
                removeButton.onClick.Invoke();
                yield return null;

                Assert.AreEqual(0, view.AttachmentCount);
                Assert.IsNull(thumbsRoot.GetComponentInChildren<RawImage>());
            }
            finally
            {
                FeedbackPanel.Close();
                if (File.Exists(tempPng)) File.Delete(tempPng);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_ThemePresetsRenderWithPositiveLayoutBounds()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Preset EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                foreach (FeedbackThemePreset preset in Enum.GetValues(typeof(FeedbackThemePreset)))
                {
                    FeedbackUiTheme theme = FeedbackUiTheme.CreatePreset(preset);
                    try
                    {
                        FeedbackPanel.Configure(new FeedbackUiConfiguration
                        {
                            Theme = theme,
                            LanguageCodeResolver = () => "zh-CN"
                        });
                        FeedbackPanel.Open();
                        yield return null;
                        Canvas.ForceUpdateCanvases();

                        DefaultFeedbackPanelView view = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                        Assert.IsNotNull(view, preset.ToString());
                        foreach (string relPath in new[] { "SafeArea/Panel", "SafeArea/Panel/Header", "SafeArea/Panel/FormScroll", "SafeArea/Panel/Footer" })
                        {
                            var rt = view.transform.Find(relPath) as RectTransform;
                            Assert.IsNotNull(rt, $"{preset}: missing {relPath}");
                            Assert.Greater(rt.rect.width, 0f, $"{preset}: zero width on {relPath}");
                            Assert.Greater(rt.rect.height, 0f, $"{preset}: zero height on {relPath}");
                        }
                    }
                    finally
                    {
                        FeedbackPanel.Close();
                        Object.Destroy(theme);
                    }
                    yield return null;
                }
            }
            finally
            {
                FeedbackPanel.Close();
                FeedbackPanel.ClearDraft();
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator FeedbackPanel_InvokesOnOpenedAndOnClosedBalancedAcrossCloseAndDestroy()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Lifecycle EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            int openedCount = 0;
            int closedCount = 0;
            bool wasOpenInOpened = false;
            bool wasOpenInClosed = true;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    OnOpened = () =>
                    {
                        openedCount++;
                        wasOpenInOpened = FeedbackPanel.IsOpen;
                    },
                    OnClosed = () =>
                    {
                        closedCount++;
                        wasOpenInClosed = FeedbackPanel.IsOpen;
                    }
                });

                FeedbackPanel.Open();
                yield return null;
                Assert.AreEqual(1, openedCount);
                Assert.AreEqual(0, closedCount);
                Assert.IsTrue(wasOpenInOpened);

                FeedbackPanel.Close();
                yield return null;
                Assert.AreEqual(1, closedCount);
                Assert.IsFalse(wasOpenInClosed, "FeedbackPanel.IsOpen must already be false inside OnClosed.");

                // Redundant Close must not double-fire OnClosed.
                FeedbackPanel.Close();
                yield return null;
                Assert.AreEqual(1, closedCount);

                // External destruction of view without calling FeedbackPanel.Close() must still fire OnClosed once.
                FeedbackPanel.Open();
                yield return null;
                Assert.AreEqual(2, openedCount);
                DefaultFeedbackPanelView view = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsNotNull(view);
                Object.Destroy(view.gameObject);
                yield return null;
                Assert.AreEqual(2, closedCount);
                Assert.IsFalse(FeedbackPanel.IsOpen);
            }
            finally
            {
                FeedbackPanel.Close();
                FeedbackPanel.ClearDraft();
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_BuiltInNativePickerCaptionEnabledByDefaultAndSupportsOptOut()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Picker EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    EnableNativeFilePicker = true,
                    LanguageCodeResolver = () => "zh-CN"
                });
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView defaultView = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                string expectedDefault = FeedbackNativeAttachmentPicker.IsAvailableOnCurrentPlatform() ? "选择图片" : "截取当前画面";
                Assert.IsTrue(defaultView.GetComponentsInChildren<TMPro.TMP_Text>(true).Any(t => t.text == expectedDefault),
                    $"Expected default '+' caption '{expectedDefault}'.");
                FeedbackPanel.Close();
                yield return null;

                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    EnableNativeFilePicker = false,
                    LanguageCodeResolver = () => "zh-CN"
                });
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView optOutView = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsTrue(optOutView.GetComponentsInChildren<TMPro.TMP_Text>(true).Any(t => t.text == "截取当前画面"),
                    "Opting out of native file picker must fall back to in-game capture caption.");
            }
            finally
            {
                FeedbackPanel.Close();
                FeedbackPanel.ClearDraft();
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator DefaultForm_InputsCreateLiveCaretAndDoNotSelectAllOnRefocus()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Caret EventSystem", typeof(EventSystem)) : null;
            EventSystem system = EventSystem.current;
            GameObject previousSelection = system != null ? system.currentSelectedGameObject : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BackdropMode = FeedbackBackdropMode.Dim,
                    LanguageCodeResolver = () => "zh-CN"
                });
                FeedbackPanel.Open();
                yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();

                DefaultFeedbackPanelView view = Object.FindAnyObjectByType<DefaultFeedbackPanelView>();
                Assert.IsNotNull(view);

                TMPro.TMP_InputField[] inputs = view.GetComponentsInChildren<TMPro.TMP_InputField>(true);
                TMPro.TMP_InputField description = inputs.FirstOrDefault(f => f != null && f.name == "Description");
                TMPro.TMP_InputField contact = inputs.FirstOrDefault(f => f != null && f.name == "Contact");
                Assert.IsNotNull(description);
                Assert.IsNotNull(contact);

                FieldInfo cachedRendererField = typeof(TMPro.TMP_InputField)
                    .GetField("m_CachedInputRenderer", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo meshField = typeof(TMPro.TMP_InputField)
                    .GetField("m_Mesh", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(cachedRendererField);
                Assert.IsNotNull(meshField);

                foreach (TMPro.TMP_InputField field in new[] { description, contact })
                {
                    Assert.IsFalse(field.onFocusSelectAll, $"{field.name} must not select all text on refocus.");
                    Assert.IsFalse(field.restoreOriginalTextOnEscape, $"{field.name} must not revert text on Escape.");
                    Assert.IsNotNull(field.GetComponentInChildren<TMPro.TMP_SelectionCaret>(true),
                        $"{field.name} must create TMP_SelectionCaret on initial open.");
                    Assert.IsNotNull(cachedRendererField.GetValue(field),
                        $"{field.name} must bind m_CachedInputRenderer on initial open.");
                }

                // Initial empty focus must already build visible caret geometry before any text is typed or tab toggled.
                yield return null;
                Canvas.ForceUpdateCanvases();
                yield return null;
                var emptyCaretMesh = meshField.GetValue(description) as Mesh;
                Assert.IsNotNull(emptyCaretMesh, "Focused empty Description input must build its caret mesh.");
                Assert.Greater(emptyCaretMesh.vertexCount, 0, "Focused empty Description caret mesh must contain visible vertices.");

                // Focusing Description with text must also render caret geometry.
                description.text = "已有反馈内容";
                description.Select();
                description.ActivateInputField();
                yield return null;
                Canvas.ForceUpdateCanvases();
                yield return null;

                var caretMesh = meshField.GetValue(description) as Mesh;
                Assert.IsNotNull(caretMesh, "Focused Description input must build its caret mesh.");
                Assert.Greater(caretMesh.vertexCount, 0, "Focused Description caret mesh must contain visible vertices.");

                // Simulate a prior range selection, blur to Contact, then refocus Description:
                // text must remain intact and must not be select-all.
                description.selectionStringAnchorPosition = 0;
                description.selectionStringFocusPosition = description.text.Length;
                system.SetSelectedGameObject(contact.gameObject);
                yield return null;

                Assert.AreEqual(description.selectionStringAnchorPosition, description.selectionStringFocusPosition,
                    "Deselecting Description must collapse any stale range selection.");

                var pointer = new PointerEventData(system)
                {
                    button = PointerEventData.InputButton.Left,
                    position = RectTransformUtility.WorldToScreenPoint(
                        null,
                        description.textViewport.TransformPoint(description.textViewport.rect.center))
                };
                ExecuteEvents.Execute(description.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(description.gameObject, pointer, ExecuteEvents.pointerClickHandler);
                yield return null;
                Canvas.ForceUpdateCanvases();

                Assert.AreEqual("已有反馈内容", description.text);
                Assert.AreEqual(description.selectionStringAnchorPosition, description.selectionStringFocusPosition,
                    "Re-clicking Description must place the caret without selecting all text.");

                // Re-focusing via programmatic Select/ActivateInputField must also avoid select-all.
                system.SetSelectedGameObject(contact.gameObject);
                yield return null;
                description.Select();
                description.ActivateInputField();
                yield return null;

                Assert.AreEqual("已有反馈内容", description.text);
                Assert.AreEqual(description.selectionStringAnchorPosition, description.selectionStringFocusPosition,
                    "Programmatically refocusing Description must not select all text.");
            }
            finally
            {
                FeedbackPanel.Close();
                FeedbackPanel.ClearDraft();
                if (system != null) system.SetSelectedGameObject(previousSelection);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        private sealed class DeferredAttachmentPicker : IFeedbackAttachmentPicker
        {
            public Action<string[]> PendingCallback { get; private set; }

            public void PickAttachments(int remainingSlots, Action<string[]> completed)
            {
                PendingCallback = completed;
            }
        }

        [UnityTest]
        public IEnumerator ExternalViewDestroy_DestroysOwnedCanvas_AndCloseSoundReopenIsolatesOnClosed()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Session EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BackdropMode = FeedbackBackdropMode.Dim
                });
                FeedbackPanelSession session = FeedbackPanel.OpenSession();
                yield return null;
                Assert.IsNotNull(session);
                Assert.IsNotNull(session.View);
                GameObject ownedCanvas = session.View.transform.parent.gameObject;
                Assert.AreEqual("ZeroEngine Feedback Canvas", ownedCanvas.name);

                // Externally destroying view must also destroy its DontDestroyOnLoad owned Canvas.
                Object.Destroy(session.View.gameObject);
                yield return null;
                yield return null;
                Assert.IsTrue(ownedCanvas == null, "External view destruction must destroy the owned overlay Canvas.");

                // Re-opening inside OnInteractionSound(Close) must not trigger OnClosed on the newly opened session.
                int secondClosed = 0;
                bool reopened = false;
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BackdropMode = FeedbackBackdropMode.Dim,
                    OnInteractionSound = ev =>
                    {
                        if (ev == FeedbackSoundEvent.Close && !reopened)
                        {
                            reopened = true;
                            FeedbackPanel.Configure(new FeedbackUiConfiguration
                            {
                                AutoCaptureScreenshotOnOpen = false,
                                BackdropMode = FeedbackBackdropMode.Dim,
                                OnClosed = () => secondClosed++
                            });
                            FeedbackPanel.Open();
                        }
                    }
                });
                FeedbackPanel.Open();
                yield return null;
                FeedbackPanel.Close();
                yield return null;

                Assert.IsTrue(FeedbackPanel.IsOpen, "Re-opened panel inside close sound must stay open.");
                Assert.AreEqual(0, secondClosed, "Outgoing Close must not invoke OnClosed for the newly opened session.");
            }
            finally
            {
                FeedbackPanel.Close(force: true);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator AsyncAttachmentPick_BlocksSend_AndManagedPickedPhotoIsNotLabeledAsInGameScreenshot()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Pick EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            string managedPick = Path.Combine(FeedbackScreenshotService.CaptureDirectory, "pick_gallery_test.png");
            try
            {
                Directory.CreateDirectory(FeedbackScreenshotService.CaptureDirectory);
                var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false);
                tex.Apply();
                File.WriteAllBytes(managedPick, tex.EncodeToPNG());
                Object.Destroy(tex);

                var picker = new DeferredAttachmentPicker();
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BackdropMode = FeedbackBackdropMode.Dim,
                    AttachmentPicker = picker,
                    LanguageCodeResolver = () => "zh-CN",
                    DiagnosticNoticeResolver = _ => "测试诊断披露文案"
                });
                FeedbackPanelSession session = FeedbackPanel.OpenSession();
                yield return null;

                DefaultFeedbackPanelView view = session.View;
                Assert.IsNotNull(view.DescriptionInput);
                view.DescriptionInput.text = "包含异步选图";

                // Footer diagnostic notice must be visible on form tab.
                TMPro.TMP_Text notice = view.transform.Find("SafeArea/Panel/Footer/DiagnosticNotice")?.GetComponent<TMPro.TMP_Text>();
                Assert.IsNotNull(notice);
                Assert.IsTrue(notice.gameObject.activeInHierarchy);
                Assert.AreEqual("测试诊断披露文案", notice.text);

                Button sendBtn = view.transform.Find("SafeArea/Panel/Footer/Send").GetComponent<Button>();
                Assert.IsTrue(sendBtn.interactable);

                Button addBtn = view.GetComponentsInChildren<Button>(true).First(b => b.name == "AddAttachment");
                addBtn.onClick.Invoke();
                Assert.IsTrue(view.IsPicking);
                Assert.IsFalse(sendBtn.interactable, "Send button must be disabled while async picker is open.");

                picker.PendingCallback.Invoke(new[] { managedPick });
                yield return null;
                Assert.IsFalse(view.IsPicking);
                Assert.IsTrue(sendBtn.interactable);
                Assert.AreEqual(1, view.AttachmentCount);

                Transform thumbsRoot = view.transform.Find("SafeArea/Panel/FormScroll/Viewport/Content/Attachments/AttachmentThumbnails");
                string caption = thumbsRoot.GetComponentsInChildren<TMPro.TMP_Text>(true)
                    .First(t => t.name == "Caption").text;
                StringAssert.Contains("pick_gallery_test.png", caption);
                StringAssert.DoesNotContain("当前游戏画面", caption, "Picked gallery photo must not be mislabeled as in-game screenshot.");
            }
            finally
            {
                FeedbackPanel.Close(force: true);
                FeedbackPanel.ClearDraft();
                if (File.Exists(managedPick)) File.Delete(managedPick);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator EscapeOnSameFrameAfterHistoryTabSwitch_DoesNotClosePanel()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Esc EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            try
            {
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BackdropMode = FeedbackBackdropMode.Dim
                });
                FeedbackPanelSession session = FeedbackPanel.OpenSession();
                yield return null;

                session.View.SwitchTab(true);
                Assert.IsTrue(session.View.IsShowingHistoryTab);

                // Simulate host EarlyUpdate switching History -> Form on the same frame Escape is pressed.
                int escFrame = Time.frameCount;
                FeedbackShortcutInput.RawEscapeOverrideForTests = () => Time.frameCount == escFrame;
                session.View.SwitchTab(false);
                session.View.SendMessage("Update");
                Assert.IsTrue(FeedbackPanel.IsOpen, "Same-frame Escape after host tab switch must not close the panel.");

                // Simulate host consuming Escape via FeedbackPanel.MarkEscapeConsumedThisFrame().
                yield return null;
                int hostConsumedFrame = Time.frameCount;
                FeedbackShortcutInput.RawEscapeOverrideForTests = () => Time.frameCount == hostConsumedFrame;
                FeedbackPanel.MarkEscapeConsumedThisFrame();
                session.View.SendMessage("Update");
                Assert.IsTrue(FeedbackPanel.IsOpen, "Host-marked Escape consumption must prevent panel close on the same frame.");

                // An unconsumed Escape on a subsequent frame with no tab switch closes normally.
                yield return null;
                int closeFrame = Time.frameCount;
                FeedbackShortcutInput.RawEscapeOverrideForTests = () => Time.frameCount == closeFrame;
                session.View.SendMessage("Update");
                yield return null;
                Assert.IsFalse(FeedbackPanel.IsOpen, "Normal unconsumed Escape on form tab must still close the panel.");
            }
            finally
            {
                FeedbackShortcutInput.ResetRuntimeState();
                FeedbackPanel.Close(force: true);
                FeedbackPanel.ClearDraft();
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator DraftPreservation_RetainsEditsAndOwnedAttachments_AndDiscardsUnmodifiedAutoCapture()
        {
            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Draft EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            string userFile = Path.Combine(Application.temporaryCachePath, "ze-draft-user-" + Guid.NewGuid().ToString("N") + ".png");
            Directory.CreateDirectory(FeedbackScreenshotService.CaptureDirectory);
            string autoCapture = Path.Combine(FeedbackScreenshotService.CaptureDirectory, "shot_draft_auto_" + Guid.NewGuid().ToString("N") + ".jpg");
            string unmodifiedAuto = Path.Combine(FeedbackScreenshotService.CaptureDirectory, "shot_unmodified_" + Guid.NewGuid().ToString("N") + ".jpg");
            try
            {
                var tex = new Texture2D(32, 18, TextureFormat.RGBA32, false);
                tex.Apply();
                byte[] pngBytes = tex.EncodeToPNG();
                byte[] jpgBytes = tex.EncodeToJPG(82);
                Object.Destroy(tex);

                File.WriteAllBytes(userFile, pngBytes);
                File.WriteAllBytes(autoCapture, jpgBytes);
                File.WriteAllBytes(unmodifiedAuto, jpgBytes);

                FeedbackPanel.ClearDraft();
                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = false,
                    BackdropMode = FeedbackBackdropMode.Dim,
                    ShowCategorySelector = true,
                    PreserveDraftOnClose = true
                });

                // 1. Unmodified auto-captured screenshot alone must be discarded on close (never kept as stale draft).
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView view = FeedbackPanel.ActiveView;
                Assert.IsNotNull(view);
                FeedbackScreenshotService.RegisterActiveManagedFile(unmodifiedAuto);
                Assert.IsTrue(view.AttachCapturedFrame(new FeedbackScreenshotService.FeedbackCapturedFrame
                {
                    FilePath = unmodifiedAuto
                }, isAutoCaptureOnOpen: true));
                FeedbackPanel.Close();
                yield return null;

                Assert.IsFalse(FeedbackPanel.HasDraft, "Closing without user edits must not save a draft.");
                Assert.IsFalse(File.Exists(unmodifiedAuto), "Unmodified auto-capture must be deleted on close.");

                // 2. Typing text + attaching files preserves full draft and protects owned temp capture across close/reopen.
                FeedbackPanel.Open();
                yield return null;
                view = FeedbackPanel.ActiveView;
                Assert.IsNotNull(view);
                view.DescriptionInput.text = "Boss 技能卡在墙外";
                view.ContactInput.text = "qa@example.com";
                view.SetCategory(FeedbackCategory.Crash);
                FeedbackScreenshotService.RegisterActiveManagedFile(autoCapture);
                Assert.IsTrue(view.AttachCapturedFrame(new FeedbackScreenshotService.FeedbackCapturedFrame
                {
                    FilePath = autoCapture
                }, isAutoCaptureOnOpen: true));
                Assert.IsTrue(view.TryAddAttachment(userFile, ownedByDraft: false));

                FeedbackPanel.Close();
                yield return null;

                Assert.IsTrue(FeedbackPanel.HasDraft, "Closing with text/attachments must retain draft.");
                Assert.IsTrue(File.Exists(autoCapture), "Owned capture in preserved draft must not be deleted on close.");
                Assert.IsTrue(File.Exists(userFile));

                // Reopen restores everything cleanly.
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView reopened = FeedbackPanel.ActiveView;
                Assert.IsNotNull(reopened);
                Assert.AreEqual("Boss 技能卡在墙外", reopened.DescriptionInput.text);
                Assert.AreEqual("qa@example.com", reopened.ContactInput.text);
                Assert.AreEqual(FeedbackCategory.Crash, reopened.SelectedCategory);
                Assert.AreEqual(2, reopened.AttachmentCount);

                // Accepted submission clears draft and removes owned temp capture.
                FeedbackPanel.CloseAfterAccepted(reopened);
                yield return null;
                Assert.IsFalse(FeedbackPanel.HasDraft, "Accepted submission must discard saved draft.");

                // Reopening after accepted submission starts clean.
                FeedbackPanel.Open();
                yield return null;
                DefaultFeedbackPanelView fresh = FeedbackPanel.ActiveView;
                Assert.AreEqual(string.Empty, fresh.DescriptionInput.text);
                Assert.AreEqual(0, fresh.AttachmentCount);
                Assert.IsTrue(File.Exists(userFile), "User original file must never be deleted.");

                // Re-entrant Close() inside SubmitSuccess sound callback must not resurrect an accepted draft.
                fresh.DescriptionInput.text = "已提交的内容";
                FieldInfo acceptedField = typeof(DefaultFeedbackPanelView).GetField(
                    "_acceptedSubmission",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(acceptedField);
                acceptedField.SetValue(fresh, true);
                FeedbackPanel.Close();
                yield return null;
                Assert.IsFalse(FeedbackPanel.HasDraft, "Closing a view after local acceptance must never preserve its draft.");

                // CaptureAndOpen-style initial auto attachment without user edits must not save a draft.
                string autoInitial = Path.Combine(FeedbackScreenshotService.CaptureDirectory, "shot_initial_auto_" + Guid.NewGuid().ToString("N") + ".jpg");
                File.WriteAllBytes(autoInitial, jpgBytes);
                try
                {
                    FeedbackPanel.Open();
                    yield return null;
                    DefaultFeedbackPanelView initialView = FeedbackPanel.ActiveView;
                    Assert.IsTrue(initialView.TryAddAttachment(autoInitial, ownedByDraft: true, isInGameScreenshot: true, isAutoCaptureOnOpen: true));
                    FeedbackPanel.Close();
                    yield return null;
                    Assert.IsFalse(FeedbackPanel.HasDraft, "Initial auto-captured attachment without user edits must not persist a draft.");
                    Assert.IsFalse(File.Exists(autoInitial), "Unmodified initial auto-capture must be deleted on close.");
                }
                finally
                {
                    if (File.Exists(autoInitial)) File.Delete(autoInitial);
                }
            }
            finally
            {
                FeedbackPanel.Close(force: true);
                FeedbackPanel.ClearDraft();
                if (File.Exists(userFile)) File.Delete(userFile);
                if (File.Exists(autoCapture)) File.Delete(autoCapture);
                if (File.Exists(unmodifiedAuto)) File.Delete(unmodifiedAuto);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        [UnityTest]
        public IEnumerator PendingSnapshot_ReusesCleanGameplayFrameAcrossOverlayAndPreservesOrientation()
        {
            if (!FeedbackScreenshotService.CanCaptureScreen())
                Assert.Ignore("Screen capture requires a graphics device.");

            var queue = new IsolatedQueueScope();
            var ownedSystem = EventSystem.current == null ? new GameObject("Feedback Snapshot EventSystem", typeof(EventSystem)) : null;
            FeedbackUiConfiguration previous = FeedbackPanel.CurrentConfiguration;
            GameObject camGo = null;
            GameObject backdropCanvasGo = null;
            GameObject fakePauseCanvasGo = null;
            Texture2D decoded = null;
            try
            {
                FeedbackPanel.ClearDraft();
                FeedbackPanel.ClearPendingSnapshot();

                camGo = new GameObject("Feedback Snapshot Camera", typeof(Camera));
                var cam = camGo.GetComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.depth = 100f;

                // Full-screen overlay showing RED top half and BLUE bottom half ("clean gameplay").
                backdropCanvasGo = new GameObject("CleanGameplayCanvas", typeof(Canvas), typeof(CanvasScaler));
                var bgCanvas = backdropCanvasGo.GetComponent<Canvas>();
                bgCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                bgCanvas.sortingOrder = 1000;

                var topHalf = new GameObject("TopRed", typeof(RectTransform), typeof(Image));
                topHalf.transform.SetParent(backdropCanvasGo.transform, false);
                var topRt = (RectTransform)topHalf.transform;
                topRt.anchorMin = new Vector2(0f, 0.5f);
                topRt.anchorMax = Vector2.one;
                topRt.offsetMin = topRt.offsetMax = Vector2.zero;
                topHalf.GetComponent<Image>().color = new Color(0.92f, 0.10f, 0.10f, 1f);

                var bottomHalf = new GameObject("BottomBlue", typeof(RectTransform), typeof(Image));
                bottomHalf.transform.SetParent(backdropCanvasGo.transform, false);
                var botRt = (RectTransform)bottomHalf.transform;
                botRt.anchorMin = Vector2.zero;
                botRt.anchorMax = new Vector2(1f, 0.5f);
                botRt.offsetMin = botRt.offsetMax = Vector2.zero;
                bottomHalf.GetComponent<Image>().color = new Color(0.10f, 0.25f, 0.92f, 1f);

                yield return null;

                bool capturedCallbackFired = false;
                FeedbackPanel.CapturePendingSnapshot(() => capturedCallbackFired = true);
                yield return new WaitForEndOfFrame();
                yield return null;

                Assert.IsTrue(capturedCallbackFired, "CapturePendingSnapshot must invoke onCaptured callback.");
                Assert.IsTrue(FeedbackPanel.HasPendingSnapshot, "Pending GPU snapshot must be available after capture.");

                // Now show an opaque GREEN full-screen overlay simulating a Pause menu opened after the snapshot.
                fakePauseCanvasGo = new GameObject("FakePauseCanvas", typeof(Canvas), typeof(CanvasScaler));
                var pauseCanvas = fakePauseCanvasGo.GetComponent<Canvas>();
                pauseCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
                pauseCanvas.sortingOrder = 2000;
                var greenCover = new GameObject("GreenPause", typeof(RectTransform), typeof(Image));
                greenCover.transform.SetParent(fakePauseCanvasGo.transform, false);
                var greenRt = (RectTransform)greenCover.transform;
                greenRt.anchorMin = Vector2.zero;
                greenRt.anchorMax = Vector2.one;
                greenRt.offsetMin = greenRt.offsetMax = Vector2.zero;
                greenCover.GetComponent<Image>().color = new Color(0.10f, 0.90f, 0.15f, 1f);

                yield return null;

                FeedbackPanel.Configure(new FeedbackUiConfiguration
                {
                    AutoCaptureScreenshotOnOpen = true,
                    EnableInGameScreenshot = true,
                    BackdropMode = FeedbackBackdropMode.BlurredScreen,
                    PreserveDraftOnClose = true
                });

                // Open should consume the pending snapshot synchronously on frame 0 with 0 capture wait frames.
                FeedbackPanel.Open();
                DefaultFeedbackPanelView view = FeedbackPanel.ActiveView;
                Assert.IsNotNull(view);
                Assert.AreEqual(1, view.AttachmentCount, "Pending snapshot must attach immediately on open.");
                Assert.IsTrue(view.HasBlurredBackdrop, "Pending snapshot must build blurred backdrop immediately on open.");

                Transform thumbsRoot = view.transform.Find("SafeArea/Panel/FormScroll/Viewport/Content/Attachments/AttachmentThumbnails");
                RawImage preview = thumbsRoot?.GetComponentInChildren<RawImage>();
                Assert.IsNotNull(preview, "In-memory thumbnail RawImage must render immediately.");
                Assert.IsNotNull(preview.texture, "In-memory thumbnail texture must be populated without disk decode.");

                // Wait for background JPEG write to complete.
                float deadline = Time.realtimeSinceStartup + 5f;
                while (view.HasPendingAttachmentEncodes && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.IsFalse(view.HasPendingAttachmentEncodes, "Background JPEG encode should complete cleanly.");

                var attachmentsField = typeof(DefaultFeedbackPanelView).GetField("_attachments", BindingFlags.Instance | BindingFlags.NonPublic);
                var attachments = (List<string>)attachmentsField.GetValue(view);
                Assert.AreEqual(1, attachments.Count);
                string savedPath = attachments[0];
                Assert.IsTrue(File.Exists(savedPath), "Encoded screenshot JPEG must exist on disk.");

                decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                Assert.IsTrue(decoded.LoadImage(File.ReadAllBytes(savedPath), markNonReadable: false));
                Color32 topColor = decoded.GetPixel(decoded.width / 2, (decoded.height * 3) / 4);
                Color32 bottomColor = decoded.GetPixel(decoded.width / 2, decoded.height / 4);
                Assert.Greater(topColor.r, 150, $"Top half must be RED (pre-pause clean frame), got {topColor}");
                Assert.Less(topColor.g, 90, $"Fake green pause overlay must NOT appear in screenshot, got {topColor}");
                Assert.Greater(bottomColor.b, 150, $"Bottom half must be BLUE (correct vertical orientation), got {bottomColor}");
                Assert.Less(bottomColor.g, 110, $"Fake green pause overlay must NOT appear in screenshot, got {bottomColor}");

                // Closing unmodified keeps pending snapshot alive for a second open inside the same pause session.
                FeedbackPanel.Close();
                yield return null;
                Assert.IsTrue(FeedbackPanel.HasPendingSnapshot, "Pending snapshot stays owned by host until ClearPendingSnapshot.");

                FeedbackPanel.Open();
                Assert.AreEqual(1, FeedbackPanel.ActiveView.AttachmentCount);

                FeedbackPanel.Close();
                FeedbackPanel.ClearPendingSnapshot();
                yield return null;
                Assert.IsFalse(FeedbackPanel.HasPendingSnapshot);
            }
            finally
            {
                if (decoded != null) Object.Destroy(decoded);
                FeedbackPanel.Close(force: true);
                FeedbackPanel.ClearDraft();
                FeedbackPanel.ClearPendingSnapshot();
                if (fakePauseCanvasGo != null) Object.Destroy(fakePauseCanvasGo);
                if (backdropCanvasGo != null) Object.Destroy(backdropCanvasGo);
                if (camGo != null) Object.Destroy(camGo);
                if (ownedSystem != null) Object.Destroy(ownedSystem);
                queue.Dispose();
                FeedbackPanel.Configure(previous);
            }
        }

        private static IEnumerator CompleteSyntheticUpload(Action<bool> completed, bool succeeded = true)
        {
            completed(succeeded);
            yield break;
        }

        private sealed class IsolatedQueueScope : IDisposable
        {
            private readonly Dictionary<string, object> previous = new();
            private readonly string key = "ze-feedback-view-" + Guid.NewGuid().ToString("N");
            private readonly string root;
            private readonly string previousUrl = AnalyticsConfig.ServerUrl;
            private readonly string previousSecret = AnalyticsConfig.Secret;
            private readonly string previousUploadSecret = AnalyticsConfig.UploadSecret;
            private readonly string zip;

            public IsolatedQueueScope()
            {
                foreach (string name in new[] { "_queueKeyOverride", "_pendingUploads", "_recentSubmissions",
                    "_backgroundRunning", "_isProcessing", "_persistQueueOverride", "_deleteFileOverride",
                    "_tryUploadOverride", "_tryUploadDetailedOverride", "QueuedUploadSucceeded",
                    "QueuedSubmissionSucceeded", "QueuedSubmissionFailed", "SubmissionStateChanged", "_queueReadFailed" })
                {
                    FieldInfo field = Field(name);
                    previous[name] = field.GetValue(null);
                    if (!field.FieldType.IsValueType) field.SetValue(null, null);
                }
                Set("_queueKeyOverride", key);
                Set("_isProcessing", false);
                Set("_backgroundRunning", true);
                FeedbackUploadQueue.Initialize();
                Set("_backgroundRunning", true);
                AnalyticsConfig.ServerUrl = "http://127.0.0.1:1";
                AnalyticsConfig.Secret = string.Empty;
                AnalyticsConfig.UploadSecret = "synthetic-test-secret";
                root = Path.Combine(Application.temporaryCachePath, key);
                Directory.CreateDirectory(root);
                zip = Path.Combine(root, "synthetic.zip");
                File.WriteAllText(zip, "synthetic");
            }

            private static FieldInfo Field(string name) => typeof(FeedbackUploadQueue).GetField(name,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            public static void Set(string name, object value) => Field(name).SetValue(null, value);
            public string Enqueue()
            {
                string id = Guid.NewGuid().ToString("N");
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(id, zip, "Synthetic", "Feedback UI test"));
                return id;
            }

            public void Dispose()
            {
                typeof(FeedbackStatusCoordinator).GetMethod("ResetRuntimeState", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, null);
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.DeleteKey(key + ".backup");
                PlayerPrefs.Save();
                foreach (var entry in previous) Set(entry.Key, entry.Value);
                AnalyticsConfig.ServerUrl = previousUrl;
                AnalyticsConfig.Secret = previousSecret;
                AnalyticsConfig.UploadSecret = previousUploadSecret;
                string parent = Path.GetFullPath(Application.temporaryCachePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (Path.GetFullPath(root).StartsWith(parent, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(root) == key && Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
