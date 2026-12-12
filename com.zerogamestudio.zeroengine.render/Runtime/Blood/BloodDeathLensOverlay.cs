using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Camera-attached peripheral wet-glass pixel blood edge droplets for player hit and death.
    /// Keeps center combat and HUD corners clear, yields to external screen presentations on hit,
    /// and avoids double-vignetting when an external vital vignette is active.
    /// </summary>
    [DefaultExecutionOrder(10050)]
    public sealed class BloodDeathLensOverlay : MonoBehaviour
    {
        private static readonly int LensParamsId = Shader.PropertyToID("_LensParams");
        private static readonly int ImpactDirId = Shader.PropertyToID("_ImpactDir");
        private static readonly int LensModeId = Shader.PropertyToID("_LensMode");

        private BloodVisualContext context;
        private Mesh quadMesh;
        private Material lensMaterial;
        private MeshRenderer meshRenderer;
        private MaterialPropertyBlock block;
        private Camera boundCamera;
        private float age;
        private float duration;
        private float seed;
        private int styleId;
        private Vector2 impactDir;
        private float intensity;
        private bool isDeathMode;
        private bool playing;

        public bool IsPlaying => playing;

        internal static void Play(BloodVisualContext context, Vector2 hitDirection, uint seedValue, bool isDeath = true)
        {
            if (context == null || context.IsDisposed) return;
            var art = context.ArtDirection;
            if (art == BloodArtDirection.Baseline) return;
            if (!isDeath && context.SuppressHitLensOverlay != null && context.SuppressHitLensOverlay()) return;
            var current = context.DeathLens;
            if (!isDeath && current && current.playing && current.isDeathMode) return;
            var shader = context.Resources.DeathLensShader;
            if (!shader || !shader.isSupported) return;
            var cam = context.ViewCamera != null ? context.ViewCamera() : Camera.main;
            if (!cam) return;

            if (!current)
            {
                var go = new GameObject("ZeroEngine Blood Death Lens") { hideFlags = HideFlags.DontSave };
                current = go.AddComponent<BloodDeathLensOverlay>();
                current.Initialize(context, shader);
                context.DeathLens = current;
            }
            var profile = BloodArtProfile.For(art);
            current.StartOverlay(cam, hitDirection, seedValue, profile, isDeath);
        }

        internal static void StopAndClear(BloodVisualContext context)
        {
            if (context == null || !context.DeathLens) return;
            var host = context.DeathLens;
            context.DeathLens = null;
            host.DisposeResources();
            BloodVisualResources.DestroyOwned(host.gameObject);
        }

        internal void RefreshUniforms()
        {
            if (playing) SyncTransformAndUniforms();
        }

        private void Initialize(BloodVisualContext owner, Shader shader)
        {
            context = owner;
            lensMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            block = new MaterialPropertyBlock();
            quadMesh = new Mesh { name = "ZeroEngineBloodDeathLensQuad", hideFlags = HideFlags.HideAndDontSave };
            quadMesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f),
            };
            quadMesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
            };
            quadMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            quadMesh.RecalculateBounds();

            gameObject.AddComponent<MeshFilter>().sharedMesh = quadMesh;
            meshRenderer = gameObject.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = lensMaterial;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            meshRenderer.enabled = false;
            enabled = false;
        }

        private static int ResolveVisibleLayer(Camera cam)
        {
            int mask = cam.cullingMask;
            int camLayer = cam.gameObject.layer;
            if ((mask & (1 << camLayer)) != 0) return camLayer;
            if ((mask & 1) != 0) return 0;
            for (int i = 0; i < 32; i++)
                if ((mask & (1 << i)) != 0) return i;
            return camLayer;
        }

        private void StartOverlay(Camera cam, Vector2 direction, uint seedValue, in BloodArtProfile profile, bool isDeath)
        {
            boundCamera = cam;
            gameObject.layer = ResolveVisibleLayer(cam);
            age = 0.02f;
            isDeathMode = isDeath;
            duration = isDeath ? profile.LensDuration : 1.45f;
            seed = 1f + (seedValue % 997u);
            styleId = profile.StyleId;
            impactDir = direction.sqrMagnitude > 0.001f ? direction.normalized : new Vector2(1f, 0.15f).normalized;
            intensity = isDeath ? profile.LensIntensity : profile.LensIntensity * 0.96f;
            playing = true;
            meshRenderer.enabled = true;
            enabled = true;
            SyncTransformAndUniforms();
        }

        private void LateUpdate()
        {
            if (!playing) return;
            if (context == null || context.ArtDirection == BloodArtDirection.Baseline)
            {
                StopPlayback();
                return;
            }
            if (!isDeathMode && context.SuppressHitLensOverlay != null && context.SuppressHitLensOverlay())
            {
                StopPlayback();
                return;
            }
            if (!boundCamera)
            {
                boundCamera = context.ViewCamera != null ? context.ViewCamera() : Camera.main;
                if (!boundCamera) { StopPlayback(); return; }
            }
            float dt = context.RealtimeDeltaTime != null ? context.RealtimeDeltaTime() : Time.unscaledDeltaTime;
            if (float.IsFinite(dt) && dt > 0f)
                age += Mathf.Min(dt, 0.05f);
            if (age >= duration)
            {
                StopPlayback();
                return;
            }
            SyncTransformAndUniforms();
        }

        private void SyncTransformAndUniforms()
        {
            if (!boundCamera || !meshRenderer) return;
            int visLayer = ResolveVisibleLayer(boundCamera);
            if (gameObject.layer != visLayer) gameObject.layer = visLayer;
            float dist = Mathf.Max(0.15f, boundCamera.nearClipPlane + 0.06f);
            float height, width;
            float aspect = Mathf.Max(0.5f, boundCamera.aspect);
            if (boundCamera.orthographic)
            {
                height = boundCamera.orthographicSize * 2f;
                width = height * aspect;
            }
            else
            {
                height = 2f * dist * Mathf.Tan(boundCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
                width = height * aspect;
            }
            transform.position = boundCamera.transform.position + boundCamera.transform.forward * dist;
            transform.rotation = boundCamera.transform.rotation;
            transform.localScale = new Vector3(width * 1.02f, height * 1.02f, 1f);

            bool externalVignette = context != null && context.ExternalVignetteActive != null && context.ExternalVignetteActive();
            float paletteOverride = context != null ? (context.UseInkPalette ? 1f : -1f) : 0f;
            block.Clear();
            block.SetVector(LensParamsId, new Vector4(age, duration, seed, styleId));
            block.SetVector(ImpactDirId, new Vector4(impactDir.x, impactDir.y, aspect, intensity));
            block.SetVector(LensModeId, new Vector4(isDeathMode ? 1f : 0f, externalVignette ? 1f : 0f, paletteOverride, 0f));
            meshRenderer.SetPropertyBlock(block);
        }

        private void StopPlayback()
        {
            playing = false;
            if (meshRenderer) meshRenderer.enabled = false;
            enabled = false;
        }

        private void DisposeResources()
        {
            if (lensMaterial) BloodVisualResources.DestroyOwned(lensMaterial);
            if (quadMesh) BloodVisualResources.DestroyOwned(quadMesh);
            lensMaterial = null;
            quadMesh = null;
        }

        private void OnDestroy()
        {
            if (context != null && context.DeathLens == this) context.DeathLens = null;
            DisposeResources();
        }
    }
}
