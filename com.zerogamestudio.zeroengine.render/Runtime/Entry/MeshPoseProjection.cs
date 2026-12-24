using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Projects a live MeshRenderer or SkinnedMeshRenderer pose onto the XY plane as a SpriteRenderer
    /// without mutating Animator state or source materials. Isolates off-screen ortho projection parameters
    /// and global distance fog keywords so lit/fogged shaders capture clean albedo/alpha poses.
    /// </summary>
    public sealed class MeshPoseProjection : IDisposable
    {
        private const int MaxPooledTargets = 12;

        private sealed class PooledTarget
        {
            public int Width, Height;
            public float Ppu;
            public bool GpuCopy;
            public RenderTexture Target;
            public Texture2D Pixels;
            public Sprite Sprite;
        }

        private static readonly List<PooledTarget> targetPool = new(MaxPooledTargets);
        private static bool persistentTargetPoolEnabled = true;
        private static bool allowTargetPoolInEditModeForTests;

        public static bool PersistentTargetPoolEnabled
        {
            get => persistentTargetPoolEnabled;
            set
            {
                if (persistentTargetPoolEnabled == value) return;
                persistentTargetPoolEnabled = value;
                if (!value) ResetTargetPool();
            }
        }

        static MeshPoseProjection() => RegisterCacheEvictionHooks();

        private static void RegisterCacheEvictionHooks()
        {
            Application.lowMemory -= ResetTargetPool;
            Application.lowMemory += ResetTargetPool;
            SceneManager.sceneUnloaded -= HandleSceneUnloaded;
            SceneManager.sceneUnloaded += HandleSceneUnloaded;
        }

        private static void HandleSceneUnloaded(Scene scene) => ResetTargetPool();

        public static void ClearPersistentCache() => ResetTargetPool();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetTargetPoolOnSubsystemRegistration()
        {
            allowTargetPoolInEditModeForTests = false;
            persistentTargetPoolEnabled = true;
            ResetTargetPool();
            RegisterCacheEvictionHooks();
        }

        private static void ResetTargetPool()
        {
            for (int i = targetPool.Count - 1; i >= 0; i--)
            {
                var entry = targetPool[i];
                Release(entry.Sprite);
                Release(entry.Pixels);
                if (entry.Target)
                {
                    entry.Target.Release();
                    Release(entry.Target);
                }
            }
            targetPool.Clear();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditorPoolCleanup()
        {
            RegisterCacheEvictionHooks();
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ResetTargetPool;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ResetTargetPool;
            UnityEditor.EditorApplication.playModeStateChanged -= HandlePlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += HandlePlayModeChanged;
        }

        private static void HandlePlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state is UnityEditor.PlayModeStateChange.ExitingEditMode or UnityEditor.PlayModeStateChange.ExitingPlayMode)
                ResetTargetPool();
        }
