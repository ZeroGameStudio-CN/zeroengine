using System;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>
    /// GPU-driven deep obsidian-teal parallax starfield, whisper-quiet coordinate micro-grid,
    /// interactive hover spotlight, crystalline harmonic upgrade pulse, and horizontal optical reset sweep.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class NodeGraphStarfieldBackdrop : MonoBehaviour
    {
        public const string DefaultShaderResourcePath = "ZeroEngine/UI/NodeGraphStarfield";
        public const string DefaultShaderName = "ZeroEngine/UI/NodeGraphStarfield";

        private static readonly int TimePropertyId = Shader.PropertyToID("_ZENodeGraphTime");
        private static readonly int ViewTransformId = Shader.PropertyToID("_ViewTransform");
        private static readonly int ViewportSizeId = Shader.PropertyToID("_ViewportSize");
        private static readonly int FocusDataId = Shader.PropertyToID("_FocusData");
        private static readonly int PulseDataId = Shader.PropertyToID("_PulseData");
        private static readonly int PulseMetaId = Shader.PropertyToID("_PulseMeta");

        private RawImage backdrop;
        private Material ownedMaterial;
        private RectTransform rect;

        private float elapsedTime;
        private Vector2 focusPos;
        private float focusStrength;
        private float targetFocusStrength;
        private float focusMode;

        private Vector2 pulsePos;
        private float pulseAge = -1f;
        private float pulseMastery;
        private float resetSweepAge = -1f;

        /// <summary>Optional clock provider returning unscaled delta time in seconds. Defaults to <see cref="Time.unscaledDeltaTime"/>.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        public bool HasMaterial => ownedMaterial != null;
        public float ElapsedTime => elapsedTime;
        public float FocusStrength => focusStrength;
        public bool HasActivePulse => pulseAge >= 0f;
        public bool HasActiveResetSweep => resetSweepAge >= 0f;

        public static NodeGraphStarfieldBackdrop Attach(
            RectTransform viewport,
            Material template = null,
            string objectName = "NodeGraphStarfieldBackdrop")
        {
            var go = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer),
                typeof(RawImage), typeof(NodeGraphStarfieldBackdrop))
            {
                layer = viewport.gameObject.layer
            };

            var canvas = go.GetComponent<NodeGraphStarfieldBackdrop>();
            canvas.rect = (RectTransform)go.transform;
            canvas.rect.SetParent(viewport, false);
            canvas.rect.SetAsFirstSibling();
            canvas.rect.anchorMin = Vector2.zero;
            canvas.rect.anchorMax = Vector2.one;
            canvas.rect.offsetMin = canvas.rect.offsetMax = Vector2.zero;

            canvas.backdrop = go.GetComponent<RawImage>();
            canvas.backdrop.texture = Texture2D.whiteTexture;
            canvas.backdrop.raycastTarget = false;
            canvas.backdrop.color = Color.white;

            Shader shader = template
                ? template.shader
                : Resources.Load<Shader>(DefaultShaderResourcePath) ?? Shader.Find(DefaultShaderName);

            if (template)
            {
                canvas.ownedMaterial = new Material(template)
                {
                    name = "NodeGraphStarfieldRuntime",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            else if (shader)
            {
                canvas.ownedMaterial = new Material(shader)
                {
                    name = "NodeGraphStarfieldRuntime",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            if (canvas.ownedMaterial)
            {
                canvas.backdrop.material = canvas.ownedMaterial;
                canvas.ownedMaterial.SetFloat(TimePropertyId, 0f);
                canvas.SyncSize();
            }
            else
            {
                canvas.backdrop.color = new Color(0.013f, 0.022f, 0.032f, 0.97f);
            }
            return canvas;
        }

        public void SetView(Vector2 pan, float effectiveZoom, float relativeZoom)
        {
            if (!ownedMaterial) return;
            ownedMaterial.SetVector(ViewTransformId,
                new Vector4(pan.x, pan.y, Mathf.Max(0.05f, effectiveZoom), Mathf.Max(0.1f, relativeZoom)));
            SyncSize();
        }

        public void SetFocusNode(bool hasFocus, Vector2 worldPos, float mode)
        {
            if (hasFocus)
            {
                focusPos = worldPos;
                focusMode = mode;
                targetFocusStrength = 1f;
            }
            else
            {
                targetFocusStrength = 0f;
            }
        }

        public void TriggerUpgradePulse(Vector2 worldPos, bool mastered)
        {
            pulsePos = worldPos;
            pulseAge = 0f;
            pulseMastery = mastered ? 1f : 0f;
            if (ownedMaterial)
            {
                ownedMaterial.SetVector(PulseDataId, new Vector4(pulsePos.x, pulsePos.y, pulseAge, pulseMastery));
                SyncPulseMeta();
            }
        }

        public void TriggerResetSweep()
        {
            resetSweepAge = 0f;
            SyncPulseMeta();
        }

        public void StopPulse()
        {
            pulseAge = -1f;
            resetSweepAge = -1f;
            if (ownedMaterial)
            {
                ownedMaterial.SetVector(PulseDataId, new Vector4(0f, 0f, -1f, 0f));
                SyncPulseMeta();
            }
        }

        public void Advance(float deltaTime)
        {
            float dt = Mathf.Min(deltaTime, 0.05f);
            if (!float.IsFinite(dt) || dt <= 0f) return;

            elapsedTime += dt;
            if (ownedMaterial) ownedMaterial.SetFloat(TimePropertyId, elapsedTime);

            float blend = 1f - Mathf.Exp(-dt * 12f);
            if (Mathf.Abs(focusStrength - targetFocusStrength) > 0.001f)
            {
                focusStrength = Mathf.Lerp(focusStrength, targetFocusStrength, blend);
                if (Mathf.Abs(focusStrength - targetFocusStrength) <= 0.002f) focusStrength = targetFocusStrength;
                if (ownedMaterial) ownedMaterial.SetVector(FocusDataId, new Vector4(focusPos.x, focusPos.y, focusStrength, focusMode));
            }
            else if (focusStrength > 0.001f && ownedMaterial)
            {
                ownedMaterial.SetVector(FocusDataId, new Vector4(focusPos.x, focusPos.y, focusStrength, focusMode));
            }

            if (pulseAge >= 0f)
            {
                pulseAge += dt;
                if (pulseAge >= 0.78f)
                {
                    pulseAge = -1f;
                    if (ownedMaterial) ownedMaterial.SetVector(PulseDataId, new Vector4(0f, 0f, -1f, 0f));
                }
                else if (ownedMaterial)
                {
                    ownedMaterial.SetVector(PulseDataId, new Vector4(pulsePos.x, pulsePos.y, pulseAge, pulseMastery));
                }
            }

            if (resetSweepAge >= 0f)
            {
                resetSweepAge += dt;
                if (resetSweepAge >= 0.62f) resetSweepAge = -1f;
                SyncPulseMeta();
            }
        }

        private void SyncPulseMeta()
        {
            if (ownedMaterial) ownedMaterial.SetVector(PulseMetaId, new Vector4(resetSweepAge, 0f, 0f, 0f));
        }

        private void Update()
        {
            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            Advance(dt);
        }

        private void SyncSize()
        {
            if (!ownedMaterial || !rect) return;
            Vector2 size = Vector2.Max(rect.rect.size, Vector2.one);
            ownedMaterial.SetVector(ViewportSizeId, new Vector4(size.x, size.y, 1f / size.x, 1f / size.y));
        }

        private void OnRectTransformDimensionsChange() => SyncSize();

        private void OnDestroy()
        {
            if (backdrop && ownedMaterial && backdrop.material == ownedMaterial) backdrop.material = null;
            if (ownedMaterial)
            {
                if (Application.isPlaying) Destroy(ownedMaterial);
                else DestroyImmediate(ownedMaterial);
            }
            ownedMaterial = null;
        }
    }
}
