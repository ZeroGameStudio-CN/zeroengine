using UnityEngine;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 独立开箱即用的轻量单角色 / 纸娃娃逐帧渲染器（零 GC）：
    /// 直接消费任意 IPixelFramePoseSource（PixelAnimationPlayerBehaviour / PixelPaperDollLayer），
    /// 在无自定义 URP RendererFeature 的空白工程中即可完整渲染帧 UV、FlipX、足底锚定 Squash/Stretch、像素震动与受击闪白。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class PixelSpriteQuadRenderer : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
        private static readonly int MainTexStId = Shader.PropertyToID("_MainTex_ST");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");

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

        public void SetPoseSource(IPixelFramePoseSource source)
        {
            _poseSource = source;
            _poseSourceBehaviour = source as MonoBehaviour;
        }

        private void Awake()
        {
            _meshFilter = GetComponent<MeshFilter>();
            _meshRenderer = GetComponent<MeshRenderer>();
            _mpb = new MaterialPropertyBlock();
            EnsureMeshAndMaterial();
        }

        private void OnDestroy()
        {
            if (_runtimeDefaultMaterial != null)
            {
                if (Application.isPlaying) Destroy(_runtimeDefaultMaterial);
                else DestroyImmediate(_runtimeDefaultMaterial);
                _runtimeDefaultMaterial = null;
            }
        }

        private void LateUpdate() => SyncVisual(Camera.main);

        /// <summary>同步一次当前姿态至 MeshRenderer + MaterialPropertyBlock（支持单测与手工驱动）。</summary>
        public bool SyncVisual(Camera billboardCamera = null)
        {
            if (_meshFilter == null) _meshFilter = GetComponent<MeshFilter>();
            if (_meshRenderer == null) _meshRenderer = GetComponent<MeshRenderer>();
            _mpb ??= new MaterialPropertyBlock();
            EnsureMeshAndMaterial();

            IPixelFramePoseSource src = ResolvePoseSource();
            if (src == null || !src.TryGetPixelFramePose(out PixelFramePose pose) || !pose.IsValid || pose.DiffuseTexture == null)
            {
                _meshRenderer.enabled = false;
                return false;
            }

            _meshRenderer.enabled = true;
            _meshRenderer.sortingLayerID = pose.SortingLayerId;
            _meshRenderer.sortingOrder = pose.SortingOrder;

            float ppu = Mathf.Max(1f, pose.PixelsPerUnit);
            float sx = pose.Juice.ScaleMultiplier.x > 0.01f ? pose.Juice.ScaleMultiplier.x : 1f;
            float sy = pose.Juice.ScaleMultiplier.y > 0.01f ? pose.Juice.ScaleMultiplier.y : 1f;
            float w = (pose.NativePixelSize.x / ppu) * sx;
            float h = (pose.NativePixelSize.y / ppu) * sy;
            transform.localScale = new Vector3(w, h, 1f);

            Vector2 nextOffset = pose.Juice.PixelOffset.sqrMagnitude > 1e-6f
                ? new Vector2(pose.Juice.PixelOffset.x / ppu, pose.Juice.PixelOffset.y / ppu)
                : Vector2.zero;
            if ((nextOffset - _appliedJuiceOffset).sqrMagnitude > 1e-8f)
            {
                Vector3 lp = transform.localPosition;
                transform.localPosition = new Vector3(
                    lp.x - _appliedJuiceOffset.x + nextOffset.x,
                    lp.y - _appliedJuiceOffset.y + nextOffset.y,
                    lp.z);
                _appliedJuiceOffset = nextOffset;
            }

            if (_billboardToMainCamera && billboardCamera != null)
                transform.rotation = Quaternion.Euler(0f, billboardCamera.transform.eulerAngles.y, 0f);

            Rect uv = pose.UvRect;
            Vector4 st = pose.FlipX
                ? new Vector4(-uv.width, uv.height, uv.x + uv.width, uv.y)
                : new Vector4(uv.width, uv.height, uv.x, uv.y);

            Color finalColor = pose.Juice.FlashAmount > 0.001f
                ? Color.Lerp(pose.Tint, Color.white, Mathf.Clamp01(pose.Juice.FlashAmount))
                : pose.Tint;

            _mpb.Clear();
            _mpb.SetTexture(BaseMapId, pose.DiffuseTexture);
            _mpb.SetTexture(MainTexId, pose.DiffuseTexture);
            _mpb.SetVector(BaseMapStId, st);
            _mpb.SetVector(MainTexStId, st);
            _mpb.SetColor(BaseColorId, finalColor);
            _mpb.SetColor(ColorId, finalColor);
            if (pose.EmissionTexture != null) _mpb.SetTexture(EmissionMapId, pose.EmissionTexture);
            _meshRenderer.SetPropertyBlock(_mpb);
            return true;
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
            if (s_SharedUnitQuad == null)
            {
                s_SharedUnitQuad = new Mesh { name = "ZeroPixelSpriteQuad", hideFlags = HideFlags.HideAndDontSave };
                s_SharedUnitQuad.SetVertices(new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 1f, 0f), new Vector3(-0.5f, 1f, 0f) });
                s_SharedUnitQuad.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
                s_SharedUnitQuad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0, false);
                s_SharedUnitQuad.bounds = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(1f, 1f, 0.1f));
                s_SharedUnitQuad.UploadMeshData(true);
            }
            if (_meshFilter.sharedMesh != s_SharedUnitQuad) _meshFilter.sharedMesh = s_SharedUnitQuad;
            if (_materialOverride != null) { if (_meshRenderer.sharedMaterial != _materialOverride) _meshRenderer.sharedMaterial = _materialOverride; return; }
            if (_meshRenderer.sharedMaterial == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent Cutout");
                if (sh != null)
                {
                    _runtimeDefaultMaterial = new Material(sh) { name = "ZeroPixelSpriteDefaultMat", hideFlags = HideFlags.HideAndDontSave };
                    if (_runtimeDefaultMaterial.HasProperty("_AlphaClip")) _runtimeDefaultMaterial.SetFloat("_AlphaClip", 1f);
                    if (_runtimeDefaultMaterial.HasProperty("_Cutoff")) _runtimeDefaultMaterial.SetFloat("_Cutoff", 0.5f);
                    _runtimeDefaultMaterial.EnableKeyword("_ALPHATEST_ON");
                    _meshRenderer.sharedMaterial = _runtimeDefaultMaterial;
                }
            }
        }
    }
}
