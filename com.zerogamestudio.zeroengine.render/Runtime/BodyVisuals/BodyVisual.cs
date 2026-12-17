using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>Caller-clocked Sprite/Spine overlay. Owns only its view, material and copied pose.</summary>
    public sealed class BodyVisual : IDisposable
    {
        public const int MaximumSmallParticles = 24;
        private static readonly int Clock = Shader.PropertyToID("_BodyClock");
        private static readonly int Opacity = Shader.PropertyToID("_Opacity");
        private static readonly int BodyBounds = Shader.PropertyToID("_BodyBounds");
        private static readonly int PixelSize = Shader.PropertyToID("_BodyPixelSize");
        private static readonly int WorldToBody = Shader.PropertyToID("_BodyWorldToLocal");
        private static readonly int Presence = Shader.PropertyToID("_BodyPresence");
        private static readonly int Retiring = Shader.PropertyToID("_BodyRetiring");
        private static readonly int ModeId = Shader.PropertyToID("_Mode");
        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        private static readonly int PatternScaleId = Shader.PropertyToID("_PatternScale");
        private static readonly int MotionSpeedId = Shader.PropertyToID("_MotionSpeed");
        private static readonly int BodyMaskId = Shader.PropertyToID("_BodyMask");
        private static readonly int BodyLayerId = Shader.PropertyToID("_BodyLayer");
        private static readonly int BodySurfaceId = Shader.PropertyToID("_BodySurface");
        private static readonly int BodySourceTexelSizeId = Shader.PropertyToID("_BodySourceTexelSize");
        private static readonly int BodySourceUVRectId = Shader.PropertyToID("_BodySourceUVRect");
        private static readonly int EffectPaddingId = Shader.PropertyToID("_EffectPadding");
        private static readonly int WorldDropsActiveId = Shader.PropertyToID("_WorldDropsActive");
        private static readonly int UseLocalizedFireId = Shader.PropertyToID("_UseLocalizedFire");
        private static readonly int UseParticlesId = Shader.PropertyToID("_UseParticles");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int FlipId = Shader.PropertyToID("_Flip");
        private static readonly int RendererColorId = Shader.PropertyToID("_RendererColor");

        private readonly struct SpriteGeometryEntry
        {
            public readonly Vector4 UvRect;
            public readonly Mesh Mesh;

            public SpriteGeometryEntry(Vector4 uvRect, Mesh mesh)
            {
                UvRect = uvRect;
                Mesh = mesh;
            }
        }

        private sealed class SpriteReferenceComparer : IEqualityComparer<Sprite>
        {
            public static readonly SpriteReferenceComparer Instance = new();
            public bool Equals(Sprite x, Sprite y) => ReferenceEquals(x, y);
            public int GetHashCode(Sprite obj) => obj is null ? 0 : RuntimeHelpers.GetHashCode(obj);
        }

        private static readonly Dictionary<Sprite, SpriteGeometryEntry> SpriteGeometryCache =
            new(128, SpriteReferenceComparer.Instance);
        private const int DefaultBaseSilhouetteResolution = 256;
        private static int defaultSilhouetteResolution = DefaultBaseSilhouetteResolution;

        /// <summary>
        /// Resolution (pixels, square) used when allocating new BodyVisual silhouette masks.
        /// Defaults to 256; low-spec desktop/mobile tiers may lower this (e.g. 128) to save RT fillrate.
        /// </summary>
        public static int DefaultSilhouetteResolution
        {
            get => defaultSilhouetteResolution;
            set => defaultSilhouetteResolution = Mathf.Clamp(value, 64, 512);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSpriteGeometryCache()
        {
            defaultSilhouetteResolution = DefaultBaseSilhouetteResolution;
            foreach (var entry in SpriteGeometryCache.Values)
                DestroyOwned(entry.Mesh);
            SpriteGeometryCache.Clear();
        }

        internal sealed class SharedSilhouette : IDisposable
        {
            public readonly RenderTexture Texture;
            public readonly CommandBuffer Commands;
            public bool RenderedThisFrame;
            public bool DirtyThisFrame;
            public bool HasValidRender;
            public ulong LastSignature;
            public int LastRenderFrame;
            public int PendingToken;
            public ulong PendingSignature;
            public int PendingFrame;
            private bool disposed;

            public SharedSilhouette()
            {
                int res = defaultSilhouetteResolution;
                Texture = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32)
                {
                    name = "BodyVisualSilhouette",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                Texture.Create();
                Commands = new CommandBuffer { name = "BodyVisualSilhouette" };
            }

            public void BeginFrame()
            {
                RenderedThisFrame = false;
                DirtyThisFrame = false;
            }

            public void CommitDeferredRender(int token, ulong signature, int frame)
            {
                if (PendingToken != token) return;
                PendingToken = 0;
                HasValidRender = true;
                LastSignature = signature;
                LastRenderFrame = frame;
            }

            public void CancelDeferredRender(int token)
            {
                if (PendingToken != token) return;
                PendingToken = 0;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                PendingToken = 0;
                BodyVisualBatchRenderer.Invalidate(Texture);
                Commands?.Dispose();
                if (Texture) Texture.Release();
                DestroyOwned(Texture);
            }
        }

        private readonly Transform origin;
        private readonly IRenderPoseSource source;
        private readonly BodyVisualSettings settings;
        private readonly GameObject root;
        private readonly SpriteRenderer style;
        private readonly Material material;
        private readonly RenderPoseSnapshot snapshot = new();
        private readonly RenderPoseRenderer view;
        private readonly SharedSilhouette sharedSilhouette;
        private readonly RenderTexture silhouette;
        private readonly CommandBuffer maskCommands;
        private readonly bool ownsSilhouette;
        private readonly bool hasPresenceProperty;
        private readonly bool hasRetiringProperty;
        private readonly bool hasBodySurfaceProperty;
        private readonly bool cachedSurfaceLook;
        private readonly bool hasBodySourceTexelSizeProperty;
        private readonly bool hasBodySourceUVRectProperty;
        private readonly bool hasEffectPaddingProperty;
        private readonly Vector4 cachedEffectPadding;
        private readonly bool atmHasPresenceProperty;
        private readonly bool atmHasRetiringProperty;

        internal readonly struct EntityFrameContext
        {
            public readonly Renderer Body;
            public readonly bool BodyVisible;
            public readonly int BodyLayer;
            public readonly int BodySortingLayerId;
            public readonly int BodySortingOrder;
            public readonly bool PlaneAlignedWithOrigin;
            public readonly Matrix4x4 WorldToPlane;
            public readonly Matrix4x4 PlaneToWorld;
            public readonly Quaternion PlaneWorldRot;
            public readonly Vector3 PlaneRight;
            public readonly Vector3 PlaneUp;
            public readonly Vector3 PlaneForward;
            public readonly Vector3 Size;
            public readonly Vector3 PivotInPlane;
            public readonly Vector3 PulsePivot;
            public readonly Vector4 Bounds;

            private EntityFrameContext(
                Renderer body, bool bodyVisible, int bodyLayer, int bodySortingLayerId, int bodySortingOrder,
                bool planeAlignedWithOrigin, Matrix4x4 worldToPlane, Matrix4x4 planeToWorld, Quaternion planeWorldRot,
                Vector3 planeRight, Vector3 planeUp, Vector3 planeForward,
                Vector3 size, Vector3 pivotInPlane, Vector3 pulsePivot, Vector4 bounds)
            {
                Body = body;
                BodyVisible = bodyVisible;
                BodyLayer = bodyLayer;
                BodySortingLayerId = bodySortingLayerId;
                BodySortingOrder = bodySortingOrder;
                PlaneAlignedWithOrigin = planeAlignedWithOrigin;
                WorldToPlane = worldToPlane;
                PlaneToWorld = planeToWorld;
                PlaneWorldRot = planeWorldRot;
                PlaneRight = planeRight;
                PlaneUp = planeUp;
                PlaneForward = planeForward;
                Size = size;
                PivotInPlane = pivotInPlane;
                PulsePivot = pulsePivot;
                Bounds = bounds;
            }

            public static EntityFrameContext Capture(Transform origin, Renderer body, BodyVisualBoundsCache boundsCache)
            {
                bool visible = body && body.enabled && body.gameObject.activeInHierarchy;
                if (!visible)
                    return new EntityFrameContext(body, false, 0, 0, 0, true, Matrix4x4.identity, Matrix4x4.identity,
                        Quaternion.identity, Vector3.right, Vector3.up, Vector3.forward, Vector3.one, Vector3.zero, Vector3.zero, Vector4.zero);

                var bodyTr = body.transform;
                Vector3 bodyForward = bodyTr.forward;
                Vector3 bodyUp = bodyTr.up;
                Vector3 originForward = origin.forward;
                bool planeAligned = Mathf.Abs(Vector3.Dot(originForward.normalized, bodyForward.normalized)) > 0.9999f;
                Matrix4x4 worldToPlane, planeToWorld;
                Quaternion planeWorldRot;
                Vector3 planeRight, planeUp, planeForward;
                if (planeAligned)
                {
                    worldToPlane = origin.worldToLocalMatrix;
                    planeToWorld = origin.localToWorldMatrix;
                    planeWorldRot = origin.rotation;
                    planeForward = originForward.sqrMagnitude > 1e-6f ? originForward.normalized : Vector3.forward;
                    planeUp = origin.up.sqrMagnitude > 1e-6f ? origin.up.normalized : Vector3.up;
                    planeRight = Vector3.Cross(planeUp, planeForward);
                    planeRight = planeRight.sqrMagnitude > 1e-6f ? planeRight.normalized : Vector3.right;
                }
                else
                {
                    planeForward = bodyForward.sqrMagnitude > 1e-6f ? bodyForward.normalized : Vector3.forward;
                    planeUp = bodyUp.sqrMagnitude > 1e-6f ? bodyUp.normalized : Vector3.up;
                    planeRight = Vector3.Cross(planeUp, planeForward);
                    if (planeRight.sqrMagnitude <= 1e-6f) planeRight = Vector3.right;
                    else planeRight.Normalize();
                    planeUp = Vector3.Cross(planeForward, planeRight).normalized;
                    planeWorldRot = Quaternion.LookRotation(planeForward, planeUp);
                    planeToWorld = Matrix4x4.TRS(origin.position, planeWorldRot, Vector3.one);
                    worldToPlane = planeToWorld.inverse;
                }

                Vector3 worldCenter = boundsCache != null ? boundsCache.GetCenter(body) : body.bounds.center;
                Vector3 pulsePivot = origin.InverseTransformPoint(worldCenter);
                var localBounds = body.localBounds;
                var toPlane = worldToPlane * body.localToWorldMatrix;
                var x = toPlane.MultiplyVector(Vector3.right * localBounds.extents.x);
                var y = toPlane.MultiplyVector(Vector3.up * localBounds.extents.y);
                var z = toPlane.MultiplyVector(Vector3.forward * localBounds.extents.z);
                var size = new Vector3(
                    Mathf.Max((Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x)) * 2f, 0.001f),
                    Mathf.Max((Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y)) * 2f, 0.001f), 1f);
                Vector3 pivotInPlane = planeAligned ? pulsePivot : worldToPlane.MultiplyPoint3x4(worldCenter);
                var bounds = new Vector4(pivotInPlane.x, pivotInPlane.y, 1f / size.x, 1f / size.y);

                return new EntityFrameContext(
                    body, true, body.gameObject.layer, body.sortingLayerID, body.sortingOrder,
                    planeAligned, worldToPlane, planeToWorld, planeWorldRot,
                    planeRight, planeUp, planeForward, size, pivotInPlane, pulsePivot, bounds);
            }
        }
        private readonly GameObject atmosphere;
        private readonly Mesh atmosphereMesh;
        private readonly MeshRenderer atmosphereRenderer;
        private readonly Material atmosphereMaterial;
        private float capturedCycle = -1f;
        private Vector3 pulsePivot;
        private bool disposed;
        private float sourcePixelSize;
        private readonly BodyStatusParticles particles;
        private readonly BodyStatusFire localizedFire;
        private readonly BodyStatusSpecks specks;
        private float compositionOpacity = 1f;
        private float accentOpacity = 1f;
        private int compositionOrder, particleBudget = MaximumSmallParticles;
        private float presence = -1f;
        private bool retiring;
        private float depthOffset;
        private Vector3 lastPlaneRight = Vector3.right;
        private Vector3 lastPlaneForward = Vector3.forward;
        private bool hasAppliedPalette;
        private VisualPalette appliedPalette;
        private bool ownSilhouetteHasValidRender;
        private ulong ownSilhouetteSignature;
        private int ownSilhouetteRenderFrame;
        private int ownPendingToken;
        private ulong ownPendingSignature;
        private int ownPendingFrame;
        private bool hasMatUniformCache;
        private float cachedMatClock;
        private float cachedMatOpacity;
        private float cachedMatPresence;
        private float cachedMatRetiring;
        private Vector4 cachedMatBounds;
        private Matrix4x4 cachedMatWorldToPlane;
        private bool hasAtmUniformCache;
        private float cachedAtmClock;
        private float cachedAtmOpacity;
        private float cachedAtmPresence;
        private float cachedAtmRetiring;
        private Vector4 cachedAtmBounds;
        private Matrix4x4 cachedAtmWorldToPlane;

        internal void CommitDeferredRender(int token, ulong signature, int frame)
        {
            if (ownPendingToken != token) return;
            ownPendingToken = 0;
            ownSilhouetteHasValidRender = true;
            ownSilhouetteSignature = signature;
            ownSilhouetteRenderFrame = frame;
        }

        internal void CancelDeferredRender(int token)
        {
            if (ownPendingToken != token) return;
            ownPendingToken = 0;
        }
        private bool ownSilhouetteDirtyThisFrame;
        public bool HasSmallParticles => specks != null && specks.HasParticles;
        internal Material SurfaceMaterial => material;
        internal Material AtmosphereMaterial => atmosphereMaterial;
        internal Renderer AtmosphereRenderer => atmosphereRenderer;
        internal RenderTexture SilhouetteTexture => silhouette;
        internal bool SilhouetteDirtyThisFrame => sharedSilhouette != null ? sharedSilhouette.DirtyThisFrame : ownSilhouetteDirtyThisFrame;
        internal void UnbindBorrowedMeshes() => view?.UnbindBorrowedMeshes();
        internal Vector3 PresentationRight => lastPlaneRight;
        internal Vector3 PresentationForward => lastPlaneForward;
        private readonly List<Vector2> sourceUvs = new();
        private readonly List<int> sourceIndices = new();
        private readonly MaterialPropertyBlock sourceTextureProperties = new();
        private readonly MaterialPropertyBlock maskDrawProperties = new();

        public BodyVisual(Transform origin, IRenderPoseSource source, Shader shader, BodyVisualSettings settings, BodyVisualResources resources = default)
            : this(origin, source, settings != null && settings.AppearanceTemplate ? settings.AppearanceTemplate.shader : shader,
                settings, settings?.AppearanceTemplate, resources) { }

        /// <summary>Optional authored look for explicit previews/callers; the template is cloned and never changed.</summary>
        public BodyVisual(Transform origin, IRenderPoseSource source, Shader shader, BodyVisualSettings settings,
            Material appearanceTemplate, BodyVisualResources resources = default)
            : this(origin, source, shader, settings, appearanceTemplate, resources, null) { }

        internal BodyVisual(Transform origin, IRenderPoseSource source, Shader shader, BodyVisualSettings settings,
            Material appearanceTemplate, BodyVisualResources resources, SharedSilhouette sharedSilhouette)
        {
            if (!origin) throw new ArgumentNullException(nameof(origin));
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!shader || !shader.isSupported) throw new ArgumentException("Body visual shader is unavailable.", nameof(shader));
            if (appearanceTemplate && appearanceTemplate.shader != shader)
                throw new ArgumentException("The appearance template must use the requested shader.", nameof(appearanceTemplate));
            if (settings == null || !settings.IsValid) throw new ArgumentException("Invalid body visual settings.", nameof(settings));
            this.origin = origin;
            this.source = source;
            this.settings = settings.Copy();
            this.sharedSilhouette = sharedSilhouette;
            material = appearanceTemplate ? new Material(appearanceTemplate) : new Material(shader);
            material.name = "BodyVisualRuntime";
            material.hideFlags = HideFlags.HideAndDontSave;
            material.SetFloat(ModeId, (int)settings.Kind);
            material.SetColor(TintId, settings.Color);
            material.SetFloat(IntensityId, settings.Intensity);
            material.SetFloat(PatternScaleId, settings.PatternScale);
            material.SetFloat(MotionSpeedId, settings.MotionSpeed);
            hasPresenceProperty = material.HasProperty(Presence);
            hasRetiringProperty = material.HasProperty(Retiring);
            hasBodySurfaceProperty = material.HasProperty(BodySurfaceId);
            cachedSurfaceLook = hasBodySurfaceProperty && material.GetFloat(BodySurfaceId) > 0.5f;
            hasBodySourceTexelSizeProperty = material.HasProperty(BodySourceTexelSizeId);
            hasBodySourceUVRectProperty = material.HasProperty(BodySourceUVRectId);
            hasEffectPaddingProperty = material.HasProperty(EffectPaddingId);
            var pad = hasEffectPaddingProperty ? material.GetVector(EffectPaddingId) : new Vector4(3, 10, 3, 0);
            if (cachedSurfaceLook)
            {
                var required = settings.Kind switch
                {
                    BodyVisualKind.Burning => new Vector4(4, 9, 2, 0),
                    BodyVisualKind.Poisoned => new Vector4(11, 6, 6, 0),
                    BodyVisualKind.Electrified => new Vector4(3, 3, 2, 0),
                    BodyVisualKind.Bleeding => new Vector4(2, 1, 3, 0),
                    BodyVisualKind.Weakened => new Vector4(2, 24, 1, 0),
                    BodyVisualKind.Resonating => new Vector4(24, 1, 8, 0),
                    BodyVisualKind.FrozenSolid => new Vector4(3, 3, 3, 0),
                    _ => Vector4.zero
                };
                pad = Vector4.Max(pad, required);
            }
            cachedEffectPadding = new Vector4(Mathf.Clamp(pad.x, 0, 32), Mathf.Clamp(pad.y, 0, 48), Mathf.Clamp(pad.z, 0, 32), 0);
            root = new GameObject("BodyVisual_" + settings.Kind) { hideFlags = HideFlags.DontSave };
            root.transform.SetParent(origin, false);
            style = root.AddComponent<SpriteRenderer>();
            style.sharedMaterial = material;
            style.enabled = false;
            view = new RenderPoseRenderer(root.transform, style);
            if ((int)settings.Kind >= (int)BodyVisualKind.Frozen)
            {
                // Union the actual posed layers on the GPU; no texture readability/import changes.
                if (sharedSilhouette != null)
                {
                    silhouette = sharedSilhouette.Texture;
                    maskCommands = sharedSilhouette.Commands;
                    ownsSilhouette = false;
                }
                else
                {
                    int res = defaultSilhouetteResolution;
                    silhouette = new RenderTexture(res, res, 0, RenderTextureFormat.ARGB32)
                    {
                        name = "BodyVisualSilhouette", hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                    };
                    silhouette.Create();
                    maskCommands = new CommandBuffer { name = "BodyVisualSilhouette" };
                    ownsSilhouette = true;
                }
                material.SetTexture(BodyMaskId, silhouette);
                atmosphereMaterial = new Material(material) { name = "BodyVisualAtmosphere", hideFlags = HideFlags.HideAndDontSave };
                atmosphereMaterial.SetFloat(BodyLayerId, 1f);
                atmHasPresenceProperty = atmosphereMaterial.HasProperty(Presence);
                atmHasRetiringProperty = atmosphereMaterial.HasProperty(Retiring);
                atmosphere = new GameObject("BodyVisualAtmosphere") { hideFlags = HideFlags.DontSave };
                atmosphere.transform.SetParent(origin, false);
                atmosphereMesh = new Mesh { name = "BodyVisualAtmosphere", hideFlags = HideFlags.HideAndDontSave };
                atmosphereMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f)
                };
                atmosphereMesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
                atmosphereMesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
                atmosphereMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                atmosphereMesh.RecalculateBounds();
                atmosphere.AddComponent<MeshFilter>().sharedMesh = atmosphereMesh;
                atmosphereRenderer = atmosphere.AddComponent<MeshRenderer>();
                atmosphereRenderer.sharedMaterial = atmosphereMaterial;
                atmosphereRenderer.shadowCastingMode = ShadowCastingMode.Off;
                atmosphereRenderer.receiveShadows = false;
                atmosphereRenderer.enabled = false;
                if (settings.HasSmallParticles &&
                    !(settings.Kind == BodyVisualKind.Bleeding && material.HasProperty(WorldDropsActiveId)) &&
                    SystemInfo.supportsAsyncGPUReadback)
                {
                    var specksShader = resources.Specks;
                    if (specksShader && specksShader.isSupported) specks = new BodyStatusSpecks(origin, specksShader, settings);
                }
                if (settings.Kind == BodyVisualKind.Burning && material.HasProperty(UseLocalizedFireId) &&
                    material.GetFloat(UseLocalizedFireId) > 0.5f)
                    localizedFire = new BodyStatusFire(origin, material);
                else if (settings.Kind == BodyVisualKind.Burning && material.HasProperty(UseParticlesId) &&
                    material.GetFloat(UseParticlesId) > 0.5f)
                {
                    if (SystemInfo.supportsAsyncGPUReadback) particles = new BodyStatusParticles(origin, material);
                    else atmosphereMaterial.SetFloat(UseParticlesId, 0f); // Keep a visible GPU-only fallback.
                }
            }
        }

        public void SetPalette(VisualPalette palette)
        {
            if (hasAppliedPalette && appliedPalette.Monochrome == palette.Monochrome && appliedPalette.Ink == palette.Ink)
                return;
            hasAppliedPalette = true;
            appliedPalette = palette;
            palette.Apply(material); palette.Apply(atmosphereMaterial);
            specks?.SetPalette(palette); particles?.SetPalette(palette); localizedFire?.SetPalette(palette);
        }

        /// <summary>Composition is per entity; authored templates and source renderers remain read-only.</summary>
        public void SetComposition(float opacity, int sortingOffset, int smallParticleBudget)
        {
            compositionOpacity = BodyVisualSettings.InRange(opacity, 0f, 1f) ? opacity : 1f;
            accentOpacity = Mathf.Sqrt(compositionOpacity);
            compositionOrder = Mathf.Clamp(sortingOffset, 0, 64);
            particleBudget = Mathf.Clamp(smallParticleBudget, 0, MaximumSmallParticles);
        }

        /// <summary>Optional camera-facing depth separation along -forward to avoid 3D perspective Z-fighting (HD-2D). Keep 0 for 2D.</summary>
        public void SetDepthOffset(float overlayTowardCamera)
            => depthOffset = BodyVisualSettings.InRange(overlayTowardCamera, 0f, 1f) ? overlayTowardCamera : 0f;

        /// <summary>Owner-clocked presence; source lifetime and gameplay state remain with the caller.</summary>
        public void SetPresence(float amount, bool isRetiring)
        {
            presence = BodyVisualSettings.InRange(amount, 0f, 1f) ? amount : 0f;
            retiring = isRetiring;
        }

        private void ApplyPresence(Material target, bool hasPres, bool hasRet)
        {
            if (hasPres) target.SetFloat(Presence, presence);
            if (hasRet) target.SetFloat(Retiring, retiring ? 1f : 0f);
        }

        private void HidePresentation()
        {
            view.Hide();
            if (atmosphereRenderer && atmosphereRenderer.enabled) atmosphereRenderer.enabled = false;
            particles?.Hide();
            localizedFire?.Hide();
            specks?.Hide();
        }

        /// <returns>False when the source is gone/unsupported or a single pulse has ended.</returns>
        public bool Update(float elapsed, Renderer body)
            => Update(elapsed, body, null);

        internal bool Update(float elapsed, Renderer body, BodyVisualBoundsCache boundsCache)
        {
            if (disposed) return false;
            if (!origin || !body || !BodyVisualSettings.InRange(elapsed, 0f, float.MaxValue)) return false;
            var frameCtx = EntityFrameContext.Capture(origin, body, boundsCache);
            return Update(elapsed, in frameCtx, null, true);
        }

        internal bool Update(float elapsed, in EntityFrameContext frameCtx, RenderPoseSnapshot externalSnapshot, bool externalCaptureSucceeded)
        {
            if (disposed) return false;
            var body = frameCtx.Body;
            if (!origin || !body || !BodyVisualSettings.InRange(elapsed, 0f, float.MaxValue)) return false;
            ownSilhouetteDirtyThisFrame = false;
            bool pulse = settings.Kind == BodyVisualKind.ShadowPulse;
            if (pulse && !settings.Repeat && elapsed >= settings.PulseDuration) return false;
            var sample = pulse ? settings.EvaluatePulse(elapsed) : new BodyPulseSample(true, 1f, 1f);
            if (!sample.Visible || !frameCtx.BodyVisible)
            {
                HidePresentation();
                if (retiring) specks?.Clear();
                if (externalSnapshot == null || pulse) snapshot.Clear();
                capturedCycle = -1f;
                return true;
            }

            RenderPoseSnapshot activeSnapshot;
            if (externalSnapshot != null && !pulse)
            {
                if (!externalCaptureSucceeded)
                {
                    HidePresentation();
                    return false;
                }
                activeSnapshot = externalSnapshot;
                pulsePivot = frameCtx.PulsePivot;
            }
            else
            {
                float cycle = pulse && settings.Repeat ? Mathf.Floor(elapsed / settings.PulseInterval) : 0f;
                if (!pulse || capturedCycle != cycle || snapshot.Layers.Count == 0)
                {
                    // Unbind only MeshFilter borrowed meshes before TryCapture clears/destroys owned meshes.
                    view.UnbindBorrowedMeshes();
                    if (!source.TryCapture(snapshot, origin))
                    {
                        HidePresentation();
                        return false;
                    }
                    capturedCycle = cycle;
                    pulsePivot = frameCtx.PulsePivot;
                }
                activeSnapshot = snapshot;
            }

            if (activeSnapshot.Layers.Count == 0)
            {
                HidePresentation();
                specks?.Clear();
                capturedCycle = -1f;
                return true;
            }

            int bodyLayer = frameCtx.BodyLayer;
            if (root.layer != bodyLayer) root.layer = bodyLayer;
            if (style.gameObject.layer != bodyLayer) style.gameObject.layer = bodyLayer;
            if (style.sortingLayerID != frameCtx.BodySortingLayerId) style.sortingLayerID = frameCtx.BodySortingLayerId;
            int desiredStyleOrder = frameCtx.BodySortingOrder + (pulse ? -1 : 1 + compositionOrder);
            if (style.sortingOrder != desiredStyleOrder) style.sortingOrder = desiredStyleOrder;
            float scale = pulse ? sample.Scale : settings.Kind == BodyVisualKind.Glow && !cachedSurfaceLook ? 1.035f : 1f;
            bool planeAlignedWithOrigin = frameCtx.PlaneAlignedWithOrigin;
            Matrix4x4 worldToPlane = frameCtx.WorldToPlane;
            Matrix4x4 planeToWorld = frameCtx.PlaneToWorld;
            Quaternion planeWorldRot = frameCtx.PlaneWorldRot;
            Vector3 planeRight = frameCtx.PlaneRight;
            Vector3 planeUp = frameCtx.PlaneUp;
            Vector3 planeForward = frameCtx.PlaneForward;
            lastPlaneRight = planeRight;
            lastPlaneForward = planeForward;

            Vector3 styleDepthLocal = Vector3.zero;
            if (depthOffset > 0f)
            {
                float zShift = pulse ? depthOffset : -(depthOffset + compositionOrder * 0.0005f);
                styleDepthLocal = origin.InverseTransformVector(planeForward * zShift);
            }
            // Expand the visual around the body centre, never the feet, Core or collider.
            Vector3 desiredRootPos = pulsePivot * (1f - scale) + styleDepthLocal;
            Vector3 desiredRootScale = Vector3.one * scale;
            if (root.transform.localPosition != desiredRootPos) root.transform.localPosition = desiredRootPos;
            if (root.transform.localScale != desiredRootScale) root.transform.localScale = desiredRootScale;
            float fallbackPresence = presence < 0f || hasPresenceProperty ? 1f : Mathf.SmoothStep(0f, 1f, presence);
            float matOpacity = sample.Opacity * compositionOpacity * fallbackPresence;
            float matRetiring = retiring ? 1f : 0f;
            var size = frameCtx.Size;
            Vector3 pivotInPlane = (pulse && planeAlignedWithOrigin) ? pulsePivot : frameCtx.PivotInPlane;
            var bounds = (pulse && planeAlignedWithOrigin)
                ? new Vector4(pivotInPlane.x, pivotInPlane.y, frameCtx.Bounds.z, frameCtx.Bounds.w)
                : frameCtx.Bounds;
            if (!hasMatUniformCache || cachedMatClock != elapsed)
            {
                material.SetFloat(Clock, elapsed);
                cachedMatClock = elapsed;
            }
            if (!hasMatUniformCache || cachedMatOpacity != matOpacity)
            {
                material.SetFloat(Opacity, matOpacity);
                cachedMatOpacity = matOpacity;
            }
            if (!hasMatUniformCache || cachedMatPresence != presence || cachedMatRetiring != matRetiring)
            {
                ApplyPresence(material, hasPresenceProperty, hasRetiringProperty);
                cachedMatPresence = presence;
                cachedMatRetiring = matRetiring;
            }
            if (!hasMatUniformCache || cachedMatBounds != bounds)
            {
                material.SetVector(BodyBounds, bounds);
                cachedMatBounds = bounds;
            }
            if (!hasMatUniformCache || cachedMatWorldToPlane != worldToPlane)
            {
                material.SetMatrix(WorldToBody, worldToPlane);
                cachedMatWorldToPlane = worldToPlane;
            }
            hasMatUniformCache = true;
            view.Apply(activeSnapshot);
            // Every authored surface, including glow/pulse, needs the current sprite frame's private UV mapping.
            if (atmosphereRenderer || hasBodySourceTexelSizeProperty)
                UpdateSourceMappingAndSilhouette(bounds, worldToPlane);
            if (atmosphereRenderer)
            {
                if (sourcePixelSize <= 0f) sourcePixelSize = MeasureSourcePixelSize(activeSnapshot, size.y);
                material.SetFloat(PixelSize, sourcePixelSize);
                atmosphereMaterial.SetFloat(PixelSize, sourcePixelSize);
                // Reserve the actual pixel envelope even for very small/wide actors.
                var padding = cachedEffectPadding;
                float atmW = size.x + padding.x * 2f * sourcePixelSize;
                float atmH = size.y + (padding.y + padding.z) * sourcePixelSize;
                float atmYOffset = (padding.y - padding.z) * 0.5f * sourcePixelSize;
                float atmDepthShift = depthOffset > 0f ? -(depthOffset * 1.35f + compositionOrder * 0.0005f) : 0f;
                if (planeAlignedWithOrigin)
                {
                    var atmTr = atmosphere.transform;
                    if (atmTr.localRotation != Quaternion.identity) atmTr.localRotation = Quaternion.identity;
                    var desiredAtmPos = pulsePivot + Vector3.up * atmYOffset +
                        (atmDepthShift != 0f ? origin.InverseTransformVector(planeForward * atmDepthShift) : Vector3.zero);
                    var desiredAtmScale = new Vector3(atmW, atmH, 1f);
                    if (atmTr.localPosition != desiredAtmPos) atmTr.localPosition = desiredAtmPos;
                    if (atmTr.localScale != desiredAtmScale) atmTr.localScale = desiredAtmScale;
                }
                else
                {
                    Vector3 worldPos = planeToWorld.MultiplyPoint3x4(
                        new Vector3(pivotInPlane.x, pivotInPlane.y + atmYOffset, pivotInPlane.z + atmDepthShift));
                    var atmTr = atmosphere.transform;
                    atmTr.position = worldPos;
                    atmTr.rotation = planeWorldRot;
                    Vector3 parentLossy = origin.lossyScale;
                    atmTr.localScale = new Vector3(
                        atmW / Mathf.Max(Mathf.Abs(parentLossy.x), 1e-5f),
                        atmH / Mathf.Max(Mathf.Abs(parentLossy.y), 1e-5f),
                        1f / Mathf.Max(Mathf.Abs(parentLossy.z), 1e-5f));
                }
                if (atmosphere.layer != bodyLayer) atmosphere.layer = bodyLayer;
                if (atmosphereRenderer.sortingLayerID != frameCtx.BodySortingLayerId) atmosphereRenderer.sortingLayerID = frameCtx.BodySortingLayerId;
                int desiredAtmOrder = frameCtx.BodySortingOrder + 2 + compositionOrder;
                if (atmosphereRenderer.sortingOrder != desiredAtmOrder) atmosphereRenderer.sortingOrder = desiredAtmOrder;
                float atmOpacity = sample.Opacity * accentOpacity * fallbackPresence;
                if (!hasAtmUniformCache || cachedAtmClock != elapsed)
                {
                    atmosphereMaterial.SetFloat(Clock, elapsed);
                    cachedAtmClock = elapsed;
                }
                if (!hasAtmUniformCache || cachedAtmOpacity != atmOpacity)
                {
                    atmosphereMaterial.SetFloat(Opacity, atmOpacity);
                    cachedAtmOpacity = atmOpacity;
                }
                if (!hasAtmUniformCache || cachedAtmPresence != presence || cachedAtmRetiring != matRetiring)
                {
                    ApplyPresence(atmosphereMaterial, atmHasPresenceProperty, atmHasRetiringProperty);
                    cachedAtmPresence = presence;
                    cachedAtmRetiring = matRetiring;
                }
                if (!hasAtmUniformCache || cachedAtmBounds != bounds)
                {
                    atmosphereMaterial.SetVector(BodyBounds, bounds);
                    cachedAtmBounds = bounds;
                }
                if (!hasAtmUniformCache || cachedAtmWorldToPlane != worldToPlane)
                {
                    atmosphereMaterial.SetMatrix(WorldToBody, worldToPlane);
                    cachedAtmWorldToPlane = worldToPlane;
                }
                hasAtmUniformCache = true;
                if (!atmosphereRenderer.enabled) atmosphereRenderer.enabled = true;
                particles?.Update(elapsed, body, bounds, sourcePixelSize, silhouette);
                localizedFire?.Update(elapsed, body, bounds, sourcePixelSize);
                if (specks != null)
                {
                    specks.SetPresentationPlane(planeRight, planeUp, planeForward,
                        depthOffset > 0f ? depthOffset * 1.6f + compositionOrder * 0.0005f : 0f,
                        planeAlignedWithOrigin ? (Matrix4x4?)null : planeToWorld);
                    specks.Update(elapsed, body, bounds, sourcePixelSize, silhouette, accentOpacity, compositionOrder, particleBudget,
                        !retiring, presence < 0f ? 1f : presence);
                }
                if (particles != null) atmosphereMaterial.SetFloat(UseParticlesId, particles.NeedsFallback ? 0f : 1f);
            }
            return true;
        }

        // Emitted accents use a bounded authored texel, never the current pose envelope.
        internal static float EmissionPixelSize(float pixelSize) => Mathf.Clamp(pixelSize, 0.001f, 1f / 16f);

        // A texel keeps its size while the pose bounds change; the shader grid is local to the entity.
        // UV edge lengths also cover Spine without introducing a Spine/Runtime dependency here.
        private float MeasureSourcePixelSize(RenderPoseSnapshot activeSnapshot, float fallbackHeight)
        {
            var samples = new List<float>();
            foreach (var layer in activeSnapshot.Layers)
            {
                if (layer.Sprite)
                {
                    samples.Add(Mathf.Abs(layer.Scale.x) / layer.Sprite.pixelsPerUnit);
                    samples.Add(Mathf.Abs(layer.Scale.y) / layer.Sprite.pixelsPerUnit);
                    continue;
                }
                if (!layer.Mesh) continue;
                var vertices = layer.Mesh.vertices;
                var uv = layer.Mesh.uv;
                if (uv.Length != vertices.Length) continue;
                for (int sub = 0; sub < Mathf.Min(layer.Mesh.subMeshCount, layer.Textures.Count); sub++)
                {
                    var texture = layer.Textures[sub];
                    if (!texture) continue;
                    var indices = layer.Mesh.GetTriangles(sub);
                    for (int i = 0; i + 2 < Mathf.Min(indices.Length, 24); i += 3)
                    {
                        for (int edge = 0; edge < 3; edge++)
                        {
                            int a = indices[i + edge], b = indices[i + (edge + 1) % 3];
                            float texels = Vector2.Scale(uv[b] - uv[a], new Vector2(texture.width, texture.height)).magnitude;
                            float distance = Vector3.Scale(vertices[b] - vertices[a], layer.Scale).magnitude;
                            if (texels > 0.5f && distance > 0.00001f) samples.Add(distance / texels);
                        }
                    }
                }
            }
            samples.RemoveAll(value => !BodyVisualSettings.InRange(value, 0.00001f, float.MaxValue));
            if (samples.Count == 0) return Mathf.Max(fallbackHeight / 48f, 0.001f);
            samples.Sort();
            return samples[samples.Count / 2];
        }

        private static SpriteGeometryEntry GetOrBuildSpriteGeometry(Sprite spriteData)
        {
            if (SpriteGeometryCache.TryGetValue(spriteData, out var cached))
            {
                if (cached.Mesh) return cached;
                SpriteGeometryCache.Remove(spriteData);
            }

            if (SpriteGeometryCache.Count > 512)
                ResetSpriteGeometryCache();

            var uv = spriteData.uv;
            var min = Vector2.one;
            var max = Vector2.zero;
            for (int i = 0; i < uv.Length; i++)
            {
                min = Vector2.Min(min, uv[i]);
                max = Vector2.Max(max, uv[i]);
            }
            var rect = new Vector4(min.x, min.y, max.x - min.x, max.y - min.y);

            Mesh mesh = null;
            var verts2D = spriteData.vertices;
            var tris16 = spriteData.triangles;
            if (verts2D != null && verts2D.Length >= 3 && uv.Length == verts2D.Length && tris16 != null && tris16.Length >= 3)
            {
                var verts3D = new Vector3[verts2D.Length];
                var colors32 = new Color32[verts2D.Length];
                var white = new Color32(255, 255, 255, 255);
                for (int i = 0; i < verts2D.Length; i++)
                {
                    verts3D[i] = new Vector3(verts2D[i].x, verts2D[i].y, 0f);
                    colors32[i] = white;
                }
                var tris32 = new int[tris16.Length];
                for (int i = 0; i < tris16.Length; i++)
                    tris32[i] = tris16[i];

                mesh = new Mesh
                {
                    name = "BodyVisualSpriteMaskMesh",
                    hideFlags = HideFlags.HideAndDontSave
                };
                mesh.SetVertices(verts3D);
                mesh.SetUVs(0, uv);
                mesh.SetColors(colors32);
                mesh.SetTriangles(tris32, 0, true);
            }

            var entry = new SpriteGeometryEntry(rect, mesh);
            SpriteGeometryCache[spriteData] = entry;
            return entry;
        }

        private static ulong MixHash(ulong hash, int value)
        {
            unchecked
            {
                hash ^= (uint)value;
                return hash * 1099511628211UL;
            }
        }

        private static ulong MixFloat(ulong hash, float value) =>
            MixHash(hash, BitConverter.SingleToInt32Bits(value));

        private static ulong MixLong(ulong hash, long value) =>
            MixHash(MixHash(hash, (int)value), (int)(value >> 32));

        // Silhouette pass transforms vertices by ((worldToPlane * localToWorld) - bounds.xy) * bounds.zw + 0.5.
        // Quantizing only the normalized UV translation to 1/2048 (1/8th of a 256px texel) absorbs +/-1e-6
        // InverseTransformPoint jitter during rigid shakes while keeping exact scale/rotation hashes.
        internal static bool TryQuantizeRelativeUv(float relPos, float boundsOrigin, float boundsInvSize, out long quantized)
        {
            float uv = (relPos - boundsOrigin) * boundsInvSize;
            if (!float.IsFinite(uv) || Mathf.Abs(uv) > 16384f)
            {
                quantized = 0L;
                return false;
            }
            quantized = (long)Math.Round((double)uv * 2048.0);
            return true;
        }

        private void UpdateSourceMappingAndSilhouette(Vector4 bounds, Matrix4x4 worldToPlane)
        {
            bool shouldRenderSilhouette = maskCommands != null && (sharedSilhouette == null || !sharedSilhouette.RenderedThisFrame);
            if (!shouldRenderSilhouette && !hasBodySourceTexelSizeProperty)
                return;

            int viewCount = view.ActiveViewCount;
            bool canReuseSilhouette = shouldRenderSilhouette && silhouette && silhouette.IsCreated();
            ulong poseSignature = 14695981039346656037UL;
            if (canReuseSilhouette)
            {
                // Omit absolute bounds.xy: Pass 1 renders strictly in bounds-centered silhouette UV space.
                poseSignature = MixFloat(poseSignature, bounds.z);
                poseSignature = MixFloat(poseSignature, bounds.w);
                poseSignature = MixHash(poseSignature, viewCount);
            }

            for (int r = 0; r < viewCount; r++)
            {
                var layerView = view.GetView(r);
                if (layerView == null || !layerView.Active || !layerView.Renderer || !layerView.Renderer.enabled)
                    continue;

                var renderer = layerView.Renderer;
                var spriteRenderer = layerView.SpriteRenderer;
                if (spriteRenderer != null)
                {
                    var spriteData = spriteRenderer.sprite;
                    if (!spriteData) continue;

                    if (hasBodySourceTexelSizeProperty && !ReferenceEquals(layerView.LastMappedSprite, spriteData))
                    {
                        var texture = spriteData.texture;
                        if (texture)
                        {
                            sourceTextureProperties.Clear();
                            renderer.GetPropertyBlock(sourceTextureProperties);
                            sourceTextureProperties.SetVector(BodySourceTexelSizeId,
                                new Vector4(1f / texture.width, 1f / texture.height, texture.width, texture.height));
                            if (hasBodySourceUVRectProperty)
                            {
                                var geom = GetOrBuildSpriteGeometry(spriteData);
                                sourceTextureProperties.SetVector(BodySourceUVRectId, geom.UvRect);
                            }
                            renderer.SetPropertyBlock(sourceTextureProperties);
                            layerView.LastMappedSprite = spriteData;
                        }
                    }

                    if (canReuseSilhouette)
                    {
                        if (spriteRenderer.drawMode != SpriteDrawMode.Simple)
                        {
                            // Non-simple draw modes (Sliced/Tiled) depend on tileMode/adaptiveModeThreshold and use DrawRenderer.
                            canReuseSilhouette = false;
                        }
                        else
                        {
                            poseSignature = MixHash(poseSignature, RuntimeHelpers.GetHashCode(spriteData));
                            poseSignature = MixHash(poseSignature, (spriteRenderer.flipX ? 1 : 0) | (spriteRenderer.flipY ? 2 : 0));
                            poseSignature = MixFloat(poseSignature, spriteRenderer.color.a);
                            // Combine worldToPlane * localToWorld and subtract bounds.xy so rigid shakes/world translations
                            // do not bust the silhouette RT cache while keeping exact linear rotation/scale sensitivity.
                            var rel = worldToPlane * renderer.localToWorldMatrix;
                            if (TryQuantizeRelativeUv(rel.m03, bounds.x, bounds.z, out long qtx) &&
                                TryQuantizeRelativeUv(rel.m13, bounds.y, bounds.w, out long qty))
                            {
                                poseSignature = MixFloat(poseSignature, rel.m00);
                                poseSignature = MixFloat(poseSignature, rel.m01);
                                poseSignature = MixFloat(poseSignature, rel.m10);
                                poseSignature = MixFloat(poseSignature, rel.m11);
                                poseSignature = MixLong(poseSignature, qtx);
                                poseSignature = MixLong(poseSignature, qty);
                            }
                            else
                            {
                                canReuseSilhouette = false;
                            }
                        }
                    }
                }
                else
                {
                    // Spine/MeshRenderer layers may mutate vertices in place; always redraw silhouette.
                    canReuseSilhouette = false;
                    var filter = layerView.Filter;
                    int count = filter && filter.sharedMesh ? filter.sharedMesh.subMeshCount : 1;
                    if (hasBodySourceTexelSizeProperty)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            sourceTextureProperties.Clear();
                            renderer.GetPropertyBlock(sourceTextureProperties, i);
                            var texture = sourceTextureProperties.GetTexture(MainTexId);
                            if (texture)
                            {
                                sourceTextureProperties.SetVector(BodySourceTexelSizeId,
                                    new Vector4(1f / texture.width, 1f / texture.height, texture.width, texture.height));
                                if (hasBodySourceUVRectProperty)
                                {
                                    var rect = new Vector4(0, 0, 1, 1);
                                    if (filter && filter.sharedMesh)
                                    {
                                        filter.sharedMesh.GetUVs(0, sourceUvs);
                                        filter.sharedMesh.GetTriangles(sourceIndices, i);
                                        var min = new Vector2(float.MaxValue, float.MaxValue);
                                        var max = new Vector2(float.MinValue, float.MinValue);
                                        for (int k = 0; k < sourceIndices.Count; k++)
                                        {
                                            int index = sourceIndices[k];
                                            if (index >= 0 && index < sourceUvs.Count)
                                            {
                                                min = Vector2.Min(min, sourceUvs[index]);
                                                max = Vector2.Max(max, sourceUvs[index]);
                                            }
                                        }
                                        if (max.x > min.x && max.y > min.y)
                                            rect = new Vector4(min.x, min.y, max.x - min.x, max.y - min.y);
                                    }
                                    sourceTextureProperties.SetVector(BodySourceUVRectId, rect);
                                }
                                renderer.SetPropertyBlock(sourceTextureProperties, i);
                            }
                        }
                    }
                }
            }

            if (!shouldRenderSilhouette) return;

            int currentFrame = Time.frameCount;
            bool alreadyHasValidRender = sharedSilhouette != null ? sharedSilhouette.HasValidRender : ownSilhouetteHasValidRender;
            if (canReuseSilhouette)
            {
                if (sharedSilhouette != null)
                {
                    bool committedMatch = sharedSilhouette.PendingToken == 0 &&
                        sharedSilhouette.HasValidRender &&
                        sharedSilhouette.LastSignature == poseSignature &&
                        (currentFrame - sharedSilhouette.LastRenderFrame) < 30;
                    bool pendingMatch = sharedSilhouette.PendingToken != 0 &&
                        sharedSilhouette.PendingFrame == currentFrame &&
                        sharedSilhouette.PendingSignature == poseSignature;
                    if (committedMatch || pendingMatch)
                    {
                        sharedSilhouette.RenderedThisFrame = true;
                        sharedSilhouette.DirtyThisFrame = pendingMatch;
                        return;
                    }
                }
                else
                {
                    bool committedMatch = ownPendingToken == 0 &&
                        ownSilhouetteHasValidRender &&
                        ownSilhouetteSignature == poseSignature &&
                        (currentFrame - ownSilhouetteRenderFrame) < 30;
                    bool pendingMatch = ownPendingToken != 0 &&
                        ownPendingFrame == currentFrame &&
                        ownPendingSignature == poseSignature;
                    if (committedMatch || pendingMatch)
                    {
                        ownSilhouetteDirtyThisFrame = pendingMatch;
                        return;
                    }
                }
            }

            // Defer steady-state Simple-sprite silhouette draws to the single per-frame SRP beginCameraRendering batch
            // to eliminate mid-LateUpdate ParticleSystem.EndUpdateAll / BoundingVolumes sync stalls.
            if (canReuseSilhouette && alreadyHasValidRender && BodyVisualBatchRenderer.IsDeferredBatchAvailable)
            {
                bool allSimpleMeshReady = true;
                for (int r = 0; r < viewCount; r++)
                {
                    var layerView = view.GetView(r);
                    if (layerView == null || !layerView.Active || !layerView.Renderer || !layerView.Renderer.enabled)
                        continue;
                    var sr = layerView.SpriteRenderer;
                    if (sr == null || !sr.sprite || sr.drawMode != SpriteDrawMode.Simple || !sr.sprite.texture)
                    {
                        allSimpleMeshReady = false;
                        break;
                    }
                    var geom = GetOrBuildSpriteGeometry(sr.sprite);
                    if (!geom.Mesh)
                    {
                        allSimpleMeshReady = false;
                        break;
                    }
                }

                if (allSimpleMeshReady)
                {
                    int passIndex = BodyVisualBatchRenderer.BeginSilhouette(
                        silhouette,
                        sharedSilhouette,
                        sharedSilhouette == null ? this : null,
                        poseSignature,
                        currentFrame,
                        out int passToken);
                    for (int r = 0; r < viewCount; r++)
                    {
                        var layerView = view.GetView(r);
                        if (layerView == null || !layerView.Active || !layerView.Renderer || !layerView.Renderer.enabled)
                            continue;
                        var sr = layerView.SpriteRenderer;
                        var spriteData = sr.sprite;
                        var geom = GetOrBuildSpriteGeometry(spriteData);
                        BodyVisualBatchRenderer.AddSpriteMaskDraw(new BodyVisualBatchRenderer.SpriteMaskDrawOp(
                            geom.Mesh,
                            layerView.Renderer.localToWorldMatrix,
                            material,
                            spriteData.texture,
                            new Vector4(sr.flipX ? -1f : 1f, sr.flipY ? -1f : 1f, 1f, 1f),
                            sr.color));
                    }
                    BodyVisualBatchRenderer.EndSilhouette(passIndex);

                    if (sharedSilhouette != null)
                    {
                        sharedSilhouette.RenderedThisFrame = true;
                        sharedSilhouette.DirtyThisFrame = true;
                        sharedSilhouette.PendingToken = passToken;
                        sharedSilhouette.PendingSignature = poseSignature;
                        sharedSilhouette.PendingFrame = currentFrame;
                    }
                    else
                    {
                        ownSilhouetteDirtyThisFrame = true;
                        ownPendingToken = passToken;
                        ownPendingSignature = poseSignature;
                        ownPendingFrame = currentFrame;
                    }
                    return;
                }
            }

            // Cancel any older deferred pass targeting this RT before synchronous draw.
            BodyVisualBatchRenderer.Invalidate(silhouette);

            maskCommands.Clear();
            maskCommands.SetRenderTarget(silhouette);
            maskCommands.ClearRenderTarget(false, true, Color.clear);

            for (int r = 0; r < viewCount; r++)
            {
                var layerView = view.GetView(r);
                if (layerView == null || !layerView.Active || !layerView.Renderer || !layerView.Renderer.enabled)
                    continue;

                var renderer = layerView.Renderer;
                var spriteRenderer = layerView.SpriteRenderer;
                if (spriteRenderer != null)
                {
                    var spriteData = spriteRenderer.sprite;
                    if (!spriteData) continue;

                    if (spriteRenderer.drawMode == SpriteDrawMode.Simple)
                    {
                        var geom = GetOrBuildSpriteGeometry(spriteData);
                        if (geom.Mesh && spriteData.texture)
                        {
                            maskDrawProperties.Clear();
                            maskDrawProperties.SetTexture(MainTexId, spriteData.texture);
                            maskDrawProperties.SetVector(FlipId, new Vector4(
                                spriteRenderer.flipX ? -1f : 1f,
                                spriteRenderer.flipY ? -1f : 1f,
                                1f, 1f));
                            maskDrawProperties.SetColor(RendererColorId, spriteRenderer.color);
                            // DrawMesh avoids scene-node SyncJobs (ParticleSystem.EndUpdateAll / BoundingVolumes) triggered by DrawRenderer.
                            maskCommands.DrawMesh(geom.Mesh, renderer.localToWorldMatrix, material, 0, 1, maskDrawProperties);
                            continue;
                        }
                    }
                    maskCommands.DrawRenderer(renderer, material, 0, 1);
                }
                else
                {
                    var filter = layerView.Filter;
                    var mesh = filter ? filter.sharedMesh : null;
                    int count = mesh ? mesh.subMeshCount : 1;
                    for (int i = 0; i < count; i++)
                    {
                        if (mesh)
                        {
                            maskDrawProperties.Clear();
                            renderer.GetPropertyBlock(maskDrawProperties, i);
                            if (maskDrawProperties.isEmpty && renderer.HasPropertyBlock())
                                renderer.GetPropertyBlock(maskDrawProperties);
                            maskCommands.DrawMesh(mesh, renderer.localToWorldMatrix, material, i, 1, maskDrawProperties);
                        }
                        else
                        {
                            maskCommands.DrawRenderer(renderer, material, i, 1);
                        }
                    }
                }
            }

            // This runs before normal camera rendering and must not retain a caller's render target.
            var previous = RenderTexture.active;
            try { Graphics.ExecuteCommandBuffer(maskCommands); }
            finally { RenderTexture.active = previous; }

            if (sharedSilhouette != null)
            {
                sharedSilhouette.RenderedThisFrame = true;
                sharedSilhouette.DirtyThisFrame = true;
                sharedSilhouette.HasValidRender = canReuseSilhouette;
                sharedSilhouette.LastSignature = poseSignature;
                sharedSilhouette.LastRenderFrame = currentFrame;
            }
            else
            {
                ownSilhouetteDirtyThisFrame = true;
                ownSilhouetteHasValidRender = canReuseSilhouette;
                ownSilhouetteSignature = poseSignature;
                ownSilhouetteRenderFrame = currentFrame;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            view.Dispose();
            snapshot.Dispose();
            if (atmosphereRenderer) atmosphereRenderer.enabled = false;
            particles?.Hide();
            localizedFire?.Hide();
            specks?.Hide();
            if (atmosphere) atmosphere.GetComponent<MeshFilter>().sharedMesh = null;
            particles?.Dispose();
            localizedFire?.Dispose();
            specks?.Dispose();
            if (ownsSilhouette)
            {
                ownPendingToken = 0;
                BodyVisualBatchRenderer.Invalidate(silhouette);
                maskCommands?.Dispose();
                if (silhouette) silhouette.Release();
                DestroyOwned(silhouette);
            }
            DestroyOwned(atmosphere);
            DestroyOwned(atmosphereMesh);
            DestroyOwned(atmosphereMaterial);
            DestroyOwned(root);
            DestroyOwned(material);
        }

        internal static void DestroyOwned(UnityEngine.Object value)
        {
            if (!value) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(value);
            else UnityEngine.Object.DestroyImmediate(value);
        }
    }
}
