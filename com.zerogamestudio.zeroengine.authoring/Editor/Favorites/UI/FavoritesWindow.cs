using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Favorites.Editor
{
    /// <summary>
    /// Flagship dockable UI Toolkit window for ZeroEngine Favorites.
    /// Built on the ZeroEngine Editor UI 2.0 Precision Studio Design System
    /// and sharing <see cref="FavoritesWorkspaceView"/> with the Dashboard workspace panel.
    /// </summary>
    public sealed class FavoritesWindow : EditorWindow
    {
        private FavoritesWorkspaceView _workspaceView;
        private int _pendingMainThreadRebuild;
        private volatile bool _isEnabled;

        internal bool HasPendingMainThreadRebuild =>
            _workspaceView != null
                ? _workspaceView.HasPendingMainThreadRebuild
                : Volatile.Read(ref _pendingMainThreadRebuild) != 0;

        internal void SimulateStoreChangedForTest()
        {
            if (_workspaceView != null)
            {
                _workspaceView.SimulateStoreChangedForTest();
                return;
            }
            if (_isEnabled)
                Interlocked.Exchange(ref _pendingMainThreadRebuild, 1);
        }

        internal void PumpMainThreadRefreshForTest()
        {
            if (_workspaceView != null)
            {
                _workspaceView.PumpMainThreadRefreshForTest();
                return;
            }
            if (!_isEnabled)
            {
                Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
                return;
            }
            Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
        }

        internal void SimulateDisableForTest() => OnDisable();

#if ZEROENGINE_FAVORITES_ZGS_MENU_ALIASES
        [MenuItem("ZGS/常用收藏", false, 240)]
#endif
        [MenuItem("Window/ZeroEngine/Favorites", false, 240)]
        public static FavoritesWindow Open()
        {
            var window = GetWindow<FavoritesWindow>();
            window.titleContent = new GUIContent("常用收藏", EditorGUIUtility.FindTexture("Favorite"));
            window.minSize = new Vector2(260f, 240f);
            window.Show();
            return window;
        }

        internal static void NotifyAction(string message, EditorWindow preferredHost = null)
        {
            if (string.IsNullOrEmpty(message))
                return;

            bool shownVisibly = false;
            if (preferredHost != null)
            {
                preferredHost.ShowNotification(new GUIContent(message), 2.5);
                shownVisibly = true;
            }

            foreach (var win in Resources.FindObjectsOfTypeAll<FavoritesWindow>())
            {
                if (win != null)
                {
                    win.ShowToast(message);
                    if (win.hasFocus || EditorWindow.focusedWindow == win)
                        shownVisibly = true;
                }
            }

            if (!shownVisibly)
            {
                var host = EditorWindow.focusedWindow ?? (EditorWindow)SceneView.lastActiveSceneView;
                if (host != null)
                    host.ShowNotification(new GUIContent(message), 2.5);
                else
                    Debug.Log($"[ZE Favorites] {message}");
            }
        }

        private void OnEnable()
        {
            _isEnabled = true;
            titleContent = new GUIContent("常用收藏", EditorGUIUtility.FindTexture("Favorite"));
            minSize = new Vector2(260f, 240f);
        }

        private void OnDisable()
        {
            _isEnabled = false;
            Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
            _workspaceView?.Dispose();
            _workspaceView = null;
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            _workspaceView?.Dispose();
            _workspaceView = new FavoritesWorkspaceView(isEmbedded: false);
            root.Add(_workspaceView);
        }

        public void SetActiveTab(int tabIndex) => _workspaceView?.SetActiveTab(tabIndex);
        public void SetSearchQuery(string query) => _workspaceView?.SetSearchQuery(query);
        public void SetDensity(FavoriteDensity density) => _workspaceView?.SetDensity(density);
        public void SetKindFilter(FavoriteAssetKind? kind) => _workspaceView?.SetKindFilter(kind);
        private void ShowToast(string message) => _workspaceView?.ShowToast(message);

        internal static bool TryExtractExternalDropPayload(
            UnityEngine.Object[] refs,
            string[] paths,
            out List<UnityEngine.Object> validObjects,
            out List<string> validPaths)
        {
            validObjects = null;
            validPaths = null;

            if (refs != null)
            {
                for (int i = 0; i < refs.Length; i++)
                {
                    var obj = refs[i];
                    if (AssetIdentityUtility.TryCaptureFromObject(obj, out _, out _, out _, out _, out _, out _))
                    {
                        validObjects ??= new List<UnityEngine.Object>();
                        validObjects.Add(obj);
                    }
                }
            }

            if (validObjects != null && validObjects.Count > 0)
                return true;

            if (paths != null)
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    string path = paths[i];
                    if (AssetIdentityUtility.TryCaptureFromPath(path, out _, out _, out _, out _, out _, out _))
                    {
                        validPaths ??= new List<string>();
                        validPaths.Add(path);
                    }
                }
            }

            return validPaths != null && validPaths.Count > 0;
        }
    }
}
