using UnityEngine;

namespace ZeroEngine.Animation
{
    /// <summary>独立开箱即用的轻量单角色/纸娃娃逐帧渲染器（零 GC，直接消费 IPixelFramePoseSource）。</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class PixelSpriteQuadRenderer : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap"), MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST"), MainTexStId = Shader.PropertyToID("_MainTex_ST");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor"), ColorId = Shader.PropertyToID("_Color"), EmissionMapId = Shader.PropertyToID("_EmissionMap");

        [SerializeField] private MonoBehaviour _poseSourceBehaviour;
        [SerializeField] private Material _materialOverride;
        [SerializeField] private bool _billboardToMainCamera;

        private static Mesh s_SharedUnitQuad;
        private MeshFilter _meshFilter;
        private MeshRenderer _meshRenderer;
        private Material _runtimeDefaultMaterial;
        private MaterialPropertyBlock _mpb;
        private IPixelFramePoseSource _poseSource;
        private Vector2 _appliedJuiceOffset;

        public void SetPoseSource(IPixelFramePoseSource source) { _poseSource = source; _poseSourceBehaviour = source as MonoBehaviour; }

        private void Awake() { _meshFilter = GetComponent<MeshFilter>(); _meshRenderer = GetComponent<MeshRenderer>(); _mpb = new MaterialPropertyBlock(); EnsureMeshAndMaterial(); }
        private void OnDisable() => ClearAppliedJuiceOffset();
        private void OnDestroy() { ClearAppliedJuiceOffset(); if (_runtimeDefaultMaterial != null) { if (Application.isPlaying) Destroy(_runtimeDefaultMaterial); else DestroyImmediate(_runtimeDefaultMaterial); _runtimeDefaultMaterial = null; } }
        private void LateUpdate() => SyncVisual(Camera.main);

        public bool SyncVisual(Camera billboardCamera = null)
        {
            if (_meshFilter == null) _meshFilter = GetComponent<MeshFilter>();
            if (_meshRenderer == null) _meshRenderer = GetComponent<MeshRenderer>();
            _mpb ??= new MaterialPropertyBlock();
            EnsureMeshAndMaterial();

            IPixelFramePoseSource src = ResolvePoseSource();
            if (src == null || !src.TryGetPixelFramePose(out PixelFramePose pose) || !pose.IsValid || pose.DiffuseTexture == null)
            {
                ClearAppliedJuiceOffset();
                _meshRenderer.enabled = false;
                return false;
            }

            _meshRenderer.enabled = true;
            _meshRenderer.sortingLayerID = pose.SortingLayerId;
            _meshRenderer.sortingOrder = pose.SortingOrder;

            float ppu = Mathf.Max(1f, pose.PixelsPerUnit);
            float sx = pose.Juice.ScaleMultiplier.x > 0.01f ? pose.Juice.ScaleMultiplier.x : 1f;
            float sy = pose.Juice.ScaleMultiplier.y > 0.01f ? pose.Juice.ScaleMultiplier.y : 1f;
            float worldW = (pose.NativePixelSize.x / ppu) * sx;
            float worldH = (pose.NativePixelSize.y / ppu) * sy;
            transform.localScale = new Vector3(worldW, worldH, 1f);

            Vector2 pivotOffset = new Vector2(
                (0.5f - Mathf.Clamp01(pose.PivotNormalized.x)) * worldW,
                -Mathf.Clamp01(pose.PivotNormalized.y) * worldH);
            Vector2 juiceOffset = pose.Juice.PixelOffset.sqrMagnitude > 1e-6f ? pose.Juice.PixelOffset / ppu : Vector2.zero;
            Vector2 nextOffset = pivotOffset + juiceOffset;
            if ((nextOffset - _appliedJuiceOffset).sqrMagnitude > 1e-8f)
            {
                Vector3 lp = transform.localPosition;
                transform.localPosition = new Vector3(lp.x - _appliedJuiceOffset.x + nextOffset.x, lp.y - _appliedJuiceOffset.y + nextOffset.y, lp.z);
                _appliedJuiceOffset = nextOffset;
            }
            if (_billboardToMainCamera && billboardCamera != null)
                transform.rotation = Quaternion.Euler(0f, billboardCamera.transform.eulerAngles.y, 0f);

            Rect uv = pose.UvRect;
            Vector4 st = pose.FlipX ? new Vector4(-uv.width, uv.height, uv.x + uv.width, uv.y) : new Vector4(uv.width, uv.height, uv.x, uv.y);
            Color col = pose.Juice.FlashAmount > 0.001f ? Color.Lerp(pose.Tint, Color.white, Mathf.Clamp01(pose.Juice.FlashAmount)) : pose.Tint;

            _mpb.Clear();
            _mpb.SetTexture(BaseMapId, pose.DiffuseTexture); _mpb.SetTexture(MainTexId, pose.DiffuseTexture);
            _mpb.SetVector(BaseMapStId, st); _mpb.SetVector(MainTexStId, st);
            _mpb.SetColor(BaseColorId, col); _mpb.SetColor(ColorId, col);
            if (pose.EmissionTexture != null) _mpb.SetTexture(EmissionMapId, pose.EmissionTexture);
            _meshRenderer.SetPropertyBlock(_mpb);
            return true;
        }

        private void ClearAppliedJuiceOffset()
        {
            if (_appliedJuiceOffset.sqrMagnitude <= 1e-8f) return;
            Vector3 lp = transform.localPosition;
            transform.localPosition = new Vector3(lp.x - _appliedJuiceOffset.x, lp.y - _appliedJuiceOffset.y, lp.z);
            _appliedJuiceOffset = Vector2.zero;
        }

        private IPixelFramePoseSource ResolvePoseSource()
        {
            if (_poseSource is Object uo && uo == null) _poseSource = null;
            if (_poseSource != null) return _poseSource;
            if (_poseSourceBehaviour is IPixelFramePoseSource explicitSrc) return _poseSource = explicitSrc;
            return _poseSource = GetComponent<IPixelFramePoseSource>() ?? GetComponentInParent<IPixelFramePoseSource>();
        }

        private void EnsureMeshAndMaterial()
        {
            if (s_SharedUnitQuad == null) s_SharedUnitQuad = CrowdGpuAnimBatcher.CreateFootPivotedQuad("ZeroPixelSpriteQuad");
            if (_meshFilter.sharedMesh != s_SharedUnitQuad) _meshFilter.sharedMesh = s_SharedUnitQuad;
            if (_materialOverride != null) { if (_meshRenderer.sharedMaterial != _materialOverride) _meshRenderer.sharedMaterial = _materialOverride; return; }
            if (_meshRenderer.sharedMaterial != null) return;
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent Cutout");
            if (sh == null) return;
            _runtimeDefaultMaterial = new Material(sh) { name = "ZeroPixelSpriteDefaultMat", hideFlags = HideFlags.HideAndDontSave };
            if (_runtimeDefaultMaterial.HasProperty("_AlphaClip")) _runtimeDefaultMaterial.SetFloat("_AlphaClip", 1f);
            if (_runtimeDefaultMaterial.HasProperty("_Cutoff")) _runtimeDefaultMaterial.SetFloat("_Cutoff", 0.5f);
            _runtimeDefaultMaterial.EnableKeyword("_ALPHATEST_ON");
            _meshRenderer.sharedMaterial = _runtimeDefaultMaterial;
        }
    }
}
