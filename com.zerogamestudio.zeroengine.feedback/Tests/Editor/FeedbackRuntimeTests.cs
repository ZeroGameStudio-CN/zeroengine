using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using ZGS.Analytics;

namespace ZeroEngine.Feedback.Tests.Editor
{
    [TestFixture]
    public sealed class FeedbackRuntimeTests
    {
        [SetUp]
        public void SetUp()
        {
            MethodInfo reset = typeof(FeedbackStatusCoordinator).GetMethod(
                "ResetRuntimeState",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(reset);
            reset.Invoke(null, null);
        }

        [Test]
        public void DefaultCatalog_ProvidesShortTextsForThirteenLocales()
        {
            Assert.AreEqual(13, FeedbackTextCatalog.LocaleCount);
            var languages = new[]
            {
                SystemLanguage.English,
                SystemLanguage.ChineseSimplified,
                SystemLanguage.ChineseTraditional,
                SystemLanguage.Japanese,
                SystemLanguage.Korean,
                SystemLanguage.German,
                SystemLanguage.French,
                SystemLanguage.Spanish,
                SystemLanguage.Russian,
                SystemLanguage.Portuguese,
                SystemLanguage.Italian,
                SystemLanguage.Dutch,
                SystemLanguage.Polish
            };

            foreach (SystemLanguage language in languages)
            foreach (FeedbackTextId id in Enum.GetValues(typeof(FeedbackTextId)))
            {
                string text = FeedbackTextCatalog.Resolve(id, language);
                Assert.IsNotEmpty(text, $"{language}/{id}");
                Assert.LessOrEqual(text.Length, 48, $"{language}/{id}: {text}");
            }
        }

        [TestCase(FeedbackTextId.Uploading, "反馈提交中…")]
        [TestCase(FeedbackTextId.Retrying, "反馈正在重试…")]
        [TestCase(FeedbackTextId.Uploaded, "反馈提交成功，感谢反馈。")]
        [TestCase(FeedbackTextId.UploadFailed, "反馈提交失败")]
        public void SubmissionCatalog_KeepsApprovedChineseStatusMapping(FeedbackTextId id, string expected)
        {
            Assert.AreEqual(expected, FeedbackTextCatalog.ResolveSubmissionStatus(id, "zh-CN"));
        }

        [Test]
        public void DefaultCatalog_UnknownLanguageFallsBackToEnglish()
        {
            Assert.AreEqual(
                FeedbackTextCatalog.Resolve(FeedbackTextId.Uploading, SystemLanguage.English),
                FeedbackTextCatalog.Resolve(FeedbackTextId.Uploading, SystemLanguage.Unknown));
        }

        [TestCase("zh-CN", SystemLanguage.ChineseSimplified)]
        [TestCase("zh-TW", SystemLanguage.ChineseTraditional)]
        [TestCase("zh-Hant", SystemLanguage.ChineseTraditional)]
        [TestCase("en-US", SystemLanguage.English)]
        [TestCase("ja-JP", SystemLanguage.Japanese)]
        [TestCase("ko-KR", SystemLanguage.Korean)]
        [TestCase("de-DE", SystemLanguage.German)]
        [TestCase("fr-FR", SystemLanguage.French)]
        [TestCase("es-ES", SystemLanguage.Spanish)]
        [TestCase("ru-RU", SystemLanguage.Russian)]
        [TestCase("pt-BR", SystemLanguage.Portuguese)]
        [TestCase("it-IT", SystemLanguage.Italian)]
        [TestCase("nl-NL", SystemLanguage.Dutch)]
        [TestCase("pl-PL", SystemLanguage.Polish)]
        public void ShortFailure_UsesSelectedProjectLanguage(string code, SystemLanguage expected)
        {
            Assert.AreEqual(FeedbackTextCatalog.ResolveShortFailure(expected), FeedbackTextCatalog.ResolveShortFailure(code));
        }

        [Test]
        public void StatusCoordinator_OnlyShowsSuccessForCurrentProcessSubmission()
        {
            var presenter = new RecordingPresenter();
            FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
            {
                TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter
            });

            FeedbackStatusCoordinator.HandleUploadSucceeded(
                new FeedbackUploadCompletion("old-queue"));
            Assert.AreEqual(0, presenter.Count);

            FeedbackStatusCoordinator.HandleLocalResult(
                new FeedbackSubmissionResult("current", true, FeedbackSubmissionFailure.None));
            FeedbackStatusCoordinator.HandleUploadSucceeded(
                new FeedbackUploadCompletion("current"));
            FeedbackStatusCoordinator.HandleUploadSucceeded(
                new FeedbackUploadCompletion("current"));

            CollectionAssert.AreEqual(
                new[] { FeedbackTextId.Uploading, FeedbackTextId.Uploaded },
                presenter.Statuses);
            Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
        }

        [Test]
        public void SubmissionController_DecoratesBeforeReturningLocalFailure()
        {
            string previousUrl = AnalyticsConfig.ServerUrl;
            string previousSecret = AnalyticsConfig.Secret;
            string previousUploadSecret = AnalyticsConfig.UploadSecret;
            try
            {
                AnalyticsConfig.ServerUrl = string.Empty;
                AnalyticsConfig.Secret = string.Empty;
                AnalyticsConfig.UploadSecret = string.Empty;
                var decorator = new RecordingDecorator();
                var presenter = new RecordingPresenter();
                var controller = new FeedbackSubmissionController(new FeedbackUiConfiguration
                {
                    RequestDecorator = decorator,
                    TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter
                });
                FeedbackSubmissionResult result = default;

                Exhaust(controller.Submit(
                    new FeedbackFormData { Description = "Broken" },
                    value => result = value));

                Assert.IsTrue(decorator.Called);
                Assert.AreEqual(FeedbackSubmissionFailure.NotConfigured, result.Failure);
                CollectionAssert.AreEqual(
                    new[] { FeedbackTextId.UploadFailed },
                    presenter.Statuses);
                Assert.IsFalse(controller.IsSubmitting);
            }
            finally
            {
                AnalyticsConfig.ServerUrl = previousUrl;
                AnalyticsConfig.Secret = previousSecret;
                AnalyticsConfig.UploadSecret = previousUploadSecret;
            }
        }

