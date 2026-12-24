using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Drives pure-GPU pixel-grid entry reconstruction on any Renderer whose sharedMaterials expose the
    /// portable _EntryGrid* ShaderGraph/HLSL contract. Uses a render-window MaterialPropertyBlock overlay
    /// (beginContextRendering -> endContextRendering) so Outline, HitFlash, and Spine per-submesh blocks
    /// are never clobbered and SRP Batcher compatibility restores immediately after rendering.
    /// </summary>
    public sealed class EntryGridBodyDriver : IDisposable
    {
        private const float ReferencePixelsPerUnit = 72f;
        private const float ArtPixelsPerUnit = 48f;
        private const float BorderScreenPixels = 1.2f;

        private static readonly List<EntryGridBodyDriver> activeDrivers = new(16);
        private static bool hooksRegistered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            CleanupAllHooks();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditorCleanup()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= CleanupAllHooks;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += CleanupAllHooks;
            UnityEditor.EditorApplication.playModeStateChanged -= HandlePlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += HandlePlayModeChanged;
        }

        private static void HandlePlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state is UnityEditor.PlayModeStateChange.ExitingEditMode or UnityEditor.PlayModeStateChange.ExitingPlayMode)
                CleanupAllHooks();
        }
#endif

        private static void CleanupAllHooks()
        {
            for (int i = activeDrivers.Count - 1; i >= 0; i--)
                activeDrivers[i]?.RestoreFromRenderWindow();
            activeDrivers.Clear();
            UnregisterRenderHooks();
        }

        private static void RegisterRenderHooksIfNeeded()
        {
            if (hooksRegistered) return;
            RenderPipelineManager.beginContextRendering += HandleBeginContextRendering;
            RenderPipelineManager.endContextRendering += HandleEndContextRendering;
            hooksRegistered = true;
        }

        private static void UnregisterRenderHooks()
        {
            if (!hooksRegistered) return;
            RenderPipelineManager.beginContextRendering -= HandleBeginContextRendering;
            RenderPipelineManager.endContextRendering -= HandleEndContextRendering;
            hooksRegistered = false;
        }

        private static void HandleBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            for (int i = activeDrivers.Count - 1; i >= 0; i--)
            {
                var driver = activeDrivers[i];
                if (driver == null || driver.disposed || !driver.renderer)
                {
                    if (driver != null) driver.RestoreFromRenderWindow();
                    activeDrivers.RemoveAt(i);
                    continue;
                }
                driver.ApplyToRenderWindow();
            }
            if (activeDrivers.Count == 0) UnregisterRenderHooks();
        }

        private static void HandleEndContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            for (int i = activeDrivers.Count - 1; i >= 0; i--)
                activeDrivers[i]?.RestoreFromRenderWindow();
        }

        private readonly Renderer renderer;
        private readonly SpriteRenderer spriteRenderer;
        private readonly Material styleMaterial;
        private readonly MaterialPropertyBlock baseSnapshot = new();
        private readonly MaterialPropertyBlock baseWorking = new();
        private readonly List<MaterialPropertyBlock> slotSnapshots = new();
        private readonly List<MaterialPropertyBlock> slotWorkings = new();
        private readonly List<int> modifiedSlots = new();
        private readonly List<Material> sharedMaterialsBuffer = new();

        private bool geometryLocked;
        private float cellWorldSize = 4f / ArtPixelsPerUnit;
        private int gridCols = 1;
        private int gridRows = 1;
        private float frozenWidth;
        private float frozenHeight;
        private float offsetFromRootX;
        private float bottomOffsetFromRootY;
        private float centerOffsetFromRootZ;
        private float frozenExtentsZ;
        private float screenPixelsPerUnit = ReferencePixelsPerUnit;

        private Vector4 currentState;
        private Vector4 currentBounds;
        private Vector4 currentTiming;
        private Vector4 currentPrimaryColor;
        private Vector4 currentHotColor;
        private float currentProgress;
        private float currentFacingSign = 1f;
        private Vector2 currentOriginWorld;
        private Bounds currentBodyBoundsWorld;
        private bool windowApplied;
        private bool baseWindowApplied;
        private bool baseWasEmpty;
        private bool disposed;

        public Renderer Renderer => renderer;
        public Material StyleMaterial => styleMaterial;
        public bool HasLockedGeometry => geometryLocked;
        public float CellWorldSize => cellWorldSize;
        public int GridCols => gridCols;
        public int GridRows => gridRows;
        public float FacingSign => currentFacingSign;
        public Vector2 OriginWorld => currentOriginWorld;
        public Bounds BodyBoundsWorld => currentBodyBoundsWorld;
        public Vector4 CurrentState => currentState;
        public Vector4 CurrentBounds => currentBounds;
        public Vector4 CurrentTiming => currentTiming;
        public Vector4 CurrentPrimaryColor => currentPrimaryColor;
        public Vector4 CurrentHotColor => currentHotColor;
        public float SettleAt { get; }
        public float ShardCutoff => currentTiming.y;
        public bool IsSettled => disposed || currentProgress >= SettleAt;
        public bool IsWindowApplied => windowApplied;

        public static EntryGridBodyDriver TryCreate(Renderer renderer, Material styleMaterial)
        {
            if (!renderer || !styleMaterial || !EntryPresentationShaderIds.SupportsGpuEntryGrid(renderer))
                return null;
            return new EntryGridBodyDriver(renderer, styleMaterial);
        }

        private EntryGridBodyDriver(Renderer renderer, Material styleMaterial)
        {
            this.renderer = renderer;
            spriteRenderer = renderer as SpriteRenderer;
            this.styleMaterial = styleMaterial;
            currentTiming = EntryPresentationShaderIds.ReadGpuGridTiming(styleMaterial);
            SettleAt = Mathf.Clamp(Mathf.Max(currentTiming.y + currentTiming.z + currentTiming.w,
                EntryPresentationShaderIds.DefaultGpuGridSettleAt), 0.2f, 0.99f);
            TryLockGeometry();
            activeDrivers.Add(this);
            RegisterRenderHooksIfNeeded();
        }

        /// <summary>
        /// Locks cell size and grid origin offset from the first valid pose bounds.
        /// Safe to call again if bounds were empty on frame 0 (e.g., before Spine mesh init).
        /// </summary>
        public bool TryLockGeometry(Bounds? overrideWorldBounds = null)
        {
            if (disposed || !renderer) return false;
            Bounds bounds;
            if (overrideWorldBounds.HasValue)
            {
                bounds = overrideWorldBounds.Value;
            }
            else if (!TryReadTightWorldBounds(renderer, out bounds))
            {
                return false;
            }

            if (bounds.size.x < 0.0001f || bounds.size.y < 0.0001f)
                return false;

            float height = bounds.size.y;
            float width = bounds.size.x;
            int artPixels = Mathf.Clamp(Mathf.FloorToInt(ArtPixelsPerUnit * height / 20f + 0.5f), 4, 6);
            cellWorldSize = artPixels / ArtPixelsPerUnit;
            gridCols = Mathf.Max(1, Mathf.CeilToInt(width / cellWorldSize));
            gridRows = Mathf.Max(1, Mathf.CeilToInt(height / cellWorldSize));
            frozenWidth = width;
            frozenHeight = height;
            frozenExtentsZ = bounds.extents.z;

            float sigma = ReadFacingSign();
            Vector3 rootPos = renderer.transform.position;
            offsetFromRootX = (bounds.center.x - rootPos.x) * sigma;
            bottomOffsetFromRootY = bounds.min.y - rootPos.y;
            centerOffsetFromRootZ = bounds.center.z - rootPos.z;
            screenPixelsPerUnit = ResolveScreenPixelsPerUnit(bounds.center);
            geometryLocked = true;
            RecomputeFrameVectors(currentProgress, default);
            return true;
        }

        public void Update(float progress, VisualPalette palette = default)
        {
            if (disposed || !renderer) return;
            currentProgress = Mathf.Clamp01(progress);
            if (!geometryLocked) TryLockGeometry();
            if (!geometryLocked) return;
            RecomputeFrameVectors(currentProgress, palette);
        }

        private void RecomputeFrameVectors(float progress, VisualPalette palette)
        {
            float sigma = ReadFacingSign();
            currentFacingSign = sigma;
            Vector3 rootPos = renderer.transform.position;
            float centerX = rootPos.x + offsetFromRootX * sigma;
            float bottomY = rootPos.y + bottomOffsetFromRootY;
            float centerZ = rootPos.z + centerOffsetFromRootZ;

            currentOriginWorld = new Vector2(centerX - sigma * gridCols * cellWorldSize * 0.5f, bottomY);
            currentBodyBoundsWorld = new Bounds(
                new Vector3(centerX, bottomY + frozenHeight * 0.5f, centerZ),
                new Vector3(frozenWidth, frozenHeight, frozenExtentsZ * 2f));

            float invCell = 1f / Mathf.Max(0.0001f, cellWorldSize);
            float borderInCells = BorderScreenPixels / Mathf.Max(1f, screenPixelsPerUnit * cellWorldSize);
            currentState = new Vector4(1f, progress, sigma * invCell, borderInCells);
            currentBounds = new Vector4(currentOriginWorld.x, currentOriginWorld.y, gridCols, gridRows);
            EntryPresentationShaderIds.ReadGpuGridColors(styleMaterial, palette, out currentPrimaryColor, out currentHotColor);
        }

        private float ReadFacingSign()
        {
            float sign = renderer.transform.lossyScale.x < 0f ? -1f : 1f;
            if (spriteRenderer && spriteRenderer.flipX) sign = -sign;
            return sign;
        }

        /// <summary>
        /// Applies the 5 _EntryGrid* vectors non-destructively to the renderer's active MPB layer(s)
        /// for the duration of a single URP render submission.
        /// </summary>
        public void ApplyToRenderWindow()
        {
            if (disposed || !renderer || !geometryLocked || IsSettled || !renderer.enabled ||
                !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff)
                return;
            if (windowApplied) RestoreFromRenderWindow();

            sharedMaterialsBuffer.Clear();
            renderer.GetSharedMaterials(sharedMaterialsBuffer);
            int slotCount = sharedMaterialsBuffer.Count;
            if (slotCount == 0) return;

            baseWasEmpty = !renderer.HasPropertyBlock();
            baseSnapshot.Clear();
            if (!baseWasEmpty)
                renderer.GetPropertyBlock(baseSnapshot);
            modifiedSlots.Clear();
            bool anyEmptySlot = false;

            EnsureSlotBuffers(slotCount);
            for (int i = 0; i < slotCount; i++)
            {
                var snap = slotSnapshots[i];
                snap.Clear();
                renderer.GetPropertyBlock(snap, i);
                if (snap.isEmpty)
                {
                    anyEmptySlot = true;
                    continue;
                }
                var work = slotWorkings[i];
                work.Clear();
                renderer.GetPropertyBlock(work, i);
                WriteGridProperties(work);
                renderer.SetPropertyBlock(work, i);
                modifiedSlots.Add(i);
            }

            if (anyEmptySlot)
            {
                baseWorking.Clear();
                renderer.GetPropertyBlock(baseWorking);
                WriteGridProperties(baseWorking);
                renderer.SetPropertyBlock(baseWorking);
                baseWindowApplied = true;
            }
            else
            {
                baseWindowApplied = false;
            }

            windowApplied = true;
        }

        /// <summary>
        /// Restores the exact pre-render MaterialPropertyBlock state (using SetPropertyBlock(null) when originally empty).
        /// </summary>
        public void RestoreFromRenderWindow()
        {
            if (!windowApplied) return;
            windowApplied = false;
            if (renderer)
            {
                for (int i = 0; i < modifiedSlots.Count; i++)
                {
                    int slot = modifiedSlots[i];
                    renderer.SetPropertyBlock(slotSnapshots[slot], slot);
                }
                if (baseWindowApplied)
                    renderer.SetPropertyBlock(baseWasEmpty ? null : baseSnapshot);
            }
            modifiedSlots.Clear();
            baseWindowApplied = false;
        }

        private void WriteGridProperties(MaterialPropertyBlock block)
        {
            block.SetVector(EntryPresentationShaderIds.EntryGridState, currentState);
            block.SetVector(EntryPresentationShaderIds.EntryGridBounds, currentBounds);
            block.SetVector(EntryPresentationShaderIds.EntryGridTiming, currentTiming);
            block.SetVector(EntryPresentationShaderIds.EntryGridPrimaryColor, currentPrimaryColor);
            block.SetVector(EntryPresentationShaderIds.EntryGridHotColor, currentHotColor);
        }

        private void EnsureSlotBuffers(int count)
        {
            while (slotSnapshots.Count < count)
            {
                slotSnapshots.Add(new MaterialPropertyBlock());
                slotWorkings.Add(new MaterialPropertyBlock());
            }
        }

        /// <summary>
        /// Checks whether the renderer currently carries finite, non-degenerate geometry suitable for pure-GPU locking.
        /// </summary>
        public static bool HasValidCurrentGeometry(Renderer target) =>
            TryReadTightWorldBounds(target, out var bounds) && IsFinitePositiveBounds(bounds);

        private static bool IsFinitePositiveBounds(Bounds bounds) =>
            float.IsFinite(bounds.center.x) && float.IsFinite(bounds.center.y) && float.IsFinite(bounds.center.z) &&
            float.IsFinite(bounds.size.x) && float.IsFinite(bounds.size.y) && float.IsFinite(bounds.size.z) &&
            bounds.size.x >= 0.0001f && bounds.size.y >= 0.0001f;

        private static bool TryReadTightWorldBounds(Renderer target, out Bounds worldBounds)
        {
            if (!target)
            {
                worldBounds = default;
                return false;
            }
            if (target is SpriteRenderer sr)
            {
                var sprite = sr.sprite;
                if (!sprite)
                {
                    worldBounds = default;
                    return false;
                }
                Bounds local = sprite.bounds;
                if (sr.flipX) local.center = new Vector3(-local.center.x, local.center.y, local.center.z);
                if (sr.flipY) local.center = new Vector3(local.center.x, -local.center.y, local.center.z);
                worldBounds = TransformBounds(local, target.transform.localToWorldMatrix);
                return IsFinitePositiveBounds(worldBounds);
            }

            if (target is MeshRenderer)
            {
                if (!target.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh ||
                    filter.sharedMesh.vertexCount <= 0)
                {
                    worldBounds = default;
                    return false;
                }
                Bounds local = filter.sharedMesh.bounds;
                if (!IsFinitePositiveBounds(local))
                {
                    worldBounds = default;
                    return false;
                }
                worldBounds = TransformBounds(local, target.transform.localToWorldMatrix);
                return IsFinitePositiveBounds(worldBounds);
            }

            if (target is SkinnedMeshRenderer smr)
            {
                if (!smr.sharedMesh || smr.sharedMesh.vertexCount <= 0)
                {
                    worldBounds = default;
                    return false;
                }
                worldBounds = smr.bounds;
                return IsFinitePositiveBounds(worldBounds);
            }

            worldBounds = target.bounds;
            return IsFinitePositiveBounds(worldBounds);
        }

        private static Bounds TransformBounds(Bounds local, Matrix4x4 model)
        {
            var x = model.MultiplyVector(Vector3.right * local.extents.x);
            var y = model.MultiplyVector(Vector3.up * local.extents.y);
            var z = model.MultiplyVector(Vector3.forward * local.extents.z);
            var size = new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 2f;
            return new Bounds(model.MultiplyPoint3x4(local.center), size);
        }

        private static float ResolveScreenPixelsPerUnit(Vector3 worldCenter)
        {
            Camera cam = Camera.main;
            if (!cam || !cam.isActiveAndEnabled || cam.pixelHeight <= 0)
                return ReferencePixelsPerUnit;

            float rho;
            if (cam.orthographic)
            {
                rho = cam.pixelHeight / Mathf.Max(0.01f, cam.orthographicSize * 2f);
            }
            else
            {
                float dist = Mathf.Max(0.1f, Mathf.Abs(Vector3.Dot(worldCenter - cam.transform.position, cam.transform.forward)));
                float frustumHeight = 2f * dist * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                rho = cam.pixelHeight / Mathf.Max(0.01f, frustumHeight);
            }
            return float.IsFinite(rho) ? Mathf.Clamp(rho, 24f, 240f) : ReferencePixelsPerUnit;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            RestoreFromRenderWindow();
            activeDrivers.Remove(this);
            if (activeDrivers.Count == 0) UnregisterRenderHooks();
        }
    }
}
