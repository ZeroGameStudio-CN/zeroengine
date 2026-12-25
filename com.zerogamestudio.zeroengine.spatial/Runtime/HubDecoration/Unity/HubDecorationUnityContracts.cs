using System;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Resolved Unity mount descriptor for a seasonal/festival-exclusive prefab entry
    /// (<see cref="HubAssetRefKind.FestivalPrefab"/>) that does not belong to the player's personal catalog.
    /// </summary>
    public readonly struct HubFestivalResolvedAsset
    {
        public readonly GameObject DirectPrefab;
        public readonly string AssetKey;
        public readonly Vector3 SurfaceLocalOffset;
        /// <summary>
        /// When true, <see cref="HubDecorationSession"/> resets the instantiated root transform to local identity
        /// under PoseRoot so legacy scene-dressing layers that overwrite prefab root TRS reproduce their exact
        /// 4x4 world matrix even under rotated prefabs and non-uniform scales.
        /// </summary>
        public readonly bool NormalizeInstanceRootTransform;

        public bool IsValid => DirectPrefab != null || !string.IsNullOrWhiteSpace(AssetKey);

        public HubFestivalResolvedAsset(
            GameObject directPrefab,
            string assetKey = null,
            Vector3 surfaceLocalOffset = default,
            bool normalizeInstanceRootTransform = false)
        {
            DirectPrefab = directPrefab;
            AssetKey = (assetKey ?? string.Empty).Trim();
            SurfaceLocalOffset = surfaceLocalOffset;
            NormalizeInstanceRootTransform = normalizeInstanceRootTransform;
        }
    }

    /// <summary>
    /// Resolves <see cref="HubAssetRefKind.FestivalPrefab"/> keys (<c>festival:&lt;festivalId&gt;:&lt;entryId&gt;</c>)
    /// to concrete Unity prefabs/keys for both Host and Guest <see cref="HubDecorationSession"/>s.
    /// </summary>
    public interface IHubFestivalEntryAssetResolver
    {
        bool TryResolveFestivalAsset(string festivalAssetKey, out HubFestivalResolvedAsset resolved);
    }

    /// <summary>
    /// Pluggable 2D/2.5D/3D spatial selection highlighter driven by <see cref="HubDecorationEditorViewModel"/>.
    /// Must never claim colliders, raycasts, or leak runtime materials.
    /// </summary>
    public interface IHubSlotHighlighter : IDisposable
    {
        void ShowSlot(IHubRoomBinding roomBinding, HubEditorSlotSummary slot);
        void Hide();
        void Tick(float unscaledDeltaTime);
    }

    /// <summary>
    /// Clean 2D/2.5D/3D-safe world-space slot selection reticle (ground ring + subtle pulse pillar,
    /// zero colliders, zero shadow casting, HideFlags.DontSave, deterministic zero-leak disposal).
    /// </summary>
    public sealed class DefaultHubSlotHighlighter : IHubSlotHighlighter
    {
        private readonly Color _normalColor;
        private readonly Color _warningColor;
        private readonly float _ringRadius;
        private GameObject _rootGo;
        private Transform _ringTransform;
        private Transform _pillarTransform;
        private Mesh _ringMesh;
        private Material _ringMat;
        private Material _pillarMat;
        private float _pulsePhase;
        private Color _activeColor;
        private bool _disposed;

        public DefaultHubSlotHighlighter(
            Color? normalColor = null,
            Color? warningColor = null,
            float ringRadius = 0.85f)
        {
            _normalColor = normalColor ?? new Color(0.855f, 0.180f, 0.275f, 0.92f);
            _warningColor = warningColor ?? new Color(0.886f, 0.651f, 0.290f, 0.92f);
            _ringRadius = Mathf.Clamp(ringRadius, 0.35f, 3f);
            _activeColor = _normalColor;
        }

        public void ShowSlot(IHubRoomBinding roomBinding, HubEditorSlotSummary slot)
        {
            if (_disposed || roomBinding == null || string.IsNullOrEmpty(slot.SlotId))
            {
                Hide();
                return;
            }

            if (!roomBinding.TryResolveTargetAnchor(HubPlacementKind.Slot, slot.SlotId, out Transform parent, out Vector3 offset) || parent == null)
            {
                Hide();
                return;
            }

            EnsureReticle();
            if (_rootGo == null) return;

            Vector3 worldPos = parent.TransformPoint(offset);
            _rootGo.SetActive(true);
            _rootGo.transform.position = worldPos + new Vector3(0f, 0.04f, 0f);
            _activeColor = (slot.IsSuspendedByFestival || slot.IsDedicatedFestivalSlot) ? _warningColor : _normalColor;
            ApplyColors(1f);
        }

        public void Hide()
        {
            if (_rootGo != null)
                _rootGo.SetActive(false);
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (_rootGo == null || !_rootGo.activeSelf)
                return;

            float dt = Mathf.Min(unscaledDeltaTime, 0.05f);
            _pulsePhase += dt * 3.2f;
            float pulse = 0.5f + 0.5f * Mathf.Sin(_pulsePhase);

            if (_ringTransform != null)
            {
                float s = Mathf.Lerp(0.96f, 1.06f, pulse);
                _ringTransform.localScale = new Vector3(s, 1f, s);
                _ringTransform.Rotate(Vector3.up, 26f * dt, Space.Self);
            }

            ApplyColors(Mathf.Lerp(0.75f, 1.0f, pulse));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DestroySafe(_rootGo);
            DestroySafe(_ringMesh);
            DestroySafe(_ringMat);
            DestroySafe(_pillarMat);
            _rootGo = null;
            _ringTransform = null;
            _pillarTransform = null;
            _ringMesh = null;
            _ringMat = null;
            _pillarMat = null;
        }

        private void EnsureReticle()
        {
            if (_rootGo != null) return;

            _rootGo = new GameObject("[HubDecoration] SlotSelectionReticle")
            {
                hideFlags = HideFlags.DontSave
            };

            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) return;

            _ringMat = new Material(sh) { hideFlags = HideFlags.DontSave };
            _pillarMat = new Material(sh) { hideFlags = HideFlags.DontSave };
            _ringMesh = BuildAnnulusMesh(_ringRadius * 0.78f, _ringRadius, 36);

            var ringGo = new GameObject("GroundRing", typeof(MeshFilter), typeof(MeshRenderer))
            {
                hideFlags = HideFlags.DontSave
            };
            ringGo.transform.SetParent(_rootGo.transform, false);
            ringGo.GetComponent<MeshFilter>().sharedMesh = _ringMesh;
            var ringRend = ringGo.GetComponent<MeshRenderer>();
            ringRend.sharedMaterial = _ringMat;
            ringRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ringRend.receiveShadows = false;
            _ringTransform = ringGo.transform;

            var pillarGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pillarGo.name = "FocusBeam";
            pillarGo.hideFlags = HideFlags.DontSave;
            pillarGo.transform.SetParent(_rootGo.transform, false);
            pillarGo.transform.localPosition = new Vector3(0f, 0.95f, 0f);
            pillarGo.transform.localScale = new Vector3(_ringRadius * 0.14f, 0.95f, _ringRadius * 0.14f);
            DestroySafe(pillarGo.GetComponent("Collider"));
            var pillarRend = pillarGo.GetComponent<Renderer>();
            if (pillarRend != null)
            {
                pillarRend.sharedMaterial = _pillarMat;
                pillarRend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                pillarRend.receiveShadows = false;
            }
            _pillarTransform = pillarGo.transform;

            ApplyColors(1f);
        }

        private void ApplyColors(float intensity)
        {
            if (_ringMat != null)
            {
                Color c = _activeColor;
                c.a = Mathf.Clamp01(_activeColor.a * intensity);
                SetMatColor(_ringMat, c);
            }
            if (_pillarMat != null)
            {
                Color p = _activeColor;
                p.a = Mathf.Clamp01(0.18f * intensity);
                SetMatColor(_pillarMat, p);
            }
        }

        private static void SetMatColor(Material mat, Color c)
        {
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
        }

        private static Mesh BuildAnnulusMesh(float innerRadius, float outerRadius, int segments)
        {
            var mesh = new Mesh { name = "HubSlotReticleRing", hideFlags = HideFlags.DontSave };
            int vertCount = segments * 2;
            var verts = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var tris = new int[segments * 6];

            for (int i = 0; i < segments; i++)
            {
                float t = (float)i / segments;
                float angle = t * Mathf.PI * 2f;
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                verts[i * 2] = new Vector3(cos * innerRadius, 0f, sin * innerRadius);
                verts[i * 2 + 1] = new Vector3(cos * outerRadius, 0f, sin * outerRadius);
                uvs[i * 2] = new Vector2(t, 0f);
                uvs[i * 2 + 1] = new Vector2(t, 1f);

                int next = (i + 1) % segments;
                int triIdx = i * 6;
                tris[triIdx] = i * 2;
                tris[triIdx + 1] = next * 2 + 1;
                tris[triIdx + 2] = i * 2 + 1;
                tris[triIdx + 3] = i * 2;
                tris[triIdx + 4] = next * 2;
                tris[triIdx + 5] = next * 2 + 1;
            }

            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