        // Core contract: two-outcome UX never treats queue acceptance as delivery or a retry as a new submission.
        [Test]
        public void TwoOutcomeMode_KeepsRetriesSilentThenReportsOneConfirmedSuccess()
        {
            var presenter = new RecordingPresenter();
            var configuration = new FeedbackUiConfiguration
            {
                TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter,
                ShowUploadingStatus = false,
                ShowUploadFailureCodes = true
            };
            FeedbackStatusCoordinator.Configure(configuration);
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("old-queue", "F403"));
            FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("current", true, FeedbackSubmissionFailure.None));
            Assert.AreEqual(0, presenter.Count);
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", "F202"));
            FeedbackStatusCoordinator.Configure(configuration);
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", "F503", 503));
            Assert.AreEqual(0, presenter.Count);
            Assert.AreEqual(1, FeedbackStatusCoordinator.TrackedSubmissionCount);
            FeedbackStatusCoordinator.HandleUploadSucceeded(new FeedbackUploadCompletion("current"));
            FeedbackStatusCoordinator.HandleUploadSucceeded(new FeedbackUploadCompletion("current"));
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", "F403"));
            FeedbackStatusCoordinator.HandleUploadSucceeded(new FeedbackUploadCompletion("old-queue"));
            CollectionAssert.AreEqual(new[] { FeedbackTextId.Uploaded }, presenter.Statuses);
            Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
        }

        // Regression: a failed network attempt must not tell the player to submit another copy.
        [TestCase("F201", 0)]
        [TestCase("F202", 0)]
        [TestCase("F204", 0)]
        [TestCase("F299", 0)]
        [TestCase("F408", 408)]
        [TestCase("F425", 425)]
        [TestCase("F429", 429)]
        [TestCase("F503", 503)]
        public void TwoOutcomeMode_RetryableFailure_RemainsPending(string code, long httpStatus)
        {
            var presenter = new RecordingPresenter();
            FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
            {
                TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter,
                ShowUploadingStatus = false, ShowUploadFailureCodes = true
            });
            FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("current", true, FeedbackSubmissionFailure.None));
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", code, httpStatus));
            Assert.AreEqual(0, presenter.Count);
            Assert.AreEqual(1, FeedbackStatusCoordinator.TrackedSubmissionCount);

            // A later definite rejection must still be visible after a silent transient error.
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", "F403", 403));
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", "F403", 403));
            CollectionAssert.AreEqual(new[] { FeedbackTextId.UploadFailed }, presenter.Statuses);
            StringAssert.EndsWith(" (F403)", presenter.Texts[0]);
        }

        [TestCase("F203", 0)]
        [TestCase("F403", 403)]
        [TestCase("F413", 413)]
        public void TwoOutcomeMode_NonRetryableFailure_KeepsCodeAndAllowsLaterRecovery(string code, long httpStatus)
        {
            var presenter = new RecordingPresenter();
            FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
            {
                TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter,
                ShowUploadingStatus = false, ShowUploadFailureCodes = true
            });
            FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("current", true, FeedbackSubmissionFailure.None));
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", code, httpStatus));
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", code, httpStatus));
            Assert.AreEqual(1, presenter.Count);
            StringAssert.EndsWith(" (" + code + ")", presenter.Texts[0]);
            FeedbackStatusCoordinator.HandleUploadSucceeded(new FeedbackUploadCompletion("current"));
            CollectionAssert.AreEqual(new[] { FeedbackTextId.UploadFailed, FeedbackTextId.Uploaded }, presenter.Statuses);
            Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
        }

        [Test]
        public void TwoOutcomeMode_LocalPersistenceFailure_ShowsCodeWithoutTrackingAsAccepted()
        {
            var presenter = new RecordingPresenter();
            FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration { TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter, ShowUploadingStatus = false, ShowUploadFailureCodes = true });
            FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("failed-local", false, FeedbackSubmissionFailure.QueuePersistenceFailed));
            CollectionAssert.AreEqual(new[] { FeedbackTextId.UploadFailed }, presenter.Statuses);
            StringAssert.EndsWith(" (F102)", presenter.Texts[0]);
            Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
        }

        [Test]
        public void DefaultMode_KeepsNetworkRetriesSilentForExistingConsumers()
        {
            var presenter = new RecordingPresenter();
            FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration { TextResolver = new SyntheticTextResolver(), StatusPresenter = presenter });
            FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("current", true, FeedbackSubmissionFailure.None));
            FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure("current", "F403"));
            CollectionAssert.AreEqual(new[] { FeedbackTextId.Uploading }, presenter.Statuses);
        }

        [Test]
        public void DeliveryMode_RetryThenReceipt_OnlyShowsApprovedStatusesAndPersistsNotification()
        {
            using (var queue = new IsolatedQueueScope())
            {
                var presenter = new RecordingPresenter();
                FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true, ShowUploadingStatus = true, ShowUploadFailureCodes = true,
                    LanguageCodeResolver = () => "zh-CN", StatusPresenter = presenter
                });
                const string id = "1234567890abcdef1234567890abcdef";
                FeedbackStatusCoordinator.HandleSubmitting();
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(id, queue.ZipPath, "POB_v1", "Synthetic"));
                FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult(id, true, FeedbackSubmissionFailure.None));
                int calls = 0;
                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed, ++calls > 1)));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                FeedbackStatusCoordinator.HandleUploadFailed(new FeedbackUploadFailure(id, "F403", 403));
                CollectionAssert.AreEqual(new[] { "反馈提交中…", "反馈正在重试…" }, presenter.Texts);
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                CollectionAssert.AreEqual(new[] { "反馈提交中…", "反馈正在重试…", "反馈提交成功，感谢反馈。" }, presenter.Texts);
                IsolatedQueueScope.Set("_pendingUploads", null);
                Assert.IsTrue(FeedbackUploadQueue.GetRecentSubmissions()[0].SuccessNotified);
                FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("local-failure", false,
                    FeedbackSubmissionFailure.QueuePersistenceFailed));
                Assert.AreEqual("反馈提交失败（F102）", presenter.Texts[presenter.Texts.Count - 1]);
            }
        }

        [Test]
        public void DeliveryMode_RestoredQueueRetriesSilentlyAndRetainsItsReceipt()
        {
            using (var queue = new IsolatedQueueScope())
            {
                string id = Guid.NewGuid().ToString("N");
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(id, queue.ZipPath, "Synthetic", "Old feedback"));
                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed, false)));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.IsTrue(FeedbackUploadQueue.GetRecentSubmissions()[0].AutomaticRetryScheduled);

                var presenter = new RecordingPresenter();
                var configuration = new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true, ShowUploadingStatus = true,
                    LanguageCodeResolver = () => "zh-CN", StatusPresenter = presenter
                };
                FeedbackStatusCoordinator.Configure(configuration);
                FeedbackStatusCoordinator.Configure(configuration);
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
                Assert.IsEmpty(presenter.Statuses, "Startup and repeated background attempts must stay silent.");

                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed, true)));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                FeedbackSubmissionStatus delivered = FeedbackUploadQueue.GetRecentSubmissions()[0];
                Assert.AreEqual(id, delivered.SubmissionId);
                Assert.AreEqual(FeedbackDeliveryState.Received, delivered.State);
                Assert.IsFalse(delivered.SuccessNotified, "A silent delivery must not claim a success toast was shown.");
                Assert.IsEmpty(presenter.Statuses);
            }
        }

        [Test]
        public void DeliveryMode_HiddenProgressKeepsCurrentSubmissionAcrossReconfiguration()
        {
            using (var queue = new IsolatedQueueScope())
            {
                var presenter = new RecordingPresenter();
                var configuration = new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true, ShowUploadingStatus = false,
                    LanguageCodeResolver = () => "zh-CN", StatusPresenter = presenter
                };
                FeedbackStatusCoordinator.Configure(configuration);
                FeedbackStatusCoordinator.HandleSubmitting();
                string id = Guid.NewGuid().ToString("N");
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(id, queue.ZipPath, "Synthetic", "Current feedback"));
                FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult(id, true, FeedbackSubmissionFailure.None));
                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed, false)));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                FeedbackStatusCoordinator.Configure(configuration);
                Assert.AreEqual(1, FeedbackStatusCoordinator.TrackedSubmissionCount);
                Assert.IsEmpty(presenter.Statuses, "Hidden progress includes retry notices, not just the first upload.");

                IsolatedQueueScope.Set("_tryUploadOverride",
                    (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                    ((_, completed) => CompleteSyntheticUpload(completed, true)));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                CollectionAssert.AreEqual(new[] { FeedbackTextId.Uploaded }, presenter.Statuses);
                Assert.IsTrue(FeedbackUploadQueue.GetRecentSubmissions()[0].SuccessNotified);
                Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
            }
        }

        [Test]
        public void UiCatalog_CoversAllThirteenLocalesAndAllUiKeys()
        {
            Assert.AreEqual(13, FeedbackTextCatalog.UiLocaleCount);
            var languages = new[]
            {
                SystemLanguage.English,
                SystemLanguage.ChineseSimplified,
                SystemLanguage.ChineseTraditional,
                SystemLanguage.Japanese,
                SystemLanguage.Korean,
                SystemLanguage.German,
                SystemLanguage.French,
                SystemLanguage.Spanish,
                SystemLanguage.Russian,
                SystemLanguage.Portuguese,
                SystemLanguage.Italian,
                SystemLanguage.Dutch,
                SystemLanguage.Polish
            };

            foreach (SystemLanguage language in languages)
            foreach (FeedbackUiTextId id in Enum.GetValues(typeof(FeedbackUiTextId)))
            {
                string text = FeedbackTextCatalog.ResolveUi(id, language);
                Assert.IsNotEmpty(text, $"{language}/{id}");
            }

            foreach (FeedbackCategory category in Enum.GetValues(typeof(FeedbackCategory)))
            {
                Assert.IsNotEmpty(FeedbackTextCatalog.ResolveCategoryKey(category));
                Assert.IsNotEmpty(FeedbackTextCatalog.ResolveCategoryLabel(category, "zh-CN"));
                Assert.IsNotEmpty(FeedbackTextCatalog.ResolveCategoryLabel(category, "en-US"));
            }
        }

        [Test]
        public void ThemePresets_ProvideDistinctReadablePalettes()
        {
            foreach (FeedbackThemePreset preset in Enum.GetValues(typeof(FeedbackThemePreset)))
            {
                FeedbackUiTheme theme = FeedbackUiTheme.CreatePreset(preset);
                try
                {
                    Assert.IsNotNull(theme);
                    Assert.AreEqual(HideFlags.HideAndDontSave, theme.hideFlags);
                    float panelLum = theme.PanelColor.r * 0.299f + theme.PanelColor.g * 0.587f + theme.PanelColor.b * 0.114f;
                    float textLum = theme.TextColor.r * 0.299f + theme.TextColor.g * 0.587f + theme.TextColor.b * 0.114f;
                    Assert.Greater(Mathf.Abs(panelLum - textLum), 0.55f, $"Preset {preset} must maintain strong text contrast.");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(theme);
                }
            }
        }

        [Test]
        public void SubmissionController_PropagatesCategoryIntoExtraDataBeforeDecorator()
        {
            string previousUrl = AnalyticsConfig.ServerUrl;
            string previousSecret = AnalyticsConfig.Secret;
            string previousUploadSecret = AnalyticsConfig.UploadSecret;
            try
            {
                AnalyticsConfig.ServerUrl = string.Empty;
                AnalyticsConfig.Secret = string.Empty;
                AnalyticsConfig.UploadSecret = string.Empty;
                string observedCategory = null;
                var decorator = new LambdaDecorator(req =>
                {
                    if (req.ExtraData.TryGetValue("feedback_category", out object raw))
                        observedCategory = raw as string;
                });
                var controller = new FeedbackSubmissionController(new FeedbackUiConfiguration
                {
                    RequestDecorator = decorator,
                    TextResolver = new SyntheticTextResolver(),
                    StatusPresenter = new RecordingPresenter()
                });

                Exhaust(controller.Submit(
                    new FeedbackFormData { Description = "Crash in boss room", Category = "crash" },
                    _ => { }));

                Assert.AreEqual("crash", observedCategory);
            }
            finally
            {
                AnalyticsConfig.ServerUrl = previousUrl;
                AnalyticsConfig.Secret = previousSecret;
                AnalyticsConfig.UploadSecret = previousUploadSecret;
            }
        }

        [Test]
        public void ScreenshotService_HelpersScaleFormatScopeAndPruneSafely()
        {
            Assert.AreEqual(new Vector2Int(1920, 1080), FeedbackScreenshotService.ComputeScaledDimensions(3840, 2160, 1920));
            Assert.AreEqual(new Vector2Int(1080, 1920), FeedbackScreenshotService.ComputeScaledDimensions(1440, 2560, 1920));
            Assert.AreEqual(new Vector2Int(800, 600), FeedbackScreenshotService.ComputeScaledDimensions(800, 600, 1920));
            Assert.AreEqual(Vector2Int.zero, FeedbackScreenshotService.ComputeScaledDimensions(0, 100, 1920));

            Assert.AreEqual("0 B", FeedbackScreenshotService.FormatFileSize(0));
            Assert.AreEqual("512 B", FeedbackScreenshotService.FormatFileSize(512));
            Assert.AreEqual("2 KB", FeedbackScreenshotService.FormatFileSize(2048));
            Assert.AreEqual("1.5 MB", FeedbackScreenshotService.FormatFileSize(1572864));

            string managedSample = Path.Combine(FeedbackScreenshotService.CaptureDirectory, "shot_test.jpg");
            Assert.IsTrue(FeedbackScreenshotService.IsManagedCapturePath(managedSample));
            Assert.IsFalse(FeedbackScreenshotService.IsManagedCapturePath(Path.Combine(Application.temporaryCachePath, "other.jpg")));
            Assert.IsFalse(FeedbackScreenshotService.IsManagedCapturePath(Path.Combine(FeedbackScreenshotService.CaptureDirectory, "..", "escape.jpg")));

            string tempDir = Path.Combine(Application.temporaryCachePath, "ze-prune-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string oldManaged = Path.Combine(tempDir, "shot_old.jpg");
                string activeManaged = Path.Combine(tempDir, "pick_active.jpg");
                string unmanagedFile = Path.Combine(tempDir, "player_notes.txt");
                string freshManaged = Path.Combine(tempDir, "shot_fresh.jpg");
                File.WriteAllText(oldManaged, "old");
                File.WriteAllText(activeManaged, "active");
                File.WriteAllText(unmanagedFile, "keep");
                File.WriteAllText(freshManaged, "fresh");
                DateTime expired = DateTime.UtcNow.AddHours(-48);
                File.SetLastWriteTimeUtc(oldManaged, expired);
                File.SetLastWriteTimeUtc(activeManaged, expired);
                File.SetLastWriteTimeUtc(unmanagedFile, expired);

                FeedbackScreenshotService.RegisterActiveManagedFile(activeManaged);
                try
                {
                    int pruned = FeedbackScreenshotService.PruneOldCaptures(TimeSpan.FromHours(24), tempDir);
                    Assert.AreEqual(1, pruned);
                    Assert.IsFalse(File.Exists(oldManaged));
                    Assert.IsTrue(File.Exists(activeManaged), "Active draft attachments must never be pruned.");
                    Assert.IsTrue(File.Exists(unmanagedFile), "Non-managed files must never be pruned.");
                    Assert.IsTrue(File.Exists(freshManaged));
                }
                finally
                {
                    FeedbackScreenshotService.UnregisterActiveManagedFile(activeManaged);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void VisualResources_CreatesProceduralSpritesAndIconsAndReleasesCleanly()
        {
            try
            {
                Assert.IsNotNull(FeedbackVisualResources.RoundedFill16);
                Assert.IsNotNull(FeedbackVisualResources.RoundedBorder16);
                Assert.IsNotNull(FeedbackVisualResources.RoundedFill10);
                Assert.IsNotNull(FeedbackVisualResources.RoundedBorder10);
                Assert.IsNotNull(FeedbackVisualResources.RoundedPillFill);
                Assert.IsNotNull(FeedbackVisualResources.RoundedPillBorder);
                Assert.IsNotNull(FeedbackVisualResources.DropShadow);
                Assert.IsNotNull(FeedbackVisualResources.AccentGradient);

                foreach (FeedbackIconId icon in Enum.GetValues(typeof(FeedbackIconId)))
                {
                    Sprite s = FeedbackVisualResources.GetIcon(icon);
                    Assert.IsNotNull(s, icon.ToString());
                    Assert.Greater(s.rect.width, 0f);
                }
            }
            finally
            {
                FeedbackVisualResources.ReleaseAll();
            }
        }

        [Test]
        public void SubmissionController_IsolatesThrowingStatusPresenterAndStillCompletes()
        {
            string previousUrl = AnalyticsConfig.ServerUrl;
            string previousSecret = AnalyticsConfig.Secret;
            string previousUploadSecret = AnalyticsConfig.UploadSecret;
            try
            {
                AnalyticsConfig.ServerUrl = string.Empty;
                AnalyticsConfig.Secret = string.Empty;
                AnalyticsConfig.UploadSecret = string.Empty;

                bool completedCalled = false;
                var controller = new FeedbackSubmissionController(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true,
                    ShowUploadingStatus = true,
                    StatusPresenter = new ThrowingPresenter()
                });

                Exhaust(controller.Submit(
                    new FeedbackFormData { Description = "Test presenter fault tolerance" },
                    _ => completedCalled = true));

                Assert.IsTrue(completedCalled);
                Assert.IsFalse(controller.IsSubmitting);
            }
            finally
            {
                AnalyticsConfig.ServerUrl = previousUrl;
                AnalyticsConfig.Secret = previousSecret;
                AnalyticsConfig.UploadSecret = previousUploadSecret;
            }
        }

        [Test]
        public void NativeAttachmentPicker_ParsesSingleAndMultiSelectExplorerBuffers()
        {
            char[] single = "C:\\Shots\\frame1.png\0\0".ToCharArray();
            string[] singleResult = FeedbackNativeAttachmentPicker.ParseExplorerMultiSelectBuffer(single, 3);
            Assert.AreEqual(1, singleResult.Length);
            Assert.AreEqual("C:\\Shots\\frame1.png", singleResult[0]);

            char[] multi = "C:\\Shots\0a.png\0b.jpg\0c.jpeg\0\0".ToCharArray();
            string[] multiResult = FeedbackNativeAttachmentPicker.ParseExplorerMultiSelectBuffer(multi, 2);
            Assert.AreEqual(2, multiResult.Length);
            Assert.AreEqual(Path.Combine("C:\\Shots", "a.png"), multiResult[0]);
            Assert.AreEqual(Path.Combine("C:\\Shots", "b.jpg"), multiResult[1]);

            Assert.IsEmpty(FeedbackNativeAttachmentPicker.ParseExplorerMultiSelectBuffer(new[] { '\0', '\0' }, 3));
            Assert.IsEmpty(FeedbackNativeAttachmentPicker.ParseExplorerMultiSelectBuffer(multi, 0));
        }

        [Test]
        public void NativeAttachmentPicker_ParsesDelimitedPayloadsWithUnicodeAndSpaces()
        {
            char sep = FeedbackNativeAttachmentPicker.PathRecordSeparator;
            string payload = $"/Users/test/My Shots/截图 1.png{sep}/tmp/photo_2.jpg{sep}/tmp/photo_3.jpeg\n";
            string[] parsed = FeedbackNativeAttachmentPicker.ParseDelimitedPaths(payload, sep, 2);
            Assert.AreEqual(2, parsed.Length);
            Assert.AreEqual("/Users/test/My Shots/截图 1.png", parsed[0]);
            Assert.AreEqual("/tmp/photo_2.jpg", parsed[1]);

            string[] newlineParsed = FeedbackNativeAttachmentPicker.ParseDelimitedPaths("/a/1.png\n/b/2.jpg\r\n", '\n', 3);
            Assert.AreEqual(new[] { "/a/1.png", "/b/2.jpg" }, newlineParsed);

            Assert.IsEmpty(FeedbackNativeAttachmentPicker.ParseDelimitedPaths(string.Empty, sep, 3));
            Assert.IsEmpty(FeedbackNativeAttachmentPicker.ParseDelimitedPaths("\r\n", sep, 3));
            Assert.IsEmpty(FeedbackNativeAttachmentPicker.ParseDelimitedPaths(payload, sep, 0));
        }

        [Test]
        public void NativeAttachmentPicker_ResolvesPathExecutablesAndBuildsLinuxDialogCommands()
        {
            string found = FeedbackNativeAttachmentPicker.FindExecutableInPath(
                "zenity",
                "/empty::/usr/local/bin:/usr/bin",
                ':',
                p => p == Path.Combine("/usr/bin", "zenity"));
            Assert.AreEqual(Path.Combine("/usr/bin", "zenity"), found);
            Assert.IsNull(FeedbackNativeAttachmentPicker.FindExecutableInPath("zenity", "/usr/bin", ':', _ => false));

            Assert.IsTrue(FeedbackNativeAttachmentPicker.TryBuildLinuxDialogCommand(
                "/usr/bin/zenity", "/usr/bin/kdialog", 3, out string exeMulti, out string argsMulti, out char sepMulti));
            Assert.AreEqual("/usr/bin/zenity", exeMulti);
            StringAssert.Contains("--multiple", argsMulti);
            Assert.AreEqual(FeedbackNativeAttachmentPicker.PathRecordSeparator, sepMulti);

            Assert.IsTrue(FeedbackNativeAttachmentPicker.TryBuildLinuxDialogCommand(
                "/usr/bin/zenity", null, 1, out _, out string argsSingle, out _));
            StringAssert.DoesNotContain("--multiple", argsSingle);

            Assert.IsTrue(FeedbackNativeAttachmentPicker.TryBuildLinuxDialogCommand(
                null, "/usr/bin/kdialog", 2, out string kdeExe, out string kdeArgs, out char kdeSep));
            Assert.AreEqual("/usr/bin/kdialog", kdeExe);
            StringAssert.Contains("--multiple --separate-output", kdeArgs);
            Assert.AreEqual('\n', kdeSep);

            Assert.IsFalse(FeedbackNativeAttachmentPicker.TryBuildLinuxDialogCommand(null, null, 2, out _, out _, out _));
        }

        [Test]
        public void NativeAttachmentPicker_RoundTripsNullTerminatedUtf8()
        {
            const string sample = "/var/mobile/Containers/测试目录/frame 01.jpg";
            byte[] encoded = FeedbackNativeAttachmentPicker.EncodeNullTerminatedUtf8(sample);
            Assert.AreEqual(0, encoded[encoded.Length - 1]);

            IntPtr unmanaged = System.Runtime.InteropServices.Marshal.AllocHGlobal(encoded.Length);
            try
            {
                System.Runtime.InteropServices.Marshal.Copy(encoded, 0, unmanaged, encoded.Length);
                Assert.AreEqual(sample, FeedbackNativeAttachmentPicker.DecodeNullTerminatedUtf8(unmanaged));
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(unmanaged);
            }

            Assert.AreEqual(string.Empty, FeedbackNativeAttachmentPicker.DecodeNullTerminatedUtf8(IntPtr.Zero));
        }

        [Test]
        public void NativeAttachmentPicker_ShipsCrossPlatformPluginsWithUniversalMacBinary()
        {
            var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(FeedbackPanel).Assembly);
            Assert.IsNotNull(pkgInfo, "Could not resolve ZeroEngine.Feedback PackageInfo.");
            string packageRoot = pkgInfo.resolvedPath;
            Assert.IsTrue(File.Exists(Path.Combine(packageRoot, "Plugins", "macOS", "ZEFeedbackMacPicker.mm")));
            Assert.IsTrue(File.Exists(Path.Combine(packageRoot, "Plugins", "iOS", "ZEFeedbackPhotoPicker.mm")));
            Assert.IsTrue(File.Exists(Path.Combine(packageRoot, "Plugins", "Android", "ZEFeedbackPicker.java")));

            string macBinary = Path.Combine(
                packageRoot, "Plugins", "macOS", "ZEFeedbackMacPicker.bundle", "Contents", "MacOS", "ZEFeedbackMacPicker");
            Assert.IsTrue(File.Exists(macBinary), "Missing compiled universal macOS bundle binary.");

            byte[] header = File.ReadAllBytes(macBinary);
            Assert.GreaterOrEqual(header.Length, 28);
            uint magic = ReadBigEndianUInt32(header, 0);
            Assert.AreEqual(0xCAFEBABEu, magic, "ZEFeedbackMacPicker must be a universal fat Mach-O binary.");
            uint archCount = ReadBigEndianUInt32(header, 4);
            Assert.GreaterOrEqual(archCount, 2u);
            var cpuTypes = new HashSet<uint>();
            for (uint i = 0; i < archCount; i++)
            {
                cpuTypes.Add(ReadBigEndianUInt32(header, (int)(8 + i * 20)));
                int sliceOffset = (int)ReadBigEndianUInt32(header, (int)(8 + i * 20 + 8));
                AssertMacOsSliceMinVersionAtMost(header, sliceOffset, 12, 0, "ZEFeedbackMacPicker");
            }
            CollectionAssert.Contains(cpuTypes, 0x01000007u, "Missing x86_64 slice.");
            CollectionAssert.Contains(cpuTypes, 0x0100000Cu, "Missing arm64 slice.");
        }

        [Test]
        public void NativeAttachmentPicker_GuardsLinuxProcessSpawningAgainstIl2Cpp()
        {
            var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(FeedbackPanel).Assembly);
            Assert.IsNotNull(pkgInfo, "Could not resolve ZeroEngine.Feedback PackageInfo.");
            string pickerSource = File.ReadAllText(Path.Combine(pkgInfo.resolvedPath, "Runtime", "FeedbackNativeAttachmentPicker.cs"));
            StringAssert.Contains("#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR && !ENABLE_IL2CPP", pickerSource);
            StringAssert.Contains("#elif UNITY_STANDALONE_LINUX && !ENABLE_IL2CPP", pickerSource);
            StringAssert.DoesNotContain("#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR\r", pickerSource);
            StringAssert.DoesNotContain("#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR\n", pickerSource);
        }

        private static void AssertMacOsSliceMinVersionAtMost(byte[] data, int sliceOffset, int maxMajor, int maxMinor, string label)
        {
            uint magic = BitConverter.ToUInt32(data, sliceOffset);
            Assert.That(magic, Is.EqualTo(0xFEEDFACFu), $"{label} slice at {sliceOffset} must be 64-bit little-endian Mach-O.");
            uint ncmds = BitConverter.ToUInt32(data, sliceOffset + 16);
            int pos = sliceOffset + 32;
            bool found = false;
            for (uint c = 0; c < ncmds; c++)
            {
                uint cmd = BitConverter.ToUInt32(data, pos);
                uint cmdSize = BitConverter.ToUInt32(data, pos + 4);
                if (cmd == 0x32u) // LC_BUILD_VERSION
                {
                    uint platform = BitConverter.ToUInt32(data, pos + 8);
                    uint minos = BitConverter.ToUInt32(data, pos + 12);
                    if (platform == 1u) // PLATFORM_MACOS
                    {
                        int major = (int)(minos >> 16);
                        int minor = (int)((minos >> 8) & 0xFF);
                        Assert.That(major < maxMajor || (major == maxMajor && minor <= maxMinor), Is.True,
                            $"{label} slice minos {major}.{minor} exceeds macOS {maxMajor}.{maxMinor}.");
                        found = true;
                    }
                }
                else if (cmd == 0x24u) // LC_VERSION_MIN_MACOSX
                {
                    uint ver = BitConverter.ToUInt32(data, pos + 8);
                    int major = (int)(ver >> 16);
                    int minor = (int)((ver >> 8) & 0xFF);
                    Assert.That(major < maxMajor || (major == maxMajor && minor <= maxMinor), Is.True,
                        $"{label} slice minos {major}.{minor} exceeds macOS {maxMajor}.{maxMinor}.");
                    found = true;
                }
                pos += (int)cmdSize;
            }
            Assert.That(found, Is.True, $"{label} slice at {sliceOffset} is missing macOS deployment target load command.");
        }

        [Test]
        public void OpenCaptureNeeds_DecouplesBlurredBackdropFromAutoAttachScreenshot()
        {
            var defaultCfg = new FeedbackUiConfiguration
            {
                BackdropMode = FeedbackBackdropMode.BlurredScreen,
                AutoCaptureScreenshotOnOpen = true,
                EnableInGameScreenshot = true
            };
            DefaultFeedbackPanelView.ResolveOpenCaptureNeeds(defaultCfg, 0, out bool attach1, out bool blur1);
            Assert.IsTrue(attach1);
            Assert.IsTrue(blur1);

            var backdropOnlyCfg = new FeedbackUiConfiguration
            {
                BackdropMode = FeedbackBackdropMode.BlurredScreen,
                AutoCaptureScreenshotOnOpen = false,
                EnableInGameScreenshot = false
            };
            DefaultFeedbackPanelView.ResolveOpenCaptureNeeds(backdropOnlyCfg, 0, out bool attach2, out bool blur2);
            Assert.IsFalse(attach2);
            Assert.IsTrue(blur2, "BlurredScreen must still capture a backdrop frame when auto-attach is disabled.");

            var attachOnlyCfg = new FeedbackUiConfiguration
            {
                BackdropMode = FeedbackBackdropMode.Dim,
                AutoCaptureScreenshotOnOpen = true,
                EnableInGameScreenshot = true
            };
            DefaultFeedbackPanelView.ResolveOpenCaptureNeeds(attachOnlyCfg, 0, out bool attach3, out bool blur3);
            Assert.IsTrue(attach3);
            Assert.IsFalse(blur3);

            DefaultFeedbackPanelView.ResolveOpenCaptureNeeds(defaultCfg, 1, out bool attach4, out bool blur4);
            Assert.IsFalse(attach4, "Should not auto-attach when an attachment is already seeded.");
            Assert.IsTrue(blur4);
        }

        private static uint ReadBigEndianUInt32(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24)
                 | ((uint)data[offset + 1] << 16)
                 | ((uint)data[offset + 2] << 8)
                 | data[offset + 3];
        }

        private static IEnumerator CompleteSyntheticUpload(Action<bool> complete, bool succeeded)
        {
            complete(succeeded);
            yield break;
        }

        private sealed class IsolatedQueueScope : IDisposable
        {
            private readonly Dictionary<string, object> previous = new();
            private readonly string key = "ze-feedback-ui-" + Guid.NewGuid().ToString("N");
            private readonly string root;
            private readonly string previousUrl = AnalyticsConfig.ServerUrl;
            private readonly string previousSecret = AnalyticsConfig.Secret;
            private readonly string previousUploadSecret = AnalyticsConfig.UploadSecret;
            public string ZipPath { get; }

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
                Set("_backgroundRunning", true); // Synthetic uploads only, never start a network coroutine.
                AnalyticsConfig.ServerUrl = "http://127.0.0.1:1";
                AnalyticsConfig.Secret = string.Empty;
                AnalyticsConfig.UploadSecret = "synthetic-test-secret";
                root = Path.Combine(Application.temporaryCachePath, key);
                Directory.CreateDirectory(root);
                ZipPath = Path.Combine(root, "synthetic.zip");
                File.WriteAllText(ZipPath, "synthetic");
            }

            private static FieldInfo Field(string name) => typeof(FeedbackUploadQueue).GetField(name,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            public static void Set(string name, object value) => Field(name).SetValue(null, value);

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
                if (Path.GetFullPath(root).StartsWith(Path.GetFullPath(Application.temporaryCachePath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(root) == key && Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Test]
        public void Configuration_DefaultsToBlurredScreenBackdropMode()
        {
            var config = new FeedbackUiConfiguration();
            Assert.That(config.BackdropMode, Is.EqualTo(FeedbackBackdropMode.BlurredScreen));

            var theme = FeedbackUiTheme.CreatePreset(FeedbackThemePreset.Obsidian);
            try
            {
                Assert.That(theme.BackdropBlurStrength, Is.InRange(0.35f, 0.50f));
                Assert.That(theme.BackdropDesaturation, Is.InRange(0.50f, 0.75f));
                FeedbackScreenshotService.ResolveBlurParameters(theme.BackdropBlurStrength, out int maxDim, out int radius, out int passes);
                Assert.That(maxDim, Is.GreaterThanOrEqualTo(420));
                Assert.That(radius, Is.EqualTo(2));
                Assert.That(passes, Is.EqualTo(3));

                FeedbackScreenshotService.ResolveBlurParameters(0f, out _, out int zeroRadius, out int zeroPasses);
                Assert.That(zeroRadius, Is.EqualTo(0));
                Assert.That(zeroPasses, Is.EqualTo(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(theme);
            }
        }

        [Test]
        public void CreateBlurredBackdrop_DownscalesSmoothsHardEdgeAndDarkensCorners()
        {
            var source = new Texture2D(64, 36, TextureFormat.RGBA32, false);
            Texture2D blurred = null;
            try
            {
                var pixels = new Color32[64 * 36];
                for (int y = 0; y < 36; y++)
                {
                    for (int x = 0; x < 64; x++)
                        pixels[y * 64 + x] = x < 32 ? new Color32(20, 40, 220, 255) : new Color32(240, 240, 240, 255);
                }

                source.SetPixels32(pixels);
                source.Apply(false, false);

                blurred = FeedbackScreenshotService.CreateBlurredBackdrop(
                    source,
                    maxDimension: 32,
                    radius: 3,
                    passes: 3,
                    desaturate: 0.62f,
                    cornerVignette: 0.46f,
                    grainAmplitude: 0f,
                    makeNoLongerReadable: false);

                Assert.That(blurred, Is.Not.Null);
                Assert.That(blurred.width, Is.EqualTo(32));
                Assert.That(blurred.height, Is.EqualTo(18));

                Color32 midLeft = blurred.GetPixel(15, 9);
                Color32 midRight = blurred.GetPixel(16, 9);
                Color32 centerBright = blurred.GetPixel(24, 9);
                Color32 cornerBright = blurred.GetPixel(31, 0);

                Assert.That(midLeft.a, Is.EqualTo(255));
                Assert.That(Mathf.Abs(midRight.r - midLeft.r), Is.LessThan(60), "Hard step edge must be smoothed across the seam.");
                Assert.That(cornerBright.r, Is.LessThan(centerBright.r), "Corner vignette should soften outer corners relative to center.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
                if (blurred != null)
                    UnityEngine.Object.DestroyImmediate(blurred);
            }
        }

        [Test]
        public void DefaultView_AppliesBackdropModesAndSwapsTintWhenBlurredTextureArrives()
        {
            var activeScene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
            bool wasDirty = activeScene.isDirty;
            var root = UnityEditor.EditorUtility.CreateGameObjectWithHideFlags(
                "FeedbackBackdropTestRoot", HideFlags.HideAndDontSave, typeof(RectTransform));
            var theme = FeedbackUiTheme.CreatePreset(FeedbackThemePreset.CrimsonInk);
            Texture2D sample = null;
            try
            {
                var parent = (RectTransform)root.transform;

                var transparentView = DefaultFeedbackPanelView.Create(parent, new FeedbackUiConfiguration
                {
                    Theme = theme,
                    BackdropMode = FeedbackBackdropMode.Transparent,
                    AutoCaptureScreenshotOnOpen = false
                });
                var transparentTint = transparentView.transform.Find("BackdropTint").GetComponent<UnityEngine.UI.Image>();
                Assert.That(transparentTint.color.a, Is.EqualTo(0f));
                Assert.That(transparentView.HasBlurredBackdrop, Is.False);
                UnityEngine.Object.DestroyImmediate(transparentView.gameObject);

                var dimView = DefaultFeedbackPanelView.Create(parent, new FeedbackUiConfiguration
                {
                    Theme = theme,
                    BackdropMode = FeedbackBackdropMode.Dim,
                    AutoCaptureScreenshotOnOpen = false
                });
                var dimTint = dimView.transform.Find("BackdropTint").GetComponent<UnityEngine.UI.Image>();
                Assert.That(dimTint.color, Is.EqualTo(theme.OverlayColor));
                UnityEngine.Object.DestroyImmediate(dimView.gameObject);

                var blurView = DefaultFeedbackPanelView.Create(parent, new FeedbackUiConfiguration
                {
                    Theme = theme,
                    BackdropMode = FeedbackBackdropMode.BlurredScreen,
                    AutoCaptureScreenshotOnOpen = false
                });
                var blurTint = blurView.transform.Find("BackdropTint").GetComponent<UnityEngine.UI.Image>();
                Assert.That(blurTint.color, Is.EqualTo(theme.OverlayColor), "Falls back to Dim tint until a blurred frame is supplied.");
                Assert.That(blurView.HasBlurredBackdrop, Is.False);

                sample = new Texture2D(16, 9, TextureFormat.RGBA32, false);
                blurView.ApplyBackdropTexture(sample);
                Assert.That(blurView.HasBlurredBackdrop, Is.True);
                Assert.That(blurTint.color, Is.EqualTo(theme.BlurredOverlayColor));
                Assert.That(blurView.transform.Find("SafeArea/PanelShadow"), Is.Not.Null);
                Assert.That(blurView.transform.Find("SafeArea/Panel/TopHighlight"), Is.Not.Null);
                UnityEngine.Object.DestroyImmediate(blurView.gameObject);
            }
            finally
            {
                if (sample != null) UnityEngine.Object.DestroyImmediate(sample);
                UnityEngine.Object.DestroyImmediate(theme);
                UnityEngine.Object.DestroyImmediate(root);
                if (!wasDirty && activeScene.IsValid() && activeScene.isDirty && string.IsNullOrEmpty(activeScene.path))
                {
                    UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                        UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                        UnityEditor.SceneManagement.NewSceneMode.Single);
                }
            }
        }

        [Test]
        public void IosPhotoPickerPlugin_EnablesObjcExceptionsAndGuardsTryCatch()
        {
            var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(FeedbackPanel).Assembly);
            Assert.IsNotNull(pkgInfo, "Could not resolve ZeroEngine.Feedback PackageInfo.");
            string fullPluginPath = Path.Combine(pkgInfo.resolvedPath, "Plugins", "iOS", "ZEFeedbackPhotoPicker.mm");
            string fullMetaPath = fullPluginPath + ".meta";
            Assert.That(File.Exists(fullPluginPath), Is.True, "Missing iOS photo picker plugin source.");
            Assert.That(File.Exists(fullMetaPath), Is.True, "Missing iOS photo picker plugin meta.");

            string metaText = File.ReadAllText(fullMetaPath);
            StringAssert.Contains("-fobjc-arc", metaText);
            StringAssert.Contains("-fobjc-exceptions", metaText);

            string sourceText = File.ReadAllText(fullPluginPath);
            StringAssert.Contains("#if __has_feature(objc_exceptions)", sourceText);
            StringAssert.Contains("presenter.presentedViewController != nil", sourceText);
        }

        [Test]
        public void NativeAttachmentPicker_SingleSelectStopsAtFirstNullDespiteDirtyTrailingBuffer()
        {
            char[] dirty = "C:\\Shots\\single.png\0GARBAGE_HEAP_BYTES\0\0".ToCharArray();
            string[] single = FeedbackNativeAttachmentPicker.ParseSingleSelectBuffer(dirty);
            Assert.AreEqual(new[] { "C:\\Shots\\single.png" }, single);
        }

        [Test]
        public void ScreenshotService_RejectsOversizedPngAndJpegDimensionsBeforeDecode()
        {
            // Minimal 24-byte PNG header claiming 20000x10000 pixels (exceeds MaxDecodeDimension & MaxDecodePixels).
            byte[] hugePng =
            {
                0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
                0x00, 0x00, 0x00, 0x0D, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
                0x00, 0x00, 0x4E, 0x20, // 20000
                0x00, 0x00, 0x27, 0x10  // 10000
            };
            Assert.IsTrue(FeedbackScreenshotService.TryReadImageDimensions(hugePng, out int w, out int h));
            Assert.AreEqual(20000, w);
            Assert.AreEqual(10000, h);
            Assert.IsFalse(FeedbackScreenshotService.IsWithinDecodePixelBudget(hugePng));

            byte[] okPng =
            {
                0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
                0x00, 0x00, 0x00, 0x0D, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
                0x00, 0x00, 0x07, 0x80, // 1920
                0x00, 0x00, 0x04, 0x38  // 1080
            };
            Assert.IsTrue(FeedbackScreenshotService.IsWithinDecodePixelBudget(okPng));
        }

        [Test]
        public void ShortcutInput_BlocksEscapeAndQuickSubmitDuringImeComposition()
        {
            try
            {
                FeedbackShortcutInput.ResetRuntimeState();
                FeedbackShortcutInput.ImeComposingOverrideForTests = () => true;
                FeedbackShortcutInput.RawEscapeOverrideForTests = () => true;
                FeedbackShortcutInput.RawQuickSubmitOverrideForTests = () => true;

                Assert.IsFalse(FeedbackShortcutInput.TryConsumeEscape(), "Escape must be ignored while IME is composing.");
                Assert.IsFalse(FeedbackShortcutInput.WasQuickSubmitPressed(), "QuickSubmit must be ignored while IME is composing.");

                // Immediate exit frame (same frame after composition clears) remains blocked.
                FeedbackShortcutInput.ImeComposingOverrideForTests = () => false;
                Assert.IsFalse(FeedbackShortcutInput.TryConsumeEscape(), "Escape on IME exit frame must stay suppressed.");
            }
            finally
            {
                FeedbackShortcutInput.ResetRuntimeState();
            }
        }

        [Test]
        public void StatusCoordinator_CleansStoppedEntries_UsesLanguageResolver_AndIsolatesPresenterExceptions()
        {
            using (var queue = new IsolatedQueueScope())
            {
                var presenter = new RecordingPresenter();
                FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = false,
                    ShowUploadFailureCodes = true,
                    LanguageCodeResolver = () => "zh-CN",
                    StatusPresenter = presenter
                });
                FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("fail-zh", false, FeedbackSubmissionFailure.InvalidRequest));
                Assert.AreEqual(1, presenter.Count);
                StringAssert.EndsWith("（F001）", presenter.Texts[0], "Chinese failure code must use full-width parentheses even in legacy mode.");

                // Stopped state releases static tracking.
                FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true,
                    StatusPresenter = presenter
                });
                FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("stop-1", true, FeedbackSubmissionFailure.None));
                Assert.AreEqual(1, FeedbackStatusCoordinator.TrackedSubmissionCount);
                var stoppedPending = new FeedbackUploadQueue.PendingUpload
                {
                    submissionId = "stop-1",
                    deliveryState = FeedbackDeliveryState.Stopped,
                    lastFailureCode = "F201"
                };
                ConstructorInfo statusCtor = typeof(FeedbackSubmissionStatus).GetConstructor(
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(FeedbackUploadQueue.PendingUpload) },
                    null);
                Assert.IsNotNull(statusCtor);
                var stoppedStatus = (FeedbackSubmissionStatus)statusCtor.Invoke(new object[] { stoppedPending });
                FeedbackStatusCoordinator.HandleDeliveryState(stoppedStatus);
                Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);

                // Throwing presenter does not propagate or leave submission tracked.
                FeedbackStatusCoordinator.Configure(new FeedbackUiConfiguration
                {
                    UseDeliveryStatus = true,
                    StatusPresenter = new ThrowingPresenter()
                });
                FeedbackStatusCoordinator.HandleLocalResult(new FeedbackSubmissionResult("throw-1", true, FeedbackSubmissionFailure.None));
                Assert.DoesNotThrow(() => FeedbackStatusCoordinator.HandleUploadSucceeded(new FeedbackUploadCompletion("throw-1")));
                Assert.AreEqual(0, FeedbackStatusCoordinator.TrackedSubmissionCount);
            }
        }

        [Test]
        public void VisualResources_UsesDistinctDefaultLocaleCacheKey()
        {
            Assert.AreEqual("zh", FeedbackVisualResources.GetLocaleCacheKey("zh-CN"));
            Assert.AreEqual("ja", FeedbackVisualResources.GetLocaleCacheKey("ja-JP"));
            Assert.AreEqual("ko", FeedbackVisualResources.GetLocaleCacheKey("ko-KR"));
            Assert.AreEqual("ru", FeedbackVisualResources.GetLocaleCacheKey("ru-RU"));
            Assert.AreEqual("default", FeedbackVisualResources.GetLocaleCacheKey("en-US"));
            Assert.AreEqual("default", FeedbackVisualResources.GetLocaleCacheKey("de-DE"));
        }

        [Test]
        public void HistoryCardBuilder_MapsPackageCreationFailureToStorageInsteadOfServer()
        {
            string pkgHint = FeedbackHistoryCardBuilder.FailureHint(FeedbackFailureCodes.PackageCreation, "zh-CN");
            string storageHint = FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Storage, "zh-CN");
            Assert.AreEqual(storageHint, pkgHint);
        }

        [Test]
        public void StartAsyncJpgSave_EncodesExpectedOrientationAndCancelCleansUp()
        {
            string tempDir = Path.Combine(Application.temporaryCachePath, "ze-async-jpg-" + Guid.NewGuid().ToString("N"));
            var source = new Texture2D(64, 36, TextureFormat.RGBA32, false);
            var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                var pixels = new Color32[64 * 36];
                for (int y = 0; y < 36; y++)
                {
                    // Bottom half (y < 18) blue, top half (y >= 18) red in Unity Texture2D coordinates.
                    Color32 rowColor = y >= 18 ? new Color32(220, 30, 30, 255) : new Color32(30, 60, 230, 255);
                    for (int x = 0; x < 64; x++)
                        pixels[y * 64 + x] = rowColor;
                }
                source.SetPixels32(pixels);
                source.Apply(false, false);

                FeedbackScreenshotService.FeedbackPendingEncode pending = FeedbackScreenshotService.StartAsyncJpgSave(
                    source,
                    maxDimension: 1920,
                    flipVertical: false,
                    directoryOverride: tempDir);
                Assert.IsNotNull(pending);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!pending.IsCompleted && sw.ElapsedMilliseconds < 5000)
                {
                    if (pending.NeedsMainThreadFallback)
                        pending.CompleteMainThreadFallbackIfNeeded();
                    System.Threading.Thread.Sleep(5);
                }

                Assert.IsTrue(pending.IsCompleted, "Background JPEG encode should complete promptly.");
                Assert.IsTrue(pending.Succeeded, "Background JPEG encode should succeed.");
                Assert.IsTrue(File.Exists(pending.TargetPath), "Encoded JPEG must exist at target path.");
                Assert.IsFalse(File.Exists(pending.TargetPath + ".tmp"), "Temporary staging file must not remain.");
                Assert.Greater(pending.ByteSize, 0);

                byte[] jpgBytes = File.ReadAllBytes(pending.TargetPath);
                Assert.IsTrue(decoded.LoadImage(jpgBytes, markNonReadable: false));
                Color32 topSample = decoded.GetPixel(32, 27);
                Color32 bottomSample = decoded.GetPixel(32, 9);
                Assert.Greater(topSample.r, 150, "Top half of encoded JPEG must stay red (no accidental vertical flip).");
                Assert.Less(topSample.b, 80);
                Assert.Greater(bottomSample.b, 150, "Bottom half of encoded JPEG must stay blue.");
                Assert.Less(bottomSample.r, 80);

                pending.CancelAndCleanup();
                FeedbackScreenshotService.UnregisterActiveManagedFile(pending.TargetPath);
                Assert.IsTrue(pending.IsCompleted, "Cancelled encode must reach terminal IsCompleted state.");
                Assert.IsFalse(pending.Succeeded, "Cancelled encode must not report Succeeded after deleting file.");
                Assert.IsFalse(File.Exists(pending.TargetPath), "CancelAndCleanup must remove the written managed capture.");

                // Orphan .jpg.tmp files must be pruned when expired, while active staging targets stay protected.
                string orphanTmp = Path.Combine(tempDir, "shot_orphan.jpg.tmp");
                string activeTarget = Path.Combine(tempDir, "shot_writing.jpg");
                string activeTmp = activeTarget + ".tmp";
                File.WriteAllText(orphanTmp, "orphan");
                File.WriteAllText(activeTmp, "writing");
                DateTime expired = DateTime.UtcNow.AddHours(-48);
                File.SetLastWriteTimeUtc(orphanTmp, expired);
                File.SetLastWriteTimeUtc(activeTmp, expired);

                FeedbackScreenshotService.RegisterActiveManagedFile(activeTarget);
                try
                {
                    int pruned = FeedbackScreenshotService.PruneOldCaptures(TimeSpan.FromHours(24), tempDir);
                    Assert.AreEqual(1, pruned);
                    Assert.IsFalse(File.Exists(orphanTmp), "Expired orphan .tmp file must be pruned.");
                    Assert.IsTrue(File.Exists(activeTmp), "Active staging .tmp file must be protected from pruning.");
                }
                finally
                {
                    FeedbackScreenshotService.UnregisterActiveManagedFile(activeTarget);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
                UnityEngine.Object.DestroyImmediate(decoded);
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        private static void Exhaust(IEnumerator coroutine)
        {
            while (coroutine.MoveNext())
            {
                if (coroutine.Current is IEnumerator nested)
                    Exhaust(nested);
            }
        }

        private sealed class SyntheticTextResolver : IFeedbackTextResolver
        {
            public string Resolve(FeedbackTextId textId) => textId.ToString();
        }

        private sealed class RecordingPresenter : IFeedbackStatusPresenter
        {
            public readonly System.Collections.Generic.List<FeedbackTextId> Statuses = new();
            public readonly System.Collections.Generic.List<string> Texts = new();
            public int Count => Statuses.Count;

            public void Show(FeedbackTextId status, string text)
            {
                Statuses.Add(status);
                Texts.Add(text);
            }
        }

        private sealed class RecordingDecorator : IFeedbackRequestDecorator
        {
            public bool Called;

            public void Decorate(FeedbackSubmissionRequest request)
            {
                Called = true;
                request.UserName = "Tester";
            }
        }

        private sealed class LambdaDecorator : IFeedbackRequestDecorator
        {
            private readonly Action<FeedbackSubmissionRequest> _action;

            public LambdaDecorator(Action<FeedbackSubmissionRequest> action) => _action = action;

            public void Decorate(FeedbackSubmissionRequest request) => _action?.Invoke(request);
        }

        private sealed class ThrowingPresenter : IFeedbackStatusPresenter
        {
            public void Show(FeedbackTextId status, string text) => throw new InvalidOperationException("Synthetic presenter failure");
        }

        [Test]
        public void ResolveEllipsisOverflowMode_FallsBackToTruncateWhenFontLacksEllipsisGlyph()
        {
            var emptyFont = ScriptableObject.CreateInstance<TMPro.TMP_FontAsset>();
            try
            {
                emptyFont.atlasPopulationMode = TMPro.AtlasPopulationMode.Static;
                var mode = DefaultFeedbackPanelView.ResolveEllipsisOverflowMode(emptyFont);
                Assert.That(mode, Is.EqualTo(TMPro.TextOverflowModes.Truncate).Or.EqualTo(TMPro.TextOverflowModes.Ellipsis));
                if (TMPro.TMP_Settings.instance == null)
                    Assert.AreEqual(TMPro.TextOverflowModes.Truncate, mode);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(emptyFont);
            }
        }

        [Test]
        public void RestoreDraft_WithFontlessOrNullTextComponent_DoesNotThrowAndPreservesText()
        {
            var activeScene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
            bool wasDirty = activeScene.isDirty;
            var go = UnityEditor.EditorUtility.CreateGameObjectWithHideFlags(
                "FontlessInputTest", HideFlags.HideAndDontSave);
            try
            {
                var input = go.AddComponent<TMPro.TMP_InputField>();
                // textComponent is null — SetInputTextSafely must not touch caretPosition/stringPosition and throw.
                var method = typeof(DefaultFeedbackPanelView).GetMethod(
                    "SetInputTextSafely",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(method);
                Assert.DoesNotThrow(() => method.Invoke(null, new object[] { input, "草稿文本123" }));
                Assert.AreEqual("草稿文本123", input.text);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                if (!wasDirty && activeScene.IsValid() && activeScene.isDirty && string.IsNullOrEmpty(activeScene.path))
                {
                    UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                        UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                        UnityEditor.SceneManagement.NewSceneMode.Single);
                }
            }
        }
    }
}
