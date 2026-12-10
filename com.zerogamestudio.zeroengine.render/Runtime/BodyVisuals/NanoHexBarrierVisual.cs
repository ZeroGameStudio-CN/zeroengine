using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Self-contained, caller-clocked two-layer depth-sorted nano-hex shield rendered around any target Renderer.
    /// Lives in ZeroEngine.Render with zero gameplay, buff, URP, or third-party dependencies.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(1001)]
    public sealed class NanoHexBarrierVisual : MonoBehaviour
    {
        public const float DefaultPixelsPerUnit = 16f;
        public const string DefaultShaderResourcePath = "ZeroEngine/BodyVisuals/NanoHexBarrier";

        public static Color DefaultTint => new(0.78f, 0.08f, 0.08f, 0.94f);
        public static Color DefaultRimTint => new(0.94f, 0.24f, 0.16f, 1.0f);

        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int RimTintId = Shader.PropertyToID("_RimTint");
        private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        private static readonly int ClockId = Shader.PropertyToID("_Clock");
        private static readonly int HitClockId = Shader.PropertyToID("_HitClock");
        private static readonly int HitDirId = Shader.PropertyToID("_HitDir");
        private static readonly int DepthLayerId = Shader.PropertyToID("_DepthLayer");
        private static readonly int PixelGridId = Shader.PropertyToID("_PixelGrid");

        private static Mesh sharedQuadMesh;
        private static readonly Dictionary<Shader, Material> SharedMaterials = new();

        private Renderer bodyRenderer;
        private Func<Vector3> centerProvider;
        private Func<Vector2> sizeProvider;
        private Func<float> clockProvider;
        private Color tint = DefaultTint;
        private Color rimTint = DefaultRimTint;
        private float pixelsPerUnit = DefaultPixelsPerUnit;
        private float opacityScale = 1f;

        private GameObject frontQuadObject;
        private MeshRenderer frontRenderer;
        private MaterialPropertyBlock frontPropBlock;
        private GameObject backQuadObject;
        private MeshRenderer backRenderer;
        private MaterialPropertyBlock backPropBlock;

        private bool active;
        private float hitClock = -10f;
        private float hitDir;

        public bool IsActive => active && frontQuadObject && frontQuadObject.activeSelf && frontRenderer && frontRenderer.enabled;
        public float LastHitClock => hitClock;
        public float LastHitDir => hitDir;
        public Renderer FrontRenderer => frontRenderer;
        public Renderer BackRenderer => backRenderer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetSharedResources()
        {
            if (sharedQuadMesh)
            {
                DestroyImmediate(sharedQuadMesh);
                sharedQuadMesh = null;
            }

            foreach (var pair in SharedMaterials)
            {
                if (pair.Value)
                    DestroyImmediate(pair.Value);
            }

            SharedMaterials.Clear();
        }

        private static Mesh GetSharedQuadMesh()
        {
            if (sharedQuadMesh) return sharedQuadMesh;
            sharedQuadMesh = new Mesh
            {
                name = "ZeroEngine_NanoHexBarrierQuad",
                hideFlags = HideFlags.HideAndDontSave
            };
            sharedQuadMesh.SetVertices(new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f)
            });
            sharedQuadMesh.SetUVs(0, new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            });
            sharedQuadMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            sharedQuadMesh.RecalculateBounds();
            return sharedQuadMesh;
        }

        private static Material ResolveBarrierMaterial(Shader suppliedShader)
        {
            var shader = suppliedShader ? suppliedShader : Resources.Load<Shader>(DefaultShaderResourcePath);
            if (!shader || !shader.isSupported) return null;

            if (SharedMaterials.TryGetValue(shader, out var cached) && cached)
                return cached;

            var material = new Material(shader)
            {
                name = "ZeroEngine_NanoHexBarrierMaterial",
                hideFlags = HideFlags.HideAndDontSave
            };
            SharedMaterials[shader] = material;
            return material;
        }

        public static NanoHexBarrierVisual Show(
            GameObject host,
            Renderer targetRenderer,
            Color tint,
            Color rimTint,
            float pixelsPerUnit = DefaultPixelsPerUnit,
            float opacity = 1f,
            Func<Vector3> centerProvider = null,
            Func<Vector2> sizeProvider = null,
            Func<float> clockProvider = null,
            Shader shader = null)
        {
            if (!host || !host.activeInHierarchy || !targetRenderer) return null;
            var material = ResolveBarrierMaterial(shader);
            if (!material) return null;

            var visual = host.GetComponent<NanoHexBarrierVisual>();
            if (!visual) visual = host.AddComponent<NanoHexBarrierVisual>();
            float safeOpacity = float.IsNaN(opacity) || float.IsInfinity(opacity) ? 1f : Mathf.Clamp01(opacity);
            visual.Activate(targetRenderer, material, tint, rimTint, pixelsPerUnit, safeOpacity,
                centerProvider, sizeProvider, clockProvider);
            return visual;
        }

        public void TriggerHit(int direction)
        {
            if (!active || !bodyRenderer) return;
            hitClock = ResolveClock();
            hitDir = Mathf.Clamp(direction, -1, 1);
            SyncVisualState();
        }

        public void Hide()
        {
            active = false;
            if (frontQuadObject) frontQuadObject.SetActive(false);
            if (backQuadObject) backQuadObject.SetActive(false);
        }

        private void Activate(
            Renderer targetRenderer,
            Material material,
            Color barrierTint,
            Color barrierRimTint,
            float barrierPpu,
            float opacity,
            Func<Vector3> centerFunc,
            Func<Vector2> sizeFunc,
            Func<float> clockFunc)
        {
            bodyRenderer = targetRenderer;
            tint = barrierTint;
            rimTint = barrierRimTint;
            pixelsPerUnit = !float.IsNaN(barrierPpu) && !float.IsInfinity(barrierPpu) && barrierPpu >= 8f
                ? barrierPpu
                : DefaultPixelsPerUnit;
            opacityScale = opacity;
            centerProvider = centerFunc;
            sizeProvider = sizeFunc;
            clockProvider = clockFunc;

            EnsureQuads(material);
            active = true;
            frontQuadObject.SetActive(true);
            backQuadObject.SetActive(true);
            SyncVisualState();
        }

        private void EnsureQuads(Material material)
        {
            EnsureQuadLayer(ref backQuadObject, ref backRenderer, ref backPropBlock, "NanoHexBarrierBack", material);
            EnsureQuadLayer(ref frontQuadObject, ref frontRenderer, ref frontPropBlock, "NanoHexBarrierFront", material);
        }

        private void EnsureQuadLayer(ref GameObject quadObj, ref MeshRenderer meshRenderer, ref MaterialPropertyBlock block,
            string objectName, Material material)
        {
            if (!quadObj)
            {
                quadObj = new GameObject(objectName)
                {
                    hideFlags = HideFlags.DontSave
                };
                quadObj.transform.SetParent(transform, false);
                var filter = quadObj.AddComponent<MeshFilter>();
                filter.sharedMesh = GetSharedQuadMesh();
                meshRenderer = quadObj.AddComponent<MeshRenderer>();
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
                meshRenderer.lightProbeUsage = LightProbeUsage.Off;
                meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                meshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                block = new MaterialPropertyBlock();
            }

            if (meshRenderer.sharedMaterial != material)
                meshRenderer.sharedMaterial = material;
        }

        private void OnDisable() => Hide();

        private void OnDestroy()
        {
            DestroyQuadLayer(ref frontQuadObject, ref frontRenderer);
            DestroyQuadLayer(ref backQuadObject, ref backRenderer);
        }

        private static void DestroyQuadLayer(ref GameObject quadObj, ref MeshRenderer meshRenderer)
        {
            if (!quadObj) return;
            if (Application.isPlaying) Destroy(quadObj);
            else DestroyImmediate(quadObj);
            quadObj = null;
            meshRenderer = null;
        }

        private void LateUpdate()
        {
            if (!active) return;
            if (!bodyRenderer || !isActiveAndEnabled)
            {
                Hide();
                return;
            }

            SyncVisualState();
        }

        private float ResolveClock()
        {
            float value = clockProvider != null ? clockProvider() : Time.time;
            return float.IsNaN(value) || float.IsInfinity(value) ? 0f : value;
        }

        private Vector2 ResolveBodySize()
        {
            if (sizeProvider != null)
            {
                var supplied = sizeProvider();
                if (!float.IsNaN(supplied.x) && !float.IsInfinity(supplied.x) &&
                    !float.IsNaN(supplied.y) && !float.IsInfinity(supplied.y) &&
                    supplied.x > 0.05f && supplied.y > 0.05f)
                    return supplied;
            }

            var boundsSize = bodyRenderer.bounds.size;
            float w = float.IsNaN(boundsSize.x) || float.IsInfinity(boundsSize.x) ? 0.7f : Mathf.Max(boundsSize.x, 0.7f);
            float h = float.IsNaN(boundsSize.y) || float.IsInfinity(boundsSize.y) ? 1.2f : Mathf.Max(boundsSize.y, 1.2f);
            return new Vector2(w, h);
        }

        private Vector3 ResolveBodyCenter()
        {
            if (centerProvider != null)
            {
                var supplied = centerProvider();
                if (!float.IsNaN(supplied.x) && !float.IsInfinity(supplied.x) &&
                    !float.IsNaN(supplied.y) && !float.IsInfinity(supplied.y) &&
                    !float.IsNaN(supplied.z) && !float.IsInfinity(supplied.z))
                    return supplied;
            }

            return bodyRenderer.bounds.center;
        }

        private void SyncVisualState()
        {
            if (!frontQuadObject || !frontRenderer || !backQuadObject || !backRenderer || !bodyRenderer) return;

            Vector2 bodySize = ResolveBodySize();
            float domeHeight = Mathf.Max(bodySize.y * 1.44f, 1.66f);
            float domeWidth = Mathf.Max(bodySize.x * 3.20f, domeHeight * 0.96f);

            Vector3 center = ResolveBodyCenter();
            center.z = bodyRenderer.transform.position.z;

            Vector3 parentScale = transform.lossyScale;
            float sx = Mathf.Abs(parentScale.x) > 0.0001f ? domeWidth / parentScale.x : domeWidth;
            float sy = Mathf.Abs(parentScale.y) > 0.0001f ? domeHeight / parentScale.y : domeHeight;
            var localScale = new Vector3(sx, sy, 1f);

            float now = ResolveClock();
            float gridX = Mathf.Clamp(Mathf.Round(domeWidth * pixelsPerUnit), 32f, 128f);
            float gridY = Mathf.Clamp(Mathf.Round(domeHeight * pixelsPerUnit), 32f, 128f);
            var pixelGrid = new Vector4(gridX, gridY, 0f, 0f);

            SyncQuadLayer(backQuadObject, backRenderer, ref backPropBlock, center, localScale, bodyRenderer.gameObject.layer,
                bodyRenderer.sortingLayerID, bodyRenderer.sortingOrder - 1, -1f, now, pixelGrid);
            SyncQuadLayer(frontQuadObject, frontRenderer, ref frontPropBlock, center, localScale, bodyRenderer.gameObject.layer,
                bodyRenderer.sortingLayerID, bodyRenderer.sortingOrder + 3, 1f, now, pixelGrid);
        }

        private void SyncQuadLayer(GameObject quadObj, MeshRenderer meshRenderer, ref MaterialPropertyBlock block,
            Vector3 center, Vector3 localScale, int layer, int sortingLayerID, int sortingOrder, float depthLayer,
            float now, Vector4 pixelGrid)
        {
            var quadTransform = quadObj.transform;
            quadTransform.position = center;
            quadTransform.rotation = Quaternion.identity;
            quadTransform.localScale = localScale;

            quadObj.layer = layer;
            meshRenderer.sortingLayerID = sortingLayerID;
            meshRenderer.sortingOrder = sortingOrder;

            block ??= new MaterialPropertyBlock();
            block.SetColor(TintId, tint);
            block.SetColor(RimTintId, rimTint);
            block.SetFloat(OpacityId, opacityScale);
            block.SetFloat(ClockId, now);
            block.SetFloat(HitClockId, hitClock);
            block.SetFloat(HitDirId, hitDir);
            block.SetFloat(DepthLayerId, depthLayer);
            block.SetVector(PixelGridId, pixelGrid);
            meshRenderer.SetPropertyBlock(block);
        }
    }
}
