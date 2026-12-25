using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Toggles an existing GameObject's active state according to active festivals.
    /// Ideal for legacy or pre-baked decorations already inside a prefab (e.g. CatBar holiday nodes).
    /// Subscribes in Awake/OnDestroy so self-targeted toggles still receive future festival changes.
    /// </summary>
    public sealed class FestivalActiveToggle : MonoBehaviour, IFestivalPreviewTarget
    {
        [Tooltip("Target GameObject to toggle. Leave empty to toggle this GameObject (place component on an always-active parent when possible).")]
        [SerializeField] private GameObject target;
        [Tooltip("Festival IDs that match this toggle. Empty means match any active festival.")]
        [SerializeField] private List<string> festivalIds = new List<string>();
        [SerializeField] private bool requirePrimary = true;
        [Tooltip("Invert behavior: active when festival is NOT matched (e.g. hide normal props during holiday).")]
        [SerializeField] private bool activeWhenNotMatched;

        private bool _capturedRuntimeBaseline;
        private bool _runtimeBaselineActive;
        private bool _capturedEditorBaseline;
        private bool _editorBaselineActive;
        private bool _subscribed;

        public GameObject ResolvedTarget => target != null ? target : gameObject;
        public IReadOnlyList<string> FestivalIds => festivalIds;

        private void Awake()
        {
            if (!Application.isPlaying)
                return;

            CaptureRuntimeBaseline();
            FestivalRuntime.OnChanged += HandleFestivalChanged;
            FestivalPresentationControl.OnPresentationPolicyChanged += HandlePresentationPolicyChanged;
            _subscribed = true;
            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        private void OnDestroy()
        {
            if (_subscribed)
            {
                FestivalRuntime.OnChanged -= HandleFestivalChanged;
                FestivalPresentationControl.OnPresentationPolicyChanged -= HandlePresentationPolicyChanged;
                _subscribed = false;
            }
        }

        private void HandleFestivalChanged(FestivalSnapshot snapshot)
        {
            ApplySnapshot(snapshot, FestivalRuntime.CreateRuntimeApplyContext());
        }

        private void HandlePresentationPolicyChanged()
        {
            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        public void BeginEditorPreview()
        {
            GameObject go = ResolvedTarget;
            if (go != null && !_capturedEditorBaseline)
            {
                _editorBaselineActive = go.activeSelf;
                _capturedEditorBaseline = true;
            }
        }

        public void ApplySnapshot(FestivalSnapshot snapshot, FestivalApplyContext context)
        {
            GameObject go = ResolvedTarget;
            if (go == null)
                return;

            if (context.IsEditorPreview && !_capturedEditorBaseline)
                BeginEditorPreview();
            else if (!context.IsEditorPreview && !_capturedRuntimeBaseline)
                CaptureRuntimeBaseline();

            FestivalSnapshot effective = context.IsEditorPreview
                ? snapshot
                : FestivalPresentationControl.ResolveEffectiveSnapshot(snapshot, transform);
            bool matched = IsMatched(effective);
            bool desired = activeWhenNotMatched ? !matched : matched;

            if (go.activeSelf != desired)
                go.SetActive(desired);
        }

        public void EndEditorPreview()
        {
            if (!_capturedEditorBaseline)
                return;

            GameObject go = ResolvedTarget;
            if (go != null && go.activeSelf != _editorBaselineActive)
                go.SetActive(_editorBaselineActive);

            _capturedEditorBaseline = false;
        }

        public void RestoreRuntimeBaseline()
        {
            if (!_capturedRuntimeBaseline)
                return;

            GameObject go = ResolvedTarget;
            if (go != null && go.activeSelf != _runtimeBaselineActive)
                go.SetActive(_runtimeBaselineActive);
        }

        public void ValidateConfiguration(FestivalCatalogAsset catalog, List<FestivalValidationIssue> issues)
        {
            if (issues == null)
                return;

            if (target == null)
            {
                issues.Add(new FestivalValidationIssue(
                    this,
                    FestivalValidationSeverity.Info,
                    $"{name} 未单独指定 target，将切换自身节点；若该物体初始为失活，请在运行时确保由常驻父物体持有本组件。"));
            }

            if (catalog != null && festivalIds != null)
            {
                for (int i = 0; i < festivalIds.Count; i++)
                {
                    string id = festivalIds[i];
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    if (!catalog.ContainsFestivalId(id))
                    {
                        issues.Add(new FestivalValidationIssue(
                            this,
                            FestivalValidationSeverity.Warning,
                            $"{name} 引用了目录中不存在的节日 ID：{id}。"));
                    }
                }
            }
        }

        public void ConfigureForScript(GameObject targetObject, IEnumerable<string> ids, bool onlyPrimary = true, bool invert = false)
        {
            target = targetObject;
            festivalIds = ids != null ? new List<string>(ids) : new List<string>();
            requirePrimary = onlyPrimary;
            activeWhenNotMatched = invert;
        }

        private void CaptureRuntimeBaseline()
        {
            if (_capturedRuntimeBaseline)
                return;

            GameObject go = ResolvedTarget;
            if (go != null)
            {
                _runtimeBaselineActive = go.activeSelf;
                _capturedRuntimeBaseline = true;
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
