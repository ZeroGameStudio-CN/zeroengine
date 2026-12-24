using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.Editor;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Dashboard.Tests.Editor
{
    [TestFixture]
    public sealed class EditorWorkspaceVisualElementHostTests
    {
        [SetUp]
        public void SetUp()
        {
            NativeTestPanel.ResetCounters();
            LegacyTestPanel.ResetCounters();
            ThrowingViewPanel.ResetCounters();
            NullViewPanel.ResetCounters();
            ReentrantRedirectPanel.ResetCounters();
            ThrowingRoutePanel.ResetCounters();
            TickRedirectThenThrowPanel.ResetCounters();
            MutualLoopPanelA.ResetCounters();
            MutualLoopPanelB.ResetCounters();
            SamePanelSubrouteAliasPanel.ResetCounters();
        }

        [Test]
        public void NativeVisualElementPanel_MountsOnceWithoutOuterScrollView_AndDeliversRoutes()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("native", "原生面板", "workspace.uitk.native"),
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"));

                var routeNavigator = (IEditorWorkspaceRouteNavigator)window;
                bool navigated = routeNavigator.TryShowWorkspace(
                    new EditorWorkspaceRoute("project.uitk", "native", "dt1/abc123/WeaponData"));
                Assert.That(navigated, Is.True);

                window.SyncDashboardHostState();
                window.SyncDashboardHostState();

                Assert.That(NativeTestPanel.ActivateCount, Is.EqualTo(1));
                Assert.That(NativeTestPanel.CreateViewCount, Is.EqualTo(1), "CreateWorkspaceView must run at most once per activation.");
                Assert.That(NativeTestPanel.ReceivedRoutes, Is.EqualTo(new[] { "dt1/abc123/WeaponData" }));

                VisualElement viewport = window.rootVisualElement.Q("ze-dashboard-native-viewport");
                VisualElement nativeShell = window.rootVisualElement.Q("ze-dashboard-native-shell");
                VisualElement legacyHost = window.rootVisualElement.Q("ze-dashboard-legacy-panel");
                Assert.That(viewport, Is.Not.Null);
                Assert.That(viewport.childCount, Is.EqualTo(1));
                Assert.That(viewport[0].name, Is.EqualTo("native-test-root"));
                Assert.That(nativeShell.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(legacyHost.style.display.value, Is.EqualTo(DisplayStyle.None));

                for (VisualElement cursor = viewport; cursor != null; cursor = cursor.parent)
                    Assert.That(cursor, Is.Not.InstanceOf<ScrollView>(), "Native viewport must never be wrapped by an outer ScrollView.");
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void SwitchingBetweenNativeAndLegacyPanels_SymmetricallyDeactivatesAndDisposes()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("native", "原生面板", "workspace.uitk.native"),
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "native"), Is.True);
                Assert.That(NativeTestPanel.CreateViewCount, Is.EqualTo(1));

                Assert.That(navigator.TryShowWorkspace("project.uitk", "legacy"), Is.True);
                Assert.That(NativeTestPanel.DeactivateCount, Is.EqualTo(1));
                Assert.That(NativeTestPanel.DisposeCount, Is.EqualTo(1));
                Assert.That(LegacyTestPanel.ActivateCount, Is.EqualTo(1));

                VisualElement viewport = window.rootVisualElement.Q("ze-dashboard-native-viewport");
                VisualElement nativeShell = window.rootVisualElement.Q("ze-dashboard-native-shell");
                VisualElement legacyHost = window.rootVisualElement.Q("ze-dashboard-legacy-panel");
                Assert.That(viewport.childCount, Is.EqualTo(0));
                Assert.That(nativeShell.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(legacyHost.style.display.value, Is.EqualTo(DisplayStyle.Flex));

                // Switch back to native -> fresh mount cleanly
                Assert.That(navigator.TryShowWorkspace("project.uitk", "native"), Is.True);
                Assert.That(LegacyTestPanel.DeactivateCount, Is.EqualTo(1));
                Assert.That(LegacyTestPanel.DisposeCount, Is.EqualTo(1));
                Assert.That(NativeTestPanel.CreateViewCount, Is.EqualTo(2));
                Assert.That(viewport.childCount, Is.EqualTo(1));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void ThrowingNativeView_IsIsolatedWithoutBreakingHost()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"),
                    Panel("throwing", "异常面板", "workspace.uitk.throwing"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "throwing"), Is.True);

                var failed = GetPrivateField<HashSet<string>>(window, "_failedWorkspacePanels");
                Assert.That(failed.Contains("project.uitk/throwing"), Is.True);
                Assert.That(ThrowingViewPanel.DeactivateCount, Is.EqualTo(1));
                Assert.That(ThrowingViewPanel.DisposeCount, Is.EqualTo(1));
                Assert.That(navigator.TryShowWorkspace("project.uitk", "throwing"), Is.False,
                    "Subsequent route navigation to a failed panel should return false so callers can fall back.");

                VisualElement nativeShell = window.rootVisualElement.Q("ze-dashboard-native-shell");
                VisualElement legacyHost = window.rootVisualElement.Q("ze-dashboard-legacy-panel");
                Assert.That(nativeShell.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(legacyHost.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void NullNativeView_FallsBackGracefullyToLegacyHost()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(Panel("nullview", "回退面板", "workspace.uitk.null"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "nullview"), Is.True);

                var failed = GetPrivateField<HashSet<string>>(window, "_failedWorkspacePanels");
                Assert.That(failed, Is.Empty);
                Assert.That(NullViewPanel.CreateViewCount, Is.EqualTo(1));

                VisualElement nativeShell = window.rootVisualElement.Q("ze-dashboard-native-shell");
                VisualElement legacyHost = window.rootVisualElement.Q("ze-dashboard-legacy-panel");
                Assert.That(nativeShell.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(legacyHost.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void ReentrantNavigationDuringCreateWorkspaceView_DiscardsStaleViewAndMountsTargetOnly()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"),
                    Panel("redirect", "重定向面板", "workspace.uitk.redirect"),
                    Panel("native", "原生面板", "workspace.uitk.native"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "redirect"), Is.True);

                VisualElement viewport = window.rootVisualElement.Q("ze-dashboard-native-viewport");
                Assert.That(viewport.childCount, Is.EqualTo(1), "Stale redirected view must be discarded; only target B may mount.");
                Assert.That(viewport[0].name, Is.EqualTo("native-test-root"));
                Assert.That(ReentrantRedirectPanel.DeactivateCount, Is.EqualTo(1));
                Assert.That(ReentrantRedirectPanel.DisposeCount, Is.EqualTo(1));
                Assert.That(NativeTestPanel.CreateViewCount, Is.EqualTo(1));
                Assert.That(GetPrivateField<string>(window, "_selectedPanelFullId"), Is.EqualTo("project.uitk/native"));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void ThrowingRouteReceiver_IsIsolatedWithoutCrashingHost()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("throwroute", "路由异常面板", "workspace.uitk.throwroute"),
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"));

                var routeNav = (IEditorWorkspaceRouteNavigator)window;
                Assert.DoesNotThrow(() =>
                    routeNav.TryShowWorkspace(new EditorWorkspaceRoute("project.uitk", "throwroute", "dt1/bad/route")));

                var failed = GetPrivateField<HashSet<string>>(window, "_failedWorkspacePanels");
                Assert.That(failed.Contains("project.uitk/throwroute"), Is.True);
                Assert.That(ThrowingRoutePanel.DisposeCount, Is.EqualTo(1));

                VisualElement nativeShell = window.rootVisualElement.Q("ze-dashboard-native-shell");
                VisualElement legacyHost = window.rootVisualElement.Q("ze-dashboard-legacy-panel");
                Assert.That(nativeShell.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(legacyHost.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void MissingProviderRoute_IsRejectedAndPreservesCurrentPanel()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("native", "原生面板", "workspace.uitk.native"),
                    Panel("missing", "缺失提供者面板", "workspace.uitk.does_not_exist"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "native"), Is.True);
                Assert.That(GetPrivateField<string>(window, "_selectedPanelFullId"), Is.EqualTo("project.uitk/native"));

                var routeNav = (IEditorWorkspaceRouteNavigator)window;
                bool accepted = routeNav.TryShowWorkspace(
                    new EditorWorkspaceRoute("project.uitk", "missing", "dt1/guid/Type"));

                Assert.That(accepted, Is.False, "Missing provider route must return false instead of silently jumping elsewhere.");
                Assert.That(GetPrivateField<string>(window, "_selectedPanelFullId"), Is.EqualTo("project.uitk/native"));
                Assert.That(GetPrivateField<EditorWorkspaceRoute>(window, "_pendingWorkspaceRoute"), Is.Null);
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void TickReentrantNavigationThenThrow_AttributesFailureToOldPanelAndPreservesTarget()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"),
                    Panel("tickthrow", "Tick重入异常面板", "workspace.uitk.tickthrow"),
                    Panel("native", "原生面板", "workspace.uitk.native"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "tickthrow"), Is.True);
                SetPrivateField(window, "_nextPanelTick", 0d);

                InvokePrivate(window, "OnEditorUpdate");

                var failed = GetPrivateField<HashSet<string>>(window, "_failedWorkspacePanels");
                Assert.That(failed.Contains("project.uitk/tickthrow"), Is.True, "Old throwing panel A must be recorded as failed.");
                Assert.That(failed.Contains("project.uitk/native"), Is.False, "Healthy target B must NOT be blamed for A's Tick exception.");
                Assert.That(GetPrivateField<string>(window, "_selectedPanelFullId"), Is.EqualTo("project.uitk/native"));

                VisualElement viewport = window.rootVisualElement.Q("ze-dashboard-native-viewport");
                Assert.That(viewport.childCount, Is.EqualTo(1));
                Assert.That(viewport[0].name, Is.EqualTo("native-test-root"));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void MutualRedirectLoop_TerminatesCleanlyAndDoesNotSpinAcrossEditorUpdates()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"),
                    Panel("loopA", "循环A", "workspace.uitk.loopA"),
                    Panel("loopB", "循环B", "workspace.uitk.loopB"));

                var navigator = (IEditorWorkspaceNavigator)window;
                Assert.That(navigator.TryShowWorkspace("project.uitk", "loopA"), Is.True);

                int countAAfterNav = MutualLoopPanelA.CreateViewCount;
                int countBAfterNav = MutualLoopPanelB.CreateViewCount;
                Assert.That(countAAfterNav, Is.LessThanOrEqualTo(2));
                Assert.That(countBAfterNav, Is.LessThanOrEqualTo(2));

                var failed = GetPrivateField<HashSet<string>>(window, "_failedWorkspacePanels");
                Assert.That(failed.Contains("project.uitk/loopA") || failed.Contains("project.uitk/loopB"), Is.True,
                    "Redirect loop must be quarantined into failed panels.");

                // Subsequent OnEditorUpdate ticks must stay stable and never re-enter the redirect loop.
                for (int i = 0; i < 5; i++)
                    InvokePrivate(window, "OnEditorUpdate");

                Assert.That(MutualLoopPanelA.CreateViewCount, Is.EqualTo(countAAfterNav));
                Assert.That(MutualLoopPanelB.CreateViewCount, Is.EqualTo(countBAfterNav));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        [Test]
        public void SamePanelOneTimeSubrouteRedirect_DeliversCanonicalRouteWithoutLoopQuarantine()
        {
            DashboardViewState originalState = DashboardViewStateStore.Load();
            bool hadCatalog = DashboardCatalogSession.TryGet(out DashboardCatalog originalCatalog);
            ZeroEngineDashboard window = null;
            try
            {
                window = CreateTestWindow(
                    Panel("legacy", "旧版面板", "workspace.uitk.legacy"),
                    Panel("subalias", "子路由别名面板", "workspace.uitk.subalias"));

                var routeNav = (IEditorWorkspaceRouteNavigator)window;
                Assert.That(routeNav.TryShowWorkspace(new EditorWorkspaceRoute("project.uitk", "subalias", "alias")), Is.True);

                Assert.That(SamePanelSubrouteAliasPanel.ReceivedRoutes, Is.EqualTo(new[] { "alias", "canonical" }));
                var failed = GetPrivateField<HashSet<string>>(window, "_failedWorkspacePanels");
                Assert.That(failed.Contains("project.uitk/subalias"), Is.False,
                    "A legitimate one-time alias -> canonical subroute redirect on the same panel must NOT trigger loop isolation.");
                VisualElement viewport = window.rootVisualElement.Q("ze-dashboard-native-viewport");
                Assert.That(viewport.childCount, Is.EqualTo(1));
                Assert.That(viewport[0].name, Is.EqualTo("subalias-root"));
            }
            finally
            {
                Cleanup(window, originalState, hadCatalog, originalCatalog);
            }
        }

        private static ZeroEngineDashboard CreateTestWindow(params DashboardPanel[] panels)
        {
            var source = new DashboardDescriptorSource(
                DashboardSourceKind.Project,
                "Assets/Editor/ZeroEngineDashboardModule.json",
                "Assets/Editor",
                string.Empty,
                string.Empty,
                "{}");
            var module = new DashboardModule(
                "project.uitk",
                "UITK 测试模块",
                string.Empty,
                0,
                string.Empty,
                string.Empty,
                source,
                Array.Empty<DashboardEntry>(),
                panels: panels);
            var catalog = new DashboardCatalog(
                new[] { module },
                Array.Empty<DashboardInstalledPackage>(),
                Array.Empty<DashboardDiagnostic>());

            DashboardCatalogSession.Store(catalog);
            var window = ScriptableObject.CreateInstance<ZeroEngineDashboard>();
            InvokePrivate(window, "BuildDashboardHostView");
            SetPrivateField(window, "_hasDrawnShell", true);
            SetPrivateField(window, "_deferRestoredPanelActivation", false);
            SetPrivateField(window, "_page", 0);
            SetPrivateField(window, "_selectedPanelFullId", string.Empty);
            InvokePrivate(window, "ApplyCatalog", catalog);
            return window;
        }

        private static DashboardPanel Panel(string id, string displayName, string providerId)
        {
            return new DashboardPanel(
                "project.uitk",
                id,
                displayName,
                string.Empty,
                string.Empty,
                "测试",
                providerId,
                0,
                DashboardEntrySafety.ReadOnly,
                DashboardEntryAvailability.Always,
                "Assets/Editor/ZeroEngineDashboardModule.json");
        }

        private static void Cleanup(
            ZeroEngineDashboard window,
            DashboardViewState originalState,
            bool hadCatalog,
            DashboardCatalog originalCatalog)
        {
            if (window != null)
                UnityEngine.Object.DestroyImmediate(window);
            DashboardViewStateStore.Save(originalState);
            if (hadCatalog)
                DashboardCatalogSession.Store(originalCatalog);
            else
                DashboardCatalogSession.Invalidate();
        }

        private static void InvokePrivate(object target, string methodName, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Method not found: " + methodName);
            method.Invoke(target, args);
        }

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Field not found: " + fieldName);
            return (T)field.GetValue(target);
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Field not found: " + fieldName);
            field.SetValue(target, value);
        }

        [EditorWorkspacePanelProvider("workspace.uitk.native")]
        public sealed class NativeProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new NativeTestPanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.legacy")]
        public sealed class LegacyProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new LegacyTestPanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.throwing")]
        public sealed class ThrowingProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new ThrowingViewPanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.null")]
        public sealed class NullProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new NullViewPanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.redirect")]
        public sealed class ReentrantRedirectProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new ReentrantRedirectPanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.throwroute")]
        public sealed class ThrowingRouteProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new ThrowingRoutePanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.tickthrow")]
        public sealed class TickRedirectThenThrowProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new TickRedirectThenThrowPanel();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.loopA")]
        public sealed class MutualLoopProviderA : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new MutualLoopPanelA();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.loopB")]
        public sealed class MutualLoopProviderB : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new MutualLoopPanelB();
        }

        [EditorWorkspacePanelProvider("workspace.uitk.subalias")]
        public sealed class SamePanelSubrouteAliasProvider : IEditorWorkspacePanelProvider
        {
            public IEditorWorkspacePanel CreatePanel(string panelId) => new SamePanelSubrouteAliasPanel();
        }

        private sealed class NativeTestPanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceRouteReceiver
        {
            internal static int ActivateCount;
            internal static int CreateViewCount;
            internal static int DeactivateCount;
            internal static int DisposeCount;
            internal static readonly List<string> ReceivedRoutes = new List<string>();

            internal static void ResetCounters()
            {
                ActivateCount = 0;
                CreateViewCount = 0;
                DeactivateCount = 0;
                DisposeCount = 0;
                ReceivedRoutes.Clear();
            }

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) => ActivateCount++;
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
            {
                CreateViewCount++;
                return new VisualElement { name = "native-test-root" };
            }
            public void Deactivate() => DeactivateCount++;
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() => DisposeCount++;

            public bool TryApplyWorkspaceRoute(string subrouteId)
            {
                ReceivedRoutes.Add(subrouteId);
                return true;
            }
        }

        private sealed class LegacyTestPanel : IEditorWorkspacePanel
        {
            internal static int ActivateCount;
            internal static int DeactivateCount;
            internal static int DisposeCount;

            internal static void ResetCounters()
            {
                ActivateCount = 0;
                DeactivateCount = 0;
                DisposeCount = 0;
            }

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) => ActivateCount++;
            public void Deactivate() => DeactivateCount++;
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() => DisposeCount++;
        }

        private sealed class ThrowingViewPanel : IEditorWorkspaceVisualElementPanel
        {
            internal static int DeactivateCount;
            internal static int DisposeCount;

            internal static void ResetCounters()
            {
                DeactivateCount = 0;
                DisposeCount = 0;
            }

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
                => throw new InvalidOperationException("simulated view creation failure");
            public void Deactivate() => DeactivateCount++;
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() => DisposeCount++;
        }

        private sealed class NullViewPanel : IEditorWorkspaceVisualElementPanel
        {
            internal static int CreateViewCount;

            internal static void ResetCounters() => CreateViewCount = 0;

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
            {
                CreateViewCount++;
                return null;
            }
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() { }
        }

        private sealed class ReentrantRedirectPanel : IEditorWorkspaceVisualElementPanel
        {
            internal static int DeactivateCount;
            internal static int DisposeCount;

            internal static void ResetCounters()
            {
                DeactivateCount = 0;
                DisposeCount = 0;
            }

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
            {
                if (context?.Owner is IEditorWorkspaceNavigator nav)
                    nav.TryShowWorkspace("project.uitk", "native");
                return new VisualElement { name = "stale-redirect-root" };
            }
            public void Deactivate() => DeactivateCount++;
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() => DisposeCount++;
        }

        private sealed class ThrowingRoutePanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceRouteReceiver
        {
            internal static int DisposeCount;

            internal static void ResetCounters() => DisposeCount = 0;

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
                => new VisualElement { name = "throwing-route-root" };
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() => DisposeCount++;
            public bool TryApplyWorkspaceRoute(string subrouteId)
                => throw new InvalidOperationException("simulated route receiver failure");
        }

        private sealed class TickRedirectThenThrowPanel : IEditorWorkspaceVisualElementPanel
        {
            internal static int TickCount;
            internal static void ResetCounters() => TickCount = 0;
            public float RefreshInterval => 0.01f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context) => new VisualElement { name = "tick-throw-root" };
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup)
            {
                TickCount++;
                if (context?.Owner is IEditorWorkspaceNavigator nav)
                    nav.TryShowWorkspace("project.uitk", "native");
                throw new InvalidOperationException("simulated tick throw after redirect");
            }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() { }
        }

        private sealed class MutualLoopPanelA : IEditorWorkspaceVisualElementPanel
        {
            internal static int CreateViewCount;
            internal static void ResetCounters() => CreateViewCount = 0;
            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
            {
                CreateViewCount++;
                if (context?.Owner is IEditorWorkspaceNavigator nav)
                    nav.TryShowWorkspace("project.uitk", "loopB");
                return new VisualElement { name = "loop-a-root" };
            }
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() { }
        }

        private sealed class MutualLoopPanelB : IEditorWorkspaceVisualElementPanel
        {
            internal static int CreateViewCount;
            internal static void ResetCounters() => CreateViewCount = 0;
            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
            {
                CreateViewCount++;
                if (context?.Owner is IEditorWorkspaceNavigator nav)
                    nav.TryShowWorkspace("project.uitk", "loopA");
                return new VisualElement { name = "loop-b-root" };
            }
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() { }
        }

        private sealed class SamePanelSubrouteAliasPanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceRouteReceiver
        {
            internal static readonly List<string> ReceivedRoutes = new();
            private EditorWorkspacePanelContext _ctx;
            internal static void ResetCounters() => ReceivedRoutes.Clear();
            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) => _ctx = context;
            public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context) => new VisualElement { name = "subalias-root" };
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) { }
            public void Dispose() { }
            public bool TryApplyWorkspaceRoute(string subrouteId)
            {
                ReceivedRoutes.Add(subrouteId);
                if (subrouteId == "alias" && _ctx?.Owner is IEditorWorkspaceRouteNavigator nav)
                {
                    nav.TryShowWorkspace(new EditorWorkspaceRoute("project.uitk", "subalias", "canonical"));
                    return true;
                }
                return subrouteId == "canonical";
            }
        }
    }
}