#endif

        private readonly Renderer source;
        private readonly CommandBuffer commands = new() { name = "ZeroEngine mesh pose projection" };
        private readonly MaterialPropertyBlock properties = new();
        private readonly MaterialPropertyBlock materialProperties = new();
        private readonly List<Vector3> boundsPositions = new();
        private readonly Mesh baked;

        private static readonly int ProjectionParamsId = Shader.PropertyToID("_ProjectionParams");
        private static readonly int OrthoParamsId = Shader.PropertyToID("unity_OrthoParams");
        private static readonly GlobalKeyword FogLinearKeyword = GlobalKeyword.Create("FOG_LINEAR");
        private static readonly GlobalKeyword FogExpKeyword = GlobalKeyword.Create("FOG_EXP");
        private static readonly GlobalKeyword FogExp2Keyword = GlobalKeyword.Create("FOG_EXP2");

        private readonly Material coverageMaterial;
        private readonly bool preferGpuCopy;
        private bool gpuCopy;
        private readonly MaterialPropertyBlock coverageProperties = new();
        private RenderTexture coverageTarget;
        private Texture2D coveragePixels;
        private RenderTexture target;
        private Texture2D pixels;
        private Sprite sprite;
        private bool disposed;

        public SpriteRenderer Renderer { get; }
        public int Revision { get; private set; }
        public Bounds WorldBounds { get; private set; }
        public bool UsesGpuCopy => gpuCopy;

        /// <summary>
        /// Computes a negative world-Z offset placing a foreground overlay strictly in front of the captured mesh's closest vertex.
        /// </summary>
        public float ComputeForegroundDepthOffset(float padding = 0.02f) =>
            -(WorldBounds.extents.z + Mathf.Max(0.005f, padding));

        public MeshPoseProjection(Renderer source, Material presentationMaterial, Material coverageMaterial = null)
        {
            if (source is not MeshRenderer && source is not SkinnedMeshRenderer)
                throw new ArgumentException("A MeshRenderer or SkinnedMeshRenderer source is required.", nameof(source));
            this.source = source;
            this.coverageMaterial = coverageMaterial;
            preferGpuCopy = !coverageMaterial && presentationMaterial &&
                presentationMaterial.HasProperty(EntryPresentationShaderIds.GpuProjection) &&
                presentationMaterial.GetFloat(EntryPresentationShaderIds.GpuProjection) > 0.5f &&
                (SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0;

            var host = new GameObject("ZeroEngine mesh pose projection") { hideFlags = HideFlags.HideAndDontSave };
            Renderer = host.AddComponent<SpriteRenderer>();
            Renderer.forceRenderingOff = true;
            Renderer.sharedMaterial = presentationMaterial;
            if (source is SkinnedMeshRenderer)
                baked = new Mesh { name = "ZeroEngine skin pose", hideFlags = HideFlags.HideAndDontSave };
        }

        public bool Capture() => Capture(useMeshBoundsDirectly: false, requireGpuCopy: false);

        public bool Capture(bool useMeshBoundsDirectly, bool requireGpuCopy = false)
        {
            if (disposed || !source || !source.enabled || !source.gameObject.activeInHierarchy) return false;
            Mesh mesh;
            if (source is SkinnedMeshRenderer skinned)
            {
                if (requireGpuCopy || !skinned.sharedMesh) return false;
                skinned.BakeMesh(baked);
                mesh = baked;
            }
            else
            {
                mesh = source.GetComponent<MeshFilter>()?.sharedMesh;
            }
            if (!mesh || mesh.vertexCount == 0) return false;

            var model = source.transform.localToWorldMatrix;
            var bounds = !useMeshBoundsDirectly && mesh.isReadable ? CalculateWorldBounds(mesh, model) : TransformBounds(mesh.bounds, model);
            if (bounds.size.x < 0.0001f || bounds.size.y < 0.0001f) return false;

            float ppu = Mathf.Min(48f, 192f / Mathf.Max(bounds.size.x, bounds.size.y));
            int width = Mathf.Clamp(Mathf.CeilToInt(bounds.size.x * ppu) + 2, 4, 194);
            int height = Mathf.Clamp(Mathf.CeilToInt(bounds.size.y * ppu) + 2, 4, 194);
            EnsureTarget(width, height, ppu);
            if (requireGpuCopy && !gpuCopy) return false;

            float distance = Mathf.Max(10f, bounds.size.z + 2f);
            float halfW = width / ppu * 0.5f;
            float halfH = height / ppu * 0.5f;
            float far = distance * 2f;
            var view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) *
                Matrix4x4.TRS(bounds.center + Vector3.back * distance, Quaternion.identity, Vector3.one).inverse;
            var projection = Matrix4x4.Ortho(-halfW, halfW, -halfH, halfH, 0.01f, far);

            var previousProjectionParams = Shader.GetGlobalVector(ProjectionParamsId);
            var previousOrthoParams = Shader.GetGlobalVector(OrthoParamsId);
            bool hadFogLinear = Shader.IsKeywordEnabled(FogLinearKeyword);
            bool hadFogExp = Shader.IsKeywordEnabled(FogExpKeyword);
            bool hadFogExp2 = Shader.IsKeywordEnabled(FogExp2Keyword);

            commands.Clear();
            commands.SetRenderTarget(target);
            commands.ClearRenderTarget(true, true, Color.clear);
            commands.SetViewProjectionMatrices(view, GL.GetGPUProjectionMatrix(projection, false));
            commands.SetViewport(new Rect(0f, 0f, width, height));
            // Off-screen pose capture uses its own ortho frustum and must not inherit stale camera
            // projection parameters or scene distance fog keywords.
            commands.SetGlobalVector(ProjectionParamsId, new Vector4(1f, 0.01f, far, 1f / far));
            commands.SetGlobalVector(OrthoParamsId, new Vector4(halfW, halfH, 0f, 1f));
            if (hadFogLinear) commands.DisableKeyword(FogLinearKeyword);
            if (hadFogExp) commands.DisableKeyword(FogExpKeyword);
            if (hadFogExp2) commands.DisableKeyword(FogExp2Keyword);

            var materials = source.sharedMaterials;
            bool drewBody = false;
            source.GetPropertyBlock(properties);
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                int matIndex = Mathf.Min(i, materials.Length - 1);
                var material = materials.Length > 0 ? materials[matIndex] : null;
                if (!material) continue;
                materialProperties.Clear();
                source.GetPropertyBlock(materialProperties, matIndex);
                if (materialProperties.isEmpty)
                    source.GetPropertyBlock(materialProperties);
                materialProperties.SetVector(EntryPresentationShaderIds.EntryGridState, Vector4.zero);
                commands.DrawMesh(mesh, model, material, i, 0, materialProperties);
                drewBody = true;
            }

            if (coverageMaterial)
            {
                commands.SetRenderTarget(coverageTarget);
                commands.ClearRenderTarget(true, true, Color.clear);
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    if (materials.Length == 0) continue;
                    var material = materials[Mathf.Min(i, materials.Length - 1)];
                    if (!material) continue;
                    materialProperties.Clear();
                    source.GetPropertyBlock(materialProperties, Mathf.Min(i, materials.Length - 1));
                    var block = materialProperties.isEmpty ? properties : materialProperties;
                    string property = material.HasProperty("_MainTex") ? "_MainTex" : "_BaseMap";
                    var texture = block.GetTexture(property);
                    if (!texture && material.HasProperty(property)) texture = material.GetTexture(property);
                    if (!texture) continue;
                    coverageProperties.Clear();
                    coverageProperties.SetTexture("_MainTex", texture);
                    var scale = material.GetTextureScale(property);
                    var offset = material.GetTextureOffset(property);
                    string stName = property + "_ST";
                    coverageProperties.SetVector("_CaptureST",
                        block.HasProperty(stName) ? block.GetVector(stName) : new Vector4(scale.x, scale.y, offset.x, offset.y));
                    commands.DrawMesh(mesh, model, coverageMaterial, i, 0, coverageProperties);
                }
            }

            if (!drewBody) return false;

            commands.SetGlobalVector(ProjectionParamsId, previousProjectionParams);
            commands.SetGlobalVector(OrthoParamsId, previousOrthoParams);
            if (hadFogLinear) commands.EnableKeyword(FogLinearKeyword);
            if (hadFogExp) commands.EnableKeyword(FogExpKeyword);
            if (hadFogExp2) commands.EnableKeyword(FogExp2Keyword);

            if (gpuCopy)
            {
                commands.CopyTexture(target, pixels);
                Graphics.ExecuteCommandBuffer(commands);
            }
            else if (!ReadProjection(width, height))
            {
                return false;
            }

            WorldBounds = bounds;
            Renderer.transform.SetPositionAndRotation(bounds.center, Quaternion.identity);
            Renderer.transform.localScale = Vector3.one;
            Renderer.sortingLayerID = source.sortingLayerID;
            Renderer.sortingOrder = source.sortingOrder;
            Renderer.gameObject.layer = source.gameObject.layer;
            Renderer.color = Color.white;
            Renderer.enabled = true;
            Revision++;
            return true;
        }

        private bool ReadProjection(int width, int height)
        {
            var previous = RenderTexture.active;
            try
            {
                Graphics.ExecuteCommandBuffer(commands);
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
                if (coverageMaterial)
                {
                    RenderTexture.active = coverageTarget;
                    coveragePixels.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
                    if (UseTargetPool && pixels.format == TextureFormat.RGBA32 && coveragePixels.format == TextureFormat.RGBA32)
                    {
                        var rawColor = pixels.GetRawTextureData<Color32>();
                        var rawMask = coveragePixels.GetRawTextureData<Color32>();
                        int count = Math.Min(rawColor.Length, rawMask.Length);
                        for (int i = 0; i < count; i++)
                        {
                            var c = rawColor[i];
                            c.a = (byte)(c.a * rawMask[i].r / 255);
                            rawColor[i] = c;
                        }
                    }
                    else
                    {
                        var color = pixels.GetPixels32();
                        var mask = coveragePixels.GetPixels32();
                        for (int i = 0; i < color.Length; i++) color[i].a = (byte)(color[i].a * mask[i].r / 255);
                        pixels.SetPixels32(color);
                    }
                }
                pixels.Apply(false, false);
            }
            finally
            {
                RenderTexture.active = previous;
            }

            foreach (var color in pixels.GetRawTextureData<Color32>())
                if (color.a >= 38) return true;
            return false;
        }

        private Bounds CalculateWorldBounds(Mesh mesh, Matrix4x4 model)
        {
            boundsPositions.Clear();
            mesh.GetVertices(boundsPositions);
            if (boundsPositions.Count == 0) return TransformBounds(mesh.bounds, model);
            Vector3 first = model.MultiplyPoint3x4(boundsPositions[0]);
            Vector3 min = first;
            Vector3 max = first;
            for (int i = 1; i < boundsPositions.Count; i++)
            {
                Vector3 p = model.MultiplyPoint3x4(boundsPositions[i]);
                if (p.x < min.x) min.x = p.x; else if (p.x > max.x) max.x = p.x;
                if (p.y < min.y) min.y = p.y; else if (p.y > max.y) max.y = p.y;
                if (p.z < min.z) min.z = p.z; else if (p.z > max.z) max.z = p.z;
            }
            var result = new Bounds();
            result.SetMinMax(min, max);
            return result;
        }

        private static bool UseTargetPool =>
            (Application.isPlaying || allowTargetPoolInEditModeForTests) && persistentTargetPoolEnabled;

        private static Bounds TransformBounds(Bounds bounds, Matrix4x4 model)
        {
            var x = model.MultiplyVector(Vector3.right * bounds.extents.x);
            var y = model.MultiplyVector(Vector3.up * bounds.extents.y);
            var z = model.MultiplyVector(Vector3.forward * bounds.extents.z);
            var size = new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 2f;
            return new Bounds(model.MultiplyPoint3x4(bounds.center), size);
        }

        private void EnsureTarget(int width, int height, float ppu)
        {
            if (target && target.width == width && target.height == height && sprite && Mathf.Approximately(sprite.pixelsPerUnit, ppu))
                return;
            ReleaseTarget();
            if (!coverageMaterial && UseTargetPool)
            {
                for (int i = targetPool.Count - 1; i >= 0; i--)
                {
                    var pooled = targetPool[i];
                    if (pooled.Width != width || pooled.Height != height ||
                        !Mathf.Approximately(pooled.Ppu, ppu) || pooled.GpuCopy != preferGpuCopy)
                        continue;
                    targetPool.RemoveAt(i);
                    if (pooled.Target && pooled.Pixels && pooled.Sprite)
                    {
                        target = pooled.Target;
                        if (!target.IsCreated()) target.Create();
                        pixels = pooled.Pixels;
                        sprite = pooled.Sprite;
                        gpuCopy = pooled.GpuCopy;
                        Renderer.sprite = sprite;
                        return;
                    }
                    Release(pooled.Sprite);
                    Release(pooled.Pixels);
                    if (pooled.Target) { pooled.Target.Release(); Release(pooled.Target); }
                }
            }

            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name = "ZeroEngine mesh pose target",
                hideFlags = HideFlags.HideAndDontSave
            };
            target.Create();

            if (coverageMaterial)
            {
                coverageTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    name = "ZeroEngine mesh pose coverage",
                    hideFlags = HideFlags.HideAndDontSave
                };
                coverageTarget.Create();
                coveragePixels = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            if (preferGpuCopy)
            {
                pixels = new Texture2D(width, height, target.graphicsFormat, TextureCreationFlags.None);
                gpuCopy = pixels.graphicsFormat == target.graphicsFormat;
                if (!gpuCopy)
                {
                    Release(pixels);
                    pixels = null;
                }
            }

            if (!pixels) pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
            pixels.name = "ZeroEngine mesh pose pixels";
            pixels.hideFlags = HideFlags.HideAndDontSave;
            pixels.filterMode = FilterMode.Point;
            sprite = Sprite.Create(pixels, new Rect(0f, 0f, width, height), Vector2.one * 0.5f, ppu, 0, SpriteMeshType.FullRect);
            if (gpuCopy) pixels.Apply(false, true);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            Renderer.sprite = sprite;
        }

        private void ReleaseTarget()
        {
            if (Renderer) Renderer.sprite = null;
            if (!coverageMaterial && UseTargetPool && target && pixels && sprite && targetPool.Count < MaxPooledTargets)
            {
                targetPool.Add(new PooledTarget
                {
                    Width = target.width,
                    Height = target.height,
                    Ppu = sprite.pixelsPerUnit,
                    GpuCopy = gpuCopy,
                    Target = target,
                    Pixels = pixels,
                    Sprite = sprite
                });
                sprite = null;
                pixels = null;
                target = null;
                gpuCopy = false;
                return;
            }

            Release(sprite);
            Release(pixels);
            if (target) { target.Release(); Release(target); }
            if (coverageTarget) { coverageTarget.Release(); Release(coverageTarget); }
            Release(coveragePixels);
            coverageTarget = null;
            coveragePixels = null;
            sprite = null;
            pixels = null;
            target = null;
            gpuCopy = false;
        }

        private static void Release(UnityEngine.Object value)
        {
            if (!value) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(value);
            else UnityEngine.Object.DestroyImmediate(value);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ReleaseTarget();
            commands.Dispose();
            Release(baked);
            if (Renderer) Release(Renderer.gameObject);
        }
    }
}
