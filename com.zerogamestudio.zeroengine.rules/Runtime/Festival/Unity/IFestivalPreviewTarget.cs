using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    public enum FestivalValidationSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public readonly struct FestivalValidationIssue
    {
        public UnityEngine.Object Context { get; }
        public FestivalValidationSeverity Severity { get; }
        public string Message { get; }

        public FestivalValidationIssue(UnityEngine.Object context, FestivalValidationSeverity severity, string message)
        {
            Context = context;
            Severity = severity;
            Message = message ?? string.Empty;
        }
    }

    /// <summary>
    /// Implemented by Unity festival presentation components so both PlayMode hot-refresh
    /// and EditMode non-destructive preview drive them through one contract.
    /// </summary>
    public interface IFestivalPreviewTarget
    {
        void BeginEditorPreview();
        void ApplySnapshot(FestivalSnapshot snapshot, FestivalApplyContext context);
        void EndEditorPreview();
        void ValidateConfiguration(FestivalCatalogAsset catalog, List<FestivalValidationIssue> issues);
    }

    internal static class FestivalHierarchyUtility
    {
        public static void SetHideFlagsRecursive(GameObject root, HideFlags flags)
        {
            if (root == null)
                return;

            root.hideFlags = flags;
            Transform t = root.transform;
            for (int i = 0; i < t.childCount; i++)
                SetHideFlagsRecursive(t.GetChild(i).gameObject, flags);
        }

        public static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(obj);
            else
                UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
