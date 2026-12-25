using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Fires UnityEvents when a target festival becomes active or inactive at runtime.
    /// Useful for triggering particle systems, timelines, or local animations without glue scripts.
    /// </summary>
    public sealed class FestivalUnityEventTrigger : MonoBehaviour, IFestivalPreviewTarget
    {
        [Tooltip("Festival IDs to react to. Empty means any active festival.")]
        [SerializeField] private List<string> festivalIds = new List<string>();
        [SerializeField] private bool requirePrimary = true;
        [SerializeField] private UnityEvent onFestivalActive = new UnityEvent();
        [SerializeField] private UnityEvent onFestivalInactive = new UnityEvent();

        private bool _hasAppliedOnce;
        private bool _wasActive;

        public UnityEvent OnFestivalActive => onFestivalActive;
        public UnityEvent OnFestivalInactive => onFestivalInactive;

        private void OnEnable()
        {
            if (!Application.isPlaying)
                return;

            FestivalRuntime.OnChanged += HandleFestivalChanged;
            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        private void OnDisable()
        {
            if (!Application.isPlaying)
                return;

            FestivalRuntime.OnChanged -= HandleFestivalChanged;
            _hasAppliedOnce = false;
            _wasActive = false;
        }

        private void HandleFestivalChanged(FestivalSnapshot snapshot)
        {
            ApplySnapshot(snapshot, FestivalRuntime.CreateRuntimeApplyContext());
        }

        public void BeginEditorPreview() { }

        public void ApplySnapshot(FestivalSnapshot snapshot, FestivalApplyContext context)
        {
            // Never fire arbitrary runtime UnityEvents during EditMode non-destructive preview.
            if (context.IsEditorPreview)
                return;

            bool isActive = IsMatched(snapshot);
            if (_hasAppliedOnce && isActive == _wasActive)
                return;

            _hasAppliedOnce = true;
            _wasActive = isActive;

            if (isActive)
                onFestivalActive?.Invoke();
            else
                onFestivalInactive?.Invoke();
        }

        public void EndEditorPreview() { }

        public void ValidateConfiguration(FestivalCatalogAsset catalog, List<FestivalValidationIssue> issues)
        {
            if (issues == null || catalog == null || festivalIds == null)
                return;

            for (int i = 0; i < festivalIds.Count; i++)
            {
                string id = festivalIds[i];
                if (!string.IsNullOrWhiteSpace(id) && !catalog.ContainsFestivalId(id))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Warning, $"{name} 引用了目录中不存在的节日：{id}。"));
                }
            }
        }

        private bool IsMatched(FestivalSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.HasActiveFestival)
                return false;

            if (festivalIds == null || festivalIds.Count == 0)
                return true;

            for (int i = 0; i < festivalIds.Count; i++)
            {
                string id = festivalIds[i];
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                if (requirePrimary ? snapshot.IsPrimary(id) : snapshot.IsActive(id))
                    return true;
            }

            return false;
        }
    }
}
