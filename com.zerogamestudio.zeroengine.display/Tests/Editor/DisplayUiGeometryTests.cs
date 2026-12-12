using NUnit.Framework;
using UnityEditor;
using ZeroEngine.EditorUI;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Display.Editor;
using ZeroEngine.Display.UI;

namespace ZeroEngine.Display.Tests
{
    public sealed class DisplayUiGeometryTests
    {
        [Test]
        public void SafeAreaAndEdgeToEdgeAnchors_ComputeExactNormalizedBounds()
        {
            var screen = new Vector2(2000f, 1000f);
            var safe = new Rect(100f, 50f, 1800f, 900f);

            SafeAreaGeometry.CalculateSafeAreaAnchors(
                safe, screen, true, true, true, true, out Vector2 min, out Vector2 max);

            Assert.That(min.x, Is.EqualTo(0.05f).Within(0.0001f));
            Assert.That(min.y, Is.EqualTo(0.05f).Within(0.0001f));
            Assert.That(max.x, Is.EqualTo(0.95f).Within(0.0001f));
            Assert.That(max.y, Is.EqualTo(0.95f).Within(0.0001f));

            bool ok = SafeAreaGeometry.TryCalculateEdgeToEdgeAnchors(min, max, out Vector2 edgeMin, out Vector2 edgeMax);
            Assert.That(ok, Is.True);
            Assert.That(edgeMin.x, Is.EqualTo(-0.05f / 0.9f).Within(0.0001f));
            Assert.That(edgeMax.x, Is.EqualTo(0.95f / 0.9f).Within(0.0001f));
        }

        [Test]
        public void CornerGuardShift_AvoidsSafeAreaDoubleDeduction_AndAppliesRoundedCornerClearance()
        {
            var insets = new MobileScreenInsets(
                safeArea: new Rect(80f, 40f, 2240f, 1000f),
                screenSize: new Vector2(2400f, 1080f),
                topLeft: default,
                topRight: new ScreenRoundedCorner(new Vector2(2300f, 980f), 100f),
                bottomLeft: default,
                bottomRight: default,
                density: 2f,
                source: ScreenInsetsSource.AndroidRoundedCorners,
                applyCornerComfort: true);

            // Target already inside SafeArea (xMax = 2200 <= 2320 - 24 = 2296, yMax = 960 <= 1040 - 24 = 1016):
            // must receive ZERO shift!
            var insideTarget = Rect.MinMaxRect(2100f, 880f, 2200f, 960f);
            Vector2 insideShift = SafeAreaGeometry.CalculateCornerGuardShift(
                insideTarget, insets, DisplayScreenCorner.TopRight, comfortPixels: 24f);
            Assert.That(insideShift, Is.EqualTo(Vector2.zero));

            // Target tucked right into the top-right corner gets pushed left/down clear of safe area and rounded corner
            var cornerTarget = Rect.MinMaxRect(2280f, 1000f, 2390f, 1070f);
            Vector2 cornerShift = SafeAreaGeometry.CalculateCornerGuardShift(
                cornerTarget, insets, DisplayScreenCorner.TopRight, comfortPixels: 24f);
            Assert.That(cornerShift.x, Is.LessThan(0f));
            Assert.That(cornerShift.y, Is.LessThan(0f));
        }

        [Test]
        public void TouchKeyboardAvoidance_ShiftsOnlyOccludedFields_AndAdapterRestoresBaseline()
        {
            Assert.That(TouchKeyboardAvoidance.ComputeShiftPixels(true, 600f, 1000f, 0.45f, 500f), Is.EqualTo(0f));
            Assert.That(TouchKeyboardAvoidance.ComputeShiftPixels(true, 200f, 1000f, 0.45f, 500f), Is.EqualTo(250f).Within(0.01f));
            Assert.That(TouchKeyboardAvoidance.ComputeShiftPixels(false, 200f, 1000f, 0.45f, 500f), Is.EqualTo(0f));

            var go = new GameObject("KeyboardPanel", typeof(RectTransform));
            try
            {
                var rt = go.GetComponent<RectTransform>();
                rt.anchoredPosition = new Vector2(10f, 20f);
                var adapter = go.AddComponent<TouchKeyboardAvoidanceAdapter>();

                adapter.ApplyShiftForField(true, 200f, 1000f);
                Assert.That(rt.anchoredPosition.y, Is.GreaterThan(20f));

                adapter.RestoreBaseline();
                Assert.That(rt.anchoredPosition, Is.EqualTo(new Vector2(10f, 20f)));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ResponsiveCanvasScaler_ExpandsOnAlternateAspect_AndRestoresOnDisable()
        {
            var go = new GameObject("ResponsiveCanvas", typeof(Canvas), typeof(CanvasScaler));
            try
            {
                var scaler = go.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;

                var responsive = go.AddComponent<ResponsiveCanvasScaler>();
                responsive.ApplyForViewport(new Vector2Int(1920, 1200), allowExpand: true);
                Assert.That(scaler.screenMatchMode, Is.EqualTo(CanvasScaler.ScreenMatchMode.Expand));

                responsive.RestoreAuthoredMode();
                Assert.That(scaler.screenMatchMode, Is.EqualTo(CanvasScaler.ScreenMatchMode.MatchWidthOrHeight));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void DisplayPolicyPanel_OffersReadOnlyValidationOnDemand()
        {
            var provider = new DisplayPolicyWorkspaceProvider();
            Assert.That(provider.CreatePanel("unknown"), Is.Null);
            using var panel = provider.CreatePanel("validate-display-policy");
            Assert.That(panel, Is.Not.Null);
            var owner = ScriptableObject.CreateInstance<EditorWindow>();
            try
            {
                EditorWorkspaceAction action = null;
                var context = new EditorWorkspacePanelContext(
                    owner, "com.zerogamestudio.zeroengine.display", "validate-display-policy",
                    (candidate, _) => { action = candidate; return false; });

                panel.OnGUI(context);

                Assert.That(action, Is.Not.Null);
                Assert.That(action.Enabled, Is.True);
                Assert.That(action.Safety, Is.EqualTo(EditorWorkspaceActionSafety.ReadOnly));
                Assert.That(action.Execute, Is.EqualTo((System.Action)DisplayPolicyAssetValidator.ValidateAllProjectAssets));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void EditorPreviewAndValidator_DoNotLeakState()
        {
            var asset = ScriptableObject.CreateInstance<DisplayPolicyAsset>();
            try
            {
                Assert.That(DisplayPolicyAssetValidator.ValidateAsset(asset), Is.Empty);
                using (DisplayResolutionPreview.BeginPreviewScope(new Vector2Int(1280, 800)))
                {
                    Assert.That(DisplayResolutionPreview.IsPreviewActive, Is.True);
                    Assert.That(DisplayResolutionPreview.PreviewViewport, Is.EqualTo(new Vector2Int(1280, 800)));
                }
                Assert.That(DisplayResolutionPreview.IsPreviewActive, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }
    }
}
