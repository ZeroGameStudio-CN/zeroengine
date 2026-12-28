using System;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using ZGS.Analytics;

namespace ZeroEngine.Feedback.Tests.Editor
{
    [TestFixture]
    public sealed class FeedbackAutomationSurfaceTests
    {
        private bool _wasSceneDirty;

        [SetUp]
        public void SetUp()
        {
            _wasSceneDirty = EditorSceneManager.GetActiveScene().isDirty;
        }

        [TearDown]
        public void TearDown()
        {
            FeedbackPanel.Close(force: true);
            FeedbackPanel.ClearDraft();
            var scene = EditorSceneManager.GetActiveScene();
            if (!_wasSceneDirty && scene.IsValid() && scene.isDirty && string.IsNullOrEmpty(scene.path))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        [Test]
        public void DefaultFeedbackPanelView_ExposesReflectionFreeAutomationSurface()
        {
            var root = EditorUtility.CreateGameObjectWithHideFlags(
                "FeedbackAutomationSurfaceTestRoot", HideFlags.HideAndDontSave, typeof(RectTransform));
            var theme = FeedbackUiTheme.CreatePreset(FeedbackThemePreset.CrimsonInk);
            DefaultFeedbackPanelView view = null;
            try
            {
                view = DefaultFeedbackPanelView.Create(
                    (RectTransform)root.transform,
                    new FeedbackUiConfiguration
                    {
                        Theme = theme,
                        EnableInGameScreenshot = false,
                        AutoCaptureScreenshotOnOpen = false,
                        PreserveDraftOnClose = false
                    });
                Assert.IsNotNull(view);
                Assert.IsNotNull(view.DescriptionInput);
                Assert.IsNotNull(view.SendButton);
                Assert.IsNotNull(view.CancelButton);
                Assert.IsFalse(view.IsReadyToSubmit, "Empty description must not be ready to submit.");
                Assert.IsFalse(view.TryTriggerSend(), "Empty description must not trigger send.");

                view.DescriptionInput.text = "Automated E2E test report";
                Assert.IsTrue(view.IsReadyToSubmit);
                Assert.AreEqual(0, view.GetAttachmentPathsSnapshot().Count);

                FeedbackSubmissionResult? observed = null;
                Action<FeedbackSubmissionResult> handler = r => observed = r;
                FeedbackPanel.LocalSubmissionCompleted += handler;
                try
                {
                    FeedbackPanel.NotifyLocalSubmissionCompleted(
                        new FeedbackSubmissionResult("sub-1234", true, FeedbackSubmissionFailure.None));
                    Assert.IsTrue(observed.HasValue);
                    Assert.AreEqual("sub-1234", observed.Value.SubmissionId);
                    Assert.IsTrue(observed.Value.AcceptedLocally);
                }
                finally
                {
                    FeedbackPanel.LocalSubmissionCompleted -= handler;
                }
            }
            finally
            {
                if (view != null) UnityEngine.Object.DestroyImmediate(view.gameObject);
                UnityEngine.Object.DestroyImmediate(theme);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
