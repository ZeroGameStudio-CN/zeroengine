using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Swaps SpriteRenderer sprite, Renderer sharedMaterial, and/or Light color & intensity per festival,
    /// caching original values so leaving the festival or exiting Editor preview restores them losslessly.
    /// </summary>
    public sealed class FestivalVisualSwap : MonoBehaviour, IFestivalPreviewTarget
    {
        [Serializable]
        public sealed class VisualEntry
        {
            public string festivalId;
            public bool swapSprite;
            public Sprite sprite;
            public bool swapMaterial;
            public Material material;
            public bool swapLight;
            public Color lightColor = Color.white;
            public float lightIntensity = 1f;
        }

        [SerializeField] private SpriteRenderer spriteRenderer;
        [SerializeField] private Renderer targetRenderer;
        [SerializeField] private Light targetLight;
        [SerializeField] private bool requirePrimary = true;
        [SerializeField] private List<VisualEntry> entries = new List<VisualEntry>();

        private bool _baselineCaptured;
        private Sprite _originalSprite;
        private Material _originalMaterial;
        private Color _originalLightColor;
        private float _originalLightIntensity;

        private void Awake()
        {
            AutoResolveTargets();
        }

        private void OnEnable()
        {
            if (!Application.isPlaying)
                return;

            AutoResolveTargets();
            CaptureBaseline();
            FestivalRuntime.OnChanged += HandleFestivalChanged;
            FestivalPresentationControl.OnPresentationPolicyChanged += HandlePresentationPolicyChanged;
            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        private void OnDisable()
        {
            if (!Application.isPlaying)
                return;

            FestivalRuntime.OnChanged -= HandleFestivalChanged;
            FestivalPresentationControl.OnPresentationPolicyChanged -= HandlePresentationPolicyChanged;
            RestoreBaseline();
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
            AutoResolveTargets();
            CaptureBaseline();
        }

        public void ApplySnapshot(FestivalSnapshot snapshot, FestivalApplyContext context)
        {
            AutoResolveTargets();
            CaptureBaseline();
            RestoreBaseline();

            FestivalSnapshot effective = context.IsEditorPreview
                ? snapshot
                : FestivalPresentationControl.ResolveEffectiveSnapshot(snapshot, transform);
            VisualEntry entry = FindMatchingEntry(effective);
            if (entry == null)
                return;

            if (entry.swapSprite && spriteRenderer != null)
                spriteRenderer.sprite = entry.sprite;

            if (entry.swapMaterial && targetRenderer != null && entry.material != null)
                targetRenderer.sharedMaterial = entry.material;

            if (entry.swapLight && targetLight != null)
            {
                targetLight.color = entry.lightColor;
                targetLight.intensity = entry.lightIntensity;
            }
        }

        public void EndEditorPreview()
        {
            RestoreBaseline();
            _baselineCaptured = false;
        }

        public void ValidateConfiguration(FestivalCatalogAsset catalog, List<FestivalValidationIssue> issues)
        {
            if (issues == null)
                return;

            AutoResolveTargets();
            if (spriteRenderer == null && targetRenderer == null && targetLight == null)
            {
                issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Warning, $"{name} 未绑定任何 SpriteRenderer、Renderer 或 Light。"));
            }

            if (entries == null)
                return;

            for (int i = 0; i < entries.Count; i++)
            {
                VisualEntry e = entries[i];
                if (e == null || string.IsNullOrWhiteSpace(e.festivalId))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Error, $"{name} 第 {i + 1} 项视觉替换缺少 festivalId。"));
                    continue;
                }

                if (catalog != null && !catalog.ContainsFestivalId(e.festivalId))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Warning, $"{name} 引用了目录中不存在的节日：{e.festivalId}。"));
                }
            }
        }

        public void ConfigureForScript(
            SpriteRenderer sr,
            Renderer rend,
            Light lightComp,
            IEnumerable<VisualEntry> visualEntries,
            bool onlyPrimary = true)
        {
            spriteRenderer = sr;
            targetRenderer = rend;
            targetLight = lightComp;
            entries = visualEntries != null ? new List<VisualEntry>(visualEntries) : new List<VisualEntry>();
            requirePrimary = onlyPrimary;
        }

        private void AutoResolveTargets()
        {
            if (spriteRenderer == null)
                spriteRenderer = GetComponent<SpriteRenderer>();
            if (targetRenderer == null)
                targetRenderer = GetComponent<Renderer>();
            if (targetLight == null)
                targetLight = GetComponent<Light>();
        }

        private void CaptureBaseline()
        {
            if (_baselineCaptured)
                return;

            if (spriteRenderer != null)
                _originalSprite = spriteRenderer.sprite;
            if (targetRenderer != null)
                _originalMaterial = targetRenderer.sharedMaterial;
            if (targetLight != null)
            {
                _originalLightColor = targetLight.color;
                _originalLightIntensity = targetLight.intensity;
            }

            _baselineCaptured = true;
        }

        private void RestoreBaseline()
        {
            if (!_baselineCaptured)
                return;

            if (spriteRenderer != null)
                spriteRenderer.sprite = _originalSprite;
            if (targetRenderer != null)
                targetRenderer.sharedMaterial = _originalMaterial;
            if (targetLight != null)
            {
                targetLight.color = _originalLightColor;
                targetLight.intensity = _originalLightIntensity;
            }
        }

        private VisualEntry FindMatchingEntry(FestivalSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.HasActiveFestival || entries == null)
                return null;

            if (requirePrimary)
                return FindById(snapshot.PrimaryFestivalId);

            for (int i = 0; i < snapshot.ActiveFestivals.Count; i++)
            {
                VisualEntry match = FindById(snapshot.ActiveFestivals[i].Id);
                if (match != null)
                    return match;
            }

            return null;
        }

        private VisualEntry FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;

            for (int i = 0; i < entries.Count; i++)
            {
                VisualEntry e = entries[i];
                if (e != null && string.Equals(e.festivalId?.Trim(), id, StringComparison.OrdinalIgnoreCase))
                    return e;
            }

            return null;
        }
    }
}
