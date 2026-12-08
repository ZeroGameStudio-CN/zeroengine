using System;
using UnityEngine;
using ZeroEngine.Festival.Unity;

namespace ZeroEngine.Festival.Editor
{
    /// <summary>
    /// Optional Editor-only hook allowing a host project (e.g. POB) to extend EditMode
    /// non-destructive festival preview to game-specific systems (such as room lighting or rim profiles).
    /// </summary>
    public interface IFestivalEditorPreviewHook
    {
        void OnBeginEditorPreview(FestivalCatalogAsset catalog);
        void OnApplyEditorPreview(FestivalCatalogAsset catalog, FestivalSnapshot snapshot);
        void OnEndEditorPreview();
    }

    /// <summary>
    /// Registry for host-provided Editor preview hooks and assetKey->Prefab resolvers.
    /// </summary>
    public static class FestivalEditorExtensions
    {
        private static Func<string, GameObject> _editorPrefabResolver;

        public static Func<string, GameObject> EditorPrefabResolver => _editorPrefabResolver;

        /// <summary>
        /// Registers a resolver so <see cref="FestivalMountPoint"/> entries that only set an async
        /// assetKey (such as an Addressables key) can still preview their standalone prefab in EditMode.
        /// </summary>
        public static void SetEditorPrefabResolver(Func<string, GameObject> resolver)
        {
            _editorPrefabResolver = resolver;
        }
    }
}
