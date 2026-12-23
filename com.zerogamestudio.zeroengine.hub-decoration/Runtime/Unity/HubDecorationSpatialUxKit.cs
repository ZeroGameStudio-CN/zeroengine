using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Pluggable 2D/2.5D/3D camera framing controller for hub decoration edit mode.
    /// Allows games using Cinemachine or custom camera rigs to smoothly pan/zoom to selected slots
    /// and overview framing, then restore the exact gameplay camera cleanly on exit.
    /// </summary>
    public interface IHubDecorationCameraController : IDisposable
    {
        void OnEnterEditMode(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor);
        void FocusSlot(IHubRoomBinding roomBinding, HubEditorSlotSummary slot);
        void FocusOverview(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor);
        void Tick(float unscaledDeltaTime);
        void OnExitEditMode();
    }

    /// <summary>
    /// Generic main-camera framing controller for standalone 2D orthographic or 3D perspective games
    /// that do not use an external Cinemachine rig. Smoothly pans and slightly widens the frame while
    /// decorating, and restores the exact saved transform and lens size on exit.
    /// </summary>
    public sealed class DefaultHubDecorationCameraController : IHubDecorationCameraController
    {
        private readonly Camera _explicitCamera;
        private readonly float _overviewZoomMultiplier;
        private readonly float _bottomDockVerticalBias;

        private Camera _camera;
        private bool _active;
        private Vector3 _savedPos;
        private float _savedOrthoSize;
        private float _savedFov;
        private Vector3 _targetPos;
        private float _targetZoomFactor = 1f;

        public DefaultHubDecorationCameraController(
            Camera camera = null,
            float overviewZoomMultiplier = 1.15f,
            float bottomDockVerticalBias = -0.65f)
        {
            _explicitCamera = camera;
            _overviewZoomMultiplier = Mathf.Clamp(overviewZoomMultiplier, 1f, 1.6f);
            _bottomDockVerticalBias = bottomDockVerticalBias;
        }

        public void OnEnterEditMode(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor)
        {
            _camera = _explicitCamera != null ? _explicitCamera : Camera.main;
            if (_camera == null)
                return;

            if (!_active)
            {
                _savedPos = _camera.transform.position;
                _savedOrthoSize = _camera.orthographicSize;
                _savedFov = _camera.fieldOfView;
                _active = true;
            }

            _targetPos = _savedPos;
            _targetZoomFactor = 1.08f;
        }

        public void FocusSlot(IHubRoomBinding roomBinding, HubEditorSlotSummary slot)
        {
            if (!_active || _camera == null || roomBinding == null)
                return;

            if (!roomBinding.TryResolveTargetAnchor(HubPlacementKind.Slot, slot.SlotId, out Transform parent, out Vector3 offset) || parent == null)
                return;

            Vector3 world = parent.TransformPoint(offset);
            _targetPos = new Vector3(world.x, world.y + _bottomDockVerticalBias, _savedPos.z);
            _targetZoomFactor = 1.06f;
        }

        public void FocusOverview(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor)
        {
            if (!_active || _camera == null || roomBinding == null || roomDescriptor == null || roomDescriptor.Slots.Count == 0)
                return;

            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int i = 0; i < roomDescriptor.Slots.Count; i++)
            {
                if (roomBinding.TryResolveTargetAnchor(HubPlacementKind.Slot, roomDescriptor.Slots[i].SlotId, out Transform p, out Vector3 off) && p != null)
                {
                    sum += p.TransformPoint(off);
                    count++;
                }
            }

            if (count > 0)
            {
                Vector3 avg = sum / count;
                _targetPos = new Vector3(avg.x, avg.y + _bottomDockVerticalBias, _savedPos.z);
            }
            _targetZoomFactor = _overviewZoomMultiplier;
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (!_active || _camera == null)
                return;

            float t = 1f - Mathf.Exp(-7.5f * Mathf.Min(unscaledDeltaTime, 0.05f));
            _camera.transform.position = Vector3.Lerp(_camera.transform.position, _targetPos, t);
            if (_camera.orthographic)
                _camera.orthographicSize = Mathf.Lerp(_camera.orthographicSize, _savedOrthoSize * _targetZoomFactor, t);
            else
                _camera.fieldOfView = Mathf.Lerp(_camera.fieldOfView, Mathf.Clamp(_savedFov * _targetZoomFactor, 15f, 85f), t);
        }

        public void OnExitEditMode()
        {
            if (!_active)
                return;

            if (_camera != null)
            {
                _camera.transform.position = _savedPos;
                if (_camera.orthographic) _camera.orthographicSize = _savedOrthoSize;
                else _camera.fieldOfView = _savedFov;
            }
            _active = false;
            _camera = null;
        }

        public void Dispose() => OnExitEditMode();
    }

    /// <summary>
    /// Live translucent world-space preview controller shown when hovering catalog cards or dragging placements.
    /// Supports both Slot anchors and free/grid Zone poses across 2D, 2.5D, and 3D games.
    /// </summary>
    public interface IHubDecorationGhostPreview : IDisposable
    {
        void ShowGhost(IHubRoomBinding roomBinding, HubEditorSlotSummary slot, string decorationId, bool isValid);
        void ShowGhostAtPose(
            IHubRoomBinding roomBinding,
            HubPlacementKind kind,
            string targetId,
            HubLocalPose localPose,
            HubZoneOrientation orientation,
            string decorationId,
            bool isValid);
        void Hide();
        void Tick(float unscaledDeltaTime);
    }

    /// <summary>
    /// Universal 2D/2.5D/3D translucent hologram Ghost Preview backed by <see cref="HubDecorationCatalogAsset"/>
    /// and <see cref="IHubDecorationAssetLoader"/>. Strips colliders/lights/scripts and guarantees zero leaks.
    /// </summary>
    public sealed class DefaultHubDecorationGhostPreview : IHubDecorationGhostPreview
    {
        private readonly HubDecorationCatalogAsset _catalog;
        private readonly IHubDecorationAssetLoader _loader;
        private readonly Color _validTint;
        private readonly Color _invalidTint;

        private GameObject _pivotGo;
        private IHubDecorationHandle _activeHandle;
        private CancellationTokenSource _loadCts;
        private Material _ghostMaterial;
        private readonly List<SpriteRenderer> _ghostSpriteRenderers = new List<SpriteRenderer>();
        private HubPlacementKind _activeKind;
        private string _activeTargetId = string.Empty;
        private string _activeDecorationId = string.Empty;
        private bool _activeValid = true;
        private float _pulseTime;
        private bool _disposed;

        public bool IsShowing => _pivotGo != null && _pivotGo.activeSelf && _activeHandle?.Instance != null;
        public string ActiveDecorationId => _activeDecorationId;
        public bool ActiveIsValid => _activeValid;

        public DefaultHubDecorationGhostPreview(
            HubDecorationCatalogAsset catalog = null,
            IHubDecorationAssetLoader loader = null,
            Color? validTint = null,
            Color? invalidTint = null)
        {
            _catalog = catalog ?? HubDecorationRuntime.CatalogAsset;
            _loader = loader ?? HubDecorationRuntime.AssetLoader;
            _validTint = validTint ?? new Color(0.18f, 0.92f, 0.72f, 0.54f);
            _invalidTint = invalidTint ?? new Color(0.96f, 0.22f, 0.30f, 0.56f);
        }

        public void ShowGhost(IHubRoomBinding roomBinding, HubEditorSlotSummary slot, string decorationId, bool isValid)
        {
            if (string.IsNullOrWhiteSpace(slot.SlotId))
            {
                Hide();
                return;
            }
            ShowGhostAtPose(roomBinding, HubPlacementKind.Slot, slot.SlotId, HubLocalPose.Identity, HubZoneOrientation.FloorXZ, decorationId, isValid);
        }

        public void ShowGhostAtPose(
            IHubRoomBinding roomBinding,
            HubPlacementKind kind,
            string targetId,
            HubLocalPose localPose,
            HubZoneOrientation orientation,
            string decorationId,
            bool isValid)
        {
            if (_disposed || roomBinding == null || string.IsNullOrWhiteSpace(targetId) || string.IsNullOrWhiteSpace(decorationId))
            {
                Hide();
                return;
            }

            if (!roomBinding.TryResolveTargetAnchor(kind, targetId, out Transform parent, out Vector3 offset) || parent == null)
            {
                Hide();
                return;
            }

            string trimmedId = decorationId.Trim();
            string trimmedTarget = targetId.Trim();
            Vector3 lift = orientation == HubZoneOrientation.WallXY
                ? new Vector3(0f, 0f, -0.05f)
                : (orientation == HubZoneOrientation.WallZY ? new Vector3(0.05f, 0f, 0f) : new Vector3(0f, 0.04f, -0.02f));

            if (_activeKind == kind &&
                string.Equals(_activeTargetId, trimmedTarget, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_activeDecorationId, trimmedId, StringComparison.OrdinalIgnoreCase) &&
                _pivotGo != null && _pivotGo.activeSelf)
            {
                _activeValid = isValid;
                if (_pivotGo.transform.parent != parent)
                    _pivotGo.transform.SetParent(parent, false);
                HubUnityMathExtensions.ApplyLocalPose(_pivotGo.transform, localPose, offset + lift, orientation);
                _pivotGo.transform.localScale *= 1.02f;
                UpdateMaterialTint(1f);
                return;
            }

            ReleaseActiveInstance();

            if (_catalog == null || !_catalog.TryGetDefinition(trimmedId, out HubDecorationDefinitionAsset def) || def == null)
                return;

            EnsureGhostMaterial();
            _activeKind = kind;
            _activeTargetId = trimmedTarget;
            _activeDecorationId = trimmedId;
            _activeValid = isValid;

            _pivotGo = new GameObject($"[HubDecoration] GhostPreview:{trimmedId}")
            {
                hideFlags = HideFlags.DontSave
            };
            _pivotGo.transform.SetParent(parent, false);
            HubUnityMathExtensions.ApplyLocalPose(_pivotGo.transform, localPose, offset + lift, orientation);
            _pivotGo.transform.localScale *= 1.02f;

            _loadCts = new CancellationTokenSource();
            var cts = _loadCts;
            Task<IHubDecorationHandle> task = _loader.MountAsync(def.AssetKey, def.DirectPrefab, _pivotGo.transform, cts.Token);
            if (task.IsCompleted)
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result != null)
                    FinalizeGhost(task.Result, cts);
            }
            else
            {
                _ = AwaitGhostAsync(task, cts);
            }
        }

        private async Task AwaitGhostAsync(Task<IHubDecorationHandle> task, CancellationTokenSource cts)
        {
            IHubDecorationHandle handle = null;
            try { handle = await task; }
            catch { return; }
            FinalizeGhost(handle, cts);
        }

        private void FinalizeGhost(IHubDecorationHandle handle, CancellationTokenSource cts)
        {
            if (handle == null) return;
            if (_disposed || !ReferenceEquals(_loadCts, cts) || cts.IsCancellationRequested || _pivotGo == null)
            {
                handle.Release();
                return;
            }

            _activeHandle = handle;
            if (handle.Instance != null)
            {
                PrepareGhostHierarchy(handle.Instance);
                UpdateMaterialTint(1f);
            }
        }

        private void PrepareGhostHierarchy(GameObject root)
        {
            SetHideFlagsRecursive(root, HideFlags.DontSave);

            // Disable colliders, lights, audio, and runtime behaviors without hard-requiring Physics/Physics2D/Audio modules.
            var allComponents = root.GetComponentsInChildren<Component>(true);
            for (int i = 0; i < allComponents.Length; i++)
            {
                Component c = allComponents[i];
                if (c == null || c is Transform || c is Renderer || c is MeshFilter)
                    continue;
                if (c is Behaviour behaviour)
                {
                    behaviour.enabled = false;
                }
                else
                {
                    var enabledProp = c.GetType().GetProperty("enabled");
                    if (enabledProp != null && enabledProp.CanWrite && enabledProp.PropertyType == typeof(bool))
                        enabledProp.SetValue(c, false);
                }
            }

            _ghostSpriteRenderers.Clear();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                if (r is SpriteRenderer sr)
                {
                    _ghostSpriteRenderers.Add(sr);
                    sr.color = _activeValid ? _validTint : _invalidTint;
                }
                else if (_ghostMaterial != null)
                {
                    var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                    for (int m = 0; m < mats.Length; m++) mats[m] = _ghostMaterial;
                    r.sharedMaterials = mats;
                }
            }
        }

        public void Hide()
        {
            ReleaseActiveInstance();
            _activeTargetId = string.Empty;
            _activeDecorationId = string.Empty;
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (_pivotGo == null || !_pivotGo.activeSelf || _activeHandle?.Instance == null)
                return;

            _pulseTime += Mathf.Min(unscaledDeltaTime, 0.05f) * 4.0f;
            float alphaFactor = Mathf.Lerp(0.72f, 1.0f, 0.5f + 0.5f * Mathf.Sin(_pulseTime));
            UpdateMaterialTint(alphaFactor);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseActiveInstance();
            DestroySafe(_ghostMaterial);
            _ghostMaterial = null;
        }

        private void EnsureGhostMaterial()
        {
            if (_ghostMaterial != null) return;
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (sh != null)
                _ghostMaterial = new Material(sh) { name = "HubDecor_GhostHologram", hideFlags = HideFlags.DontSave };
        }

        private void UpdateMaterialTint(float alphaScale)
        {
            Color tint = _activeValid ? _validTint : _invalidTint;
            tint.a = Mathf.Clamp01(tint.a * alphaScale);
            if (_ghostMaterial != null)
            {
                if (_ghostMaterial.HasProperty("_BaseColor")) _ghostMaterial.SetColor("_BaseColor", tint);
                if (_ghostMaterial.HasProperty("_Color")) _ghostMaterial.SetColor("_Color", tint);
            }
            for (int i = 0; i < _ghostSpriteRenderers.Count; i++)
            {
                var sr = _ghostSpriteRenderers[i];
                if (sr != null)
                    sr.color = tint;
            }
        }

        private void ReleaseActiveInstance()
        {
            _ghostSpriteRenderers.Clear();
            if (_loadCts != null)
            {
                _loadCts.Cancel();
                _loadCts.Dispose();
                _loadCts = null;
            }
            if (_activeHandle != null)
            {
                _activeHandle.Release();
                _activeHandle = null;
            }
            if (_pivotGo != null)
            {
                DestroySafe(_pivotGo);
                _pivotGo = null;
            }
        }

        private static void SetHideFlagsRecursive(GameObject go, HideFlags flags)
        {
            if (go == null) return;
            go.hideFlags = flags;
            Transform t = go.transform;
            for (int i = 0; i < t.childCount; i++)
                SetHideFlagsRecursive(t.GetChild(i).gameObject, flags);
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }

    /// <summary>
    /// Supplies visual preview sprites for bottom-dock decoration cards.
    /// </summary>
    public interface IHubDecorationThumbnailProvider : IDisposable
    {
        Sprite GetThumbnail(string decorationId);
    }

    /// <summary>
    /// Universal thumbnail provider with 3 automatic tiers:
    /// 1) Authored <see cref="HubDecorationDefinitionAsset.PreviewIcon"/>;
    /// 2) Automatic offscreen studio RenderTexture capture of the real 2D/3D prop prefab (GPU present);
    /// 3) Clean procedural architectural silhouette fallback (zero GPU dependency, safe in headless tests).
    /// All generated textures/sprites are tracked and disposed deterministically.
    /// </summary>
    public sealed class DefaultHubDecorationThumbnailProvider : IHubDecorationThumbnailProvider
    {
        private readonly HubDecorationCatalogAsset _catalog;
        private readonly IHubDecorationAssetLoader _loader;
        private readonly bool _enableOffscreenRender;
        private readonly Dictionary<string, Sprite> _cache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private readonly List<UnityEngine.Object> _ownedAssets = new List<UnityEngine.Object>();
        private bool _disposed;

        public int OwnedAssetCount => _ownedAssets.Count;

        public DefaultHubDecorationThumbnailProvider(
            HubDecorationCatalogAsset catalog = null,
            IHubDecorationAssetLoader loader = null,
            bool enableOffscreenRender = true)
        {
            _catalog = catalog ?? HubDecorationRuntime.CatalogAsset;
            _loader = loader ?? HubDecorationRuntime.AssetLoader;
            _enableOffscreenRender = enableOffscreenRender;
        }

        public Sprite GetThumbnail(string decorationId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(decorationId))
                return null;

            string key = decorationId.Trim();
            if (_cache.TryGetValue(key, out Sprite cached) && cached != null)
                return cached;

            HubDecorationDefinitionAsset def = null;
            _catalog?.TryGetDefinition(key, out def);

            // Tier 1: Authored preview Sprite
            if (def != null && def.PreviewIcon != null)
            {
                _cache[key] = def.PreviewIcon;
                return def.PreviewIcon;
            }

            // Tier 2: Automatic offscreen studio RenderTexture snapshot of the real prop (PlayMode with GPU only,
            // preventing EditMode batchmode Camera.Render() from triggering unloaded TMP atlas rebuilds).
            Sprite generated = null;
            if (_enableOffscreenRender && Application.isPlaying && def != null && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                generated = TryCaptureOffscreenThumbnail(def);

            // Tier 3: Clean procedural vector silhouette card fallback
            if (generated == null)
                generated = BuildProceduralIconSprite(key, def);

            _cache[key] = generated;
            return generated;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cache.Clear();
            for (int i = _ownedAssets.Count - 1; i >= 0; i--)
                DestroySafe(_ownedAssets[i]);
            _ownedAssets.Clear();
        }

        private Sprite TryCaptureOffscreenThumbnail(HubDecorationDefinitionAsset def)
        {
            if (_loader == null) return null;

            var stageRoot = new GameObject($"[HubDecorThumbStage] {def.DecorationId}") { hideFlags = HideFlags.DontSave };
            // Far secluded studio coordinates so nothing from the live hub room enters the frustum.
            Vector3 studioOrigin = new Vector3(14000f, -4096f, 14000f);
            stageRoot.transform.position = studioOrigin;

            IHubDecorationHandle handle = null;
            Camera cam = null;
            RenderTexture rt = null;
            Texture2D tex = null;
            bool texOwnershipTransferred = false;
            RenderTexture prevActive = RenderTexture.active;
            bool activeRtSwapped = false;
            GameObject camGo = null;
            GameObject keyLightGo = null;
            GameObject fillLightGo = null;

            try
            {
                using var cts = new CancellationTokenSource();
                var task = _loader.MountAsync(def.AssetKey, def.DirectPrefab, stageRoot.transform, cts.Token);
                if (task == null)
                    return null;
                if (!task.IsCompleted)
                {
                    // Attach late-handle release observer BEFORE canceling so throwing cancel callbacks
                    // can never skip cleanup of late-completing handles.
                    _ = ReleaseLateThumbnailHandleAsync(task);
                    try { cts.Cancel(); }
                    catch { /* Ignore exceptions from third-party cancellation callbacks */ }
                    return null;
                }
                if (task.Status != TaskStatus.RanToCompletion)
                    return null;

                handle = task.Result;
                if (handle == null || handle.Instance == null)
                    return null;

                var renderers = handle.Instance.GetComponentsInChildren<Renderer>(true);
                if (renderers == null || renderers.Length == 0)
                    return null;

                Bounds bounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                {
                    if (renderers[i] != null)
                        bounds.Encapsulate(renderers[i].bounds);
                }

                float radius = Mathf.Max(0.45f, bounds.extents.magnitude);
                Vector3 center = bounds.center;

                camGo = new GameObject("[HubDecorThumbCam]") { hideFlags = HideFlags.DontSave };
                cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.cameraType = CameraType.Preview;
                cam.cullingMask = ~(1 << 5);
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.065f, 0.078f, 0.112f, 1f);
                cam.fieldOfView = 32f;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = radius * 12f + 12f;
                cam.allowHDR = false;
                cam.allowMSAA = false;

                float dist = (radius / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)) * 1.18f;
                Vector3 camOffset = new Vector3(radius * 0.24f, radius * 0.22f, -dist);
                camGo.transform.position = center + camOffset;
                camGo.transform.LookAt(center, Vector3.up);

                keyLightGo = new GameObject("[HubDecorThumbKeyLight]") { hideFlags = HideFlags.DontSave };
                var keyLight = keyLightGo.AddComponent<Light>();
                keyLight.type = LightType.Point;
                keyLight.color = new Color(1f, 0.96f, 0.90f, 1f);
                keyLight.intensity = 3.2f;
                keyLight.range = radius * 10f + 10f;
                keyLightGo.transform.position = center + new Vector3(-radius * 1.2f, radius * 1.4f, -radius * 2.0f);

                fillLightGo = new GameObject("[HubDecorThumbFillLight]") { hideFlags = HideFlags.DontSave };
                var fillLight = fillLightGo.AddComponent<Light>();
                fillLight.type = LightType.Point;
                fillLight.color = new Color(0.55f, 0.72f, 0.98f, 1f);
                fillLight.intensity = 1.6f;
                fillLight.range = radius * 10f + 10f;
                fillLightGo.transform.position = center + new Vector3(radius * 1.5f, radius * 0.5f, -radius * 1.6f);

                const int size = 144;
                rt = new RenderTexture(size, size, 16, RenderTextureFormat.ARGB32);
                rt.Create();

                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                activeRtSwapped = true;

                tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = $"HubThumb_{def.DecorationId}",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave
                };
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply(false, false);

                // Sanity check that the studio render captured actual non-background pixels
                if (!HasVisibleSilhouette(tex, cam.backgroundColor))
                    return null;

                var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = $"HubThumbSprite_{def.DecorationId}";
                sprite.hideFlags = HideFlags.DontSave;
                _ownedAssets.Add(tex);
                _ownedAssets.Add(sprite);
                texOwnershipTransferred = true;
                return sprite;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (activeRtSwapped)
                {
                    try { RenderTexture.active = prevActive; } catch { }
                }
                if (cam != null)
                {
                    try { cam.targetTexture = null; } catch { }
                }
                if (tex != null && !texOwnershipTransferred)
                {
                    try { DestroySafe(tex); } catch { }
                }
                if (rt != null)
                {
                    try { rt.Release(); } catch { }
                    try { DestroySafe(rt); } catch { }
                }
                if (handle != null)
                {
                    try { handle.Release(); } catch { }
                }
                try { DestroySafe(keyLightGo); } catch { }
                try { DestroySafe(fillLightGo); } catch { }
                try { DestroySafe(camGo); } catch { }
                try { DestroySafe(stageRoot); } catch { }
            }
        }

        private static async Task ReleaseLateThumbnailHandleAsync(Task<IHubDecorationHandle> pendingTask)
        {
            try
            {
                var lateHandle = await pendingTask;
                lateHandle?.Release();
            }
            catch
            {
                // Ignore cancelled/faulted late load completions
            }
        }

        private static bool HasVisibleSilhouette(Texture2D tex, Color bg)
        {
            Color32[] pixels = tex.GetPixels32();
            Color32 bg32 = bg;
            int diffCount = 0;
            for (int i = 0; i < pixels.Length; i += 7)
            {
                int dr = Mathf.Abs(pixels[i].r - bg32.r);
                int dg = Mathf.Abs(pixels[i].g - bg32.g);
                int db = Mathf.Abs(pixels[i].b - bg32.b);
                if (dr + dg + db > 28)
                {
                    diffCount++;
                    if (diffCount >= 12) return true;
                }
            }
            return false;
        }

        private Sprite BuildProceduralIconSprite(string id, HubDecorationDefinitionAsset def)
        {
            const int size = 96;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = $"HubFallbackIcon_{id}",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };

            Color accent = PickAccentColor(id, def?.Category);
            Color bgTop = new Color(0.08f, 0.095f, 0.135f, 1f);
            Color bgBot = new Color(0.045f, 0.052f, 0.078f, 1f);
            var px = new Color32[size * size];

            int shapeKind = ResolveShapeKind(id, def?.Category);
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                Color bg = Color.Lerp(bgBot, bgTop, v);
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float dx = u - 0.5f;
                    float dy = v - 0.5f;
                    float radialGlow = Mathf.Exp(-(dx * dx + dy * dy) * 7.5f) * 0.24f;
                    Color c = bg + accent * radialGlow;

                    if (EvaluateSilhouette(shapeKind, u, v))
                        c = Color.Lerp(c, accent, 0.92f);
                    else if (EvaluatePedestal(shapeKind, u, v))
                        c = Color.Lerp(c, new Color(0.68f, 0.72f, 0.80f, 1f), 0.75f);

                    px[y * size + x] = c;
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false, true);

            var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = $"HubFallbackSprite_{id}";
            sprite.hideFlags = HideFlags.DontSave;
            _ownedAssets.Add(tex);
            _ownedAssets.Add(sprite);
            return sprite;
        }

        private static Color PickAccentColor(string id, string category)
        {
            string lower = (id + " " + (category ?? string.Empty)).ToLowerInvariant();
            if (lower.Contains("lantern") || lower.Contains("candle") || lower.Contains("warm") || lower.Contains("光源"))
                return new Color(1f, 0.74f, 0.30f, 1f);
            if (lower.Contains("bonsai") || lower.Contains("holly") || lower.Contains("emerald"))
                return new Color(0.32f, 0.90f, 0.62f, 1f);
            if (lower.Contains("banner") || lower.Contains("mecha") || lower.Contains("crimson") || lower.Contains("blood"))
                return new Color(0.88f, 0.22f, 0.30f, 1f);
            if (lower.Contains("blueprint") || lower.Contains("trophy") || lower.Contains("snow") || lower.Contains("frost"))
                return new Color(0.35f, 0.84f, 1f, 1f);
            if (lower.Contains("cat") || lower.Contains("neon"))
                return new Color(0.98f, 0.45f, 0.70f, 1f);
            if (lower.Contains("节日") || lower.Contains("gift") || lower.Contains("festival"))
                return new Color(0.95f, 0.66f, 0.26f, 1f);
            return new Color(0.82f, 0.84f, 0.90f, 1f);
        }

        private static int ResolveShapeKind(string id, string category)
        {
            string lower = (id + " " + (category ?? string.Empty)).ToLowerInvariant();
            if (lower.Contains("banner") || lower.Contains("wall") || lower.Contains("blueprint") || lower.Contains("sign") || lower.Contains("墙"))
                return 1; // Wall frame / banner
            if (lower.Contains("trophy") || lower.Contains("snowglobe") || lower.Contains("荣耀"))
                return 2; // Diamond / trophy crystal
            if (lower.Contains("bonsai") || lower.Contains("tree") || lower.Contains("wreath"))
                return 3; // Canopy / botanical
            return 0; // Lantern / standing pedestal prop
        }

        private static bool EvaluateSilhouette(int kind, float u, float v)
        {
            switch (kind)
            {
                case 1: // Wall frame / banner
                    return u >= 0.26f && u <= 0.74f && v >= 0.24f && v <= 0.78f;
                case 2: // Trophy diamond
                    return Mathf.Abs(u - 0.5f) + Mathf.Abs(v - 0.58f) <= 0.22f;
                case 3: // Bonsai / wreath canopy
                    float d1 = Vector2.Distance(new Vector2(u, v), new Vector2(0.50f, 0.60f));
                    float d2 = Vector2.Distance(new Vector2(u, v), new Vector2(0.36f, 0.52f));
                    float d3 = Vector2.Distance(new Vector2(u, v), new Vector2(0.64f, 0.54f));
                    return d1 < 0.17f || d2 < 0.12f || d3 < 0.12f;
                default: // Standing lantern / lamp globe
                    return Vector2.Distance(new Vector2(u, v), new Vector2(0.50f, 0.66f)) < 0.16f;
            }
        }

        private static bool EvaluatePedestal(int kind, float u, float v)
        {
            if (kind == 1)
                return u >= 0.20f && u <= 0.80f && v >= 0.78f && v <= 0.84f;
            bool stem = Mathf.Abs(u - 0.5f) <= 0.055f && v >= 0.22f && v <= 0.54f;
            bool basePlate = Mathf.Abs(u - 0.5f) <= 0.20f && v >= 0.16f && v <= 0.24f;
            return stem || basePlate;
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
