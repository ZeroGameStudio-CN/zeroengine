using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.UI
{
    /// <summary>
    /// Clean runtime dependency-injection container for <see cref="HubDecorationEditorPanel"/>,
    /// replacing the 17-parameter legacy <c>Open(...)</c> overload and decoupling runtime service delegates
    /// from serialized <see cref="HubDecorationEditorTheme"/> assets.
    /// </summary>
    public sealed class HubDecorationEditorServices
    {
        /// <summary>
        /// Package-wide default shortcut poller automatically populated by the optional
        /// <c>ZeroEngine.HubDecoration.InputSystem</c> assembly when <c>com.unity.inputsystem</c> is enabled.
        /// Games can override this globally or per-panel via <see cref="ShortcutPoller"/>.
        /// </summary>
        public static Func<HubEditorShortcutAction> DefaultShortcutPoller { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticServices()
        {
            DefaultShortcutPoller = null;
        }

        public Func<HubEditorShortcutAction> ShortcutPoller;
        public Func<Camera> WorldCameraProvider;
        public HubDecorationSession ActiveSession;
        public Func<IReadOnlyDictionary<string, GameObject>> MountedInstancesProvider;

        public IHubSlotHighlighter SlotHighlighter;
        public bool OwnsSlotHighlighter = true;

        public IHubGridVisualizer GridVisualizer;
        public bool OwnsGridVisualizer = true;

        public IHubSelectionHighlighter SelectionHighlighter;
        public bool OwnsSelectionHighlighter = true;

        public IHubDecorationCameraController CameraController;
        public bool OwnsCameraController = true;

        public IHubDecorationGhostPreview GhostPreview;
        public bool OwnsGhostPreview = true;

        public IHubDecorationThumbnailProvider ThumbnailProvider;
        public bool OwnsThumbnailProvider = true;

        public bool OwnsViewModel;
    }
}
