using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

[assembly: InternalsVisibleTo("ZeroEngine.HubDecoration.Tests.Editor")]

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
    /// Optional extension implemented by camera controllers that can also frame arbitrary world-space
    /// targets such as free-move Tracks, Zones, or stacked surfaces (I09).
    /// </summary>
    public interface IHubDecorationTargetCameraController : IHubDecorationCameraController
    {
        void FocusWorldPosition(IHubRoomBinding roomBinding, Vector3 worldPosition);
    }

    /// <summary>
    /// Generic main-camera framing controller for standalone 2D orthographic or 3D perspective games
    /// that do not use an external Cinemachine rig. Smoothly pans and slightly widens the frame while
    /// decorating, and restores the exact saved transform and lens size on exit.
    /// </summary>
    public sealed class DefaultHubDecorationCameraController : IHubDecorationTargetCameraController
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
            FocusWorldPosition(roomBinding, world);
        }

        public void FocusWorldPosition(IHubRoomBinding roomBinding, Vector3 worldPosition)
        {
            if (!_active || _camera == null)
                return;
            _targetPos = new Vector3(worldPosition.x, worldPosition.y + _bottomDockVerticalBias, _savedPos.z);
            _targetZoomFactor = 1.06f;
        }

        public void FocusOverview(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor)
        {
            if (!_active || _camera == null || roomBinding == null || roomDescriptor == null)
                return;

            // Compute overview centroid across ALL spatial targets (Slots U Tracks U Zones) so Zone/Track-only rooms frame properly (F12).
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

            if (roomBinding.RootTransform != null)
            {
                for (int i = 0; i < roomDescriptor.Zones.Count; i++)
                {
                    var z = roomDescriptor.Zones[i];
                    Vector3 centerLocal = (z.Bounds.Min.ToUnity() + z.Bounds.Max.ToUnity()) * 0.5f;
                    sum += roomBinding.RootTransform.TransformPoint(centerLocal);
                    count++;
                }

                for (int i = 0; i < roomDescriptor.Tracks.Count; i++)
                {
                    var tr = roomDescriptor.Tracks[i];
                    Vector3 midLocal = tr.EvaluatePosition(tr.Length * 0.5f).ToUnity();
                    sum += roomBinding.RootTransform.TransformPoint(midLocal);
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
    /// Optional extension allowing ghosts to mount directly onto a resolved live Transform (such as an
    /// <see cref="HubPlacementKind.AttachedSurface"/> parent prop's surface anchor, F4).
    /// </summary>
    public interface IHubDecorationTransformGhostPreview : IHubDecorationGhostPreview
    {
        void ShowGhostOnTransform(
            Transform parent,
            Vector3 baseOffset,
            string targetKey,
            HubLocalPose localPose,
            HubZoneOrientation orientation,
            string decorationId,
            bool isValid);
    }

    /// <summary>
    /// Universal 2D/2.5D/3D translucent 2-pass Fresnel hologram Ghost Preview backed by
    /// <see cref="HubDecorationCatalogAsset"/> and <see cref="IHubDecorationAssetLoader"/>.
    /// Strips colliders/lights/scripts and guarantees zero leaks.
    /// </summary>
    public sealed class DefaultHubDecorationGhostPreview : IHubDecorationTransformGhostPreview
    {
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int PulseId = Shader.PropertyToID("_Pulse");
        private static readonly Dictionary<Type, PropertyInfo> EnabledPropertyCache = new Dictionary<Type, PropertyInfo>();

        private readonly HubDecorationCatalogAsset _catalog;
        private readonly IHubDecorationAssetLoader _loader;
        private readonly Color _validTint;
        private readonly Color _invalidTint;

        private GameObject _pivotGo;
        private IHubDecorationHandle _activeHandle;
        private CancellationTokenSource _loadCts;
        private Material _ghostMaterial;
        private bool _usesHologramShader;
        private readonly List<SpriteRenderer> _ghostSpriteRenderers = new List<SpriteRenderer>();
        private HubPlacementKind _activeKind;
        private string _activeTargetId = string.Empty;
        private string _activeDecorationId = string.Empty;
        private bool _activeValid = true;
        private bool _isLoading;
        private float _pulseTime;
        private bool _disposed;

        public bool IsShowing => _pivotGo != null && _pivotGo.activeSelf && _activeHandle?.Instance != null;
        public string ActiveDecorationId => _activeDecorationId;
        public bool ActiveIsValid => _activeValid;
        public bool UsesHologramShader => _usesHologramShader;
        public Transform PivotTransform => _pivotGo != null ? _pivotGo.transform : null;

        public DefaultHubDecorationGhostPreview(
            HubDecorationCatalogAsset catalog = null,
            IHubDecorationAssetLoader loader = null,
            Color? validTint = null,
            Color? invalidTint = null)
        {
            _catalog = catalog ?? HubDecorationRuntime.CatalogAsset;
            _loader = loader ?? HubDecorationRuntime.AssetLoader;
            _validTint = validTint ?? new Color(0.18f, 0.92f, 0.72f, 0.62f);
            _invalidTint = invalidTint ?? new Color(0.98f, 0.22f, 0.30f, 0.64f);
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

            ShowGhostInternal(kind, targetId.Trim(), parent, offset, localPose, orientation, decorationId.Trim(), isValid);
        }

        public void ShowGhostOnTransform(
            Transform parent,
            Vector3 baseOffset,
            string targetKey,
            HubLocalPose localPose,
            HubZoneOrientation orientation,
            string decorationId,
            bool isValid)
        {
            if (_disposed || parent == null || string.IsNullOrWhiteSpace(decorationId))
            {
                Hide();
                return;
            }

            string normalizedKey = string.IsNullOrWhiteSpace(targetKey)
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(parent).ToString()
                : targetKey.Trim();
            ShowGhostInternal(HubPlacementKind.AttachedSurface, normalizedKey, parent, baseOffset, localPose, orientation, decorationId.Trim(), isValid);
        }

        private void ShowGhostInternal(
            HubPlacementKind kind,
            string trimmedTarget,
            Transform parent,
            Vector3 offset,
            HubLocalPose localPose,
            HubZoneOrientation orientation,
            string trimmedId,
            bool isValid)
        {
            Vector3 lift = orientation == HubZoneOrientation.WallXY
                ? new Vector3(0f, 0f, -0.05f)
                : (orientation == HubZoneOrientation.WallZY ? new Vector3(0.05f, 0f, 0f) : new Vector3(0f, 0.04f, -0.02f));

            if (_activeKind == kind &&
                string.Equals(_activeTargetId, trimmedTarget, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_activeDecorationId, trimmedId, StringComparison.OrdinalIgnoreCase) &&
                _pivotGo != null && _pivotGo.activeSelf &&
                (_activeHandle != null || _isLoading))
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
            _isLoading = true;
            Task<IHubDecorationHandle> task;
            try
            {
                task = _loader.MountAsync(def.AssetKey, def.DirectPrefab, _pivotGo.transform, cts.Token);
            }
            catch
            {
                _isLoading = false;
                ReleaseActiveInstance();
                return;
            }

            if (task == null)
            {
                _isLoading = false;
                ReleaseActiveInstance();
                return;
            }

            if (task.IsCompleted)
            {
                _isLoading = false;
                if (task.Status == TaskStatus.RanToCompletion && task.Result != null && task.Result.Instance != null)
                    FinalizeGhost(task.Result, cts);
                else
                {
                    if (task.Status == TaskStatus.RanToCompletion) task.Result?.Release();
                    ReleaseActiveInstance();
                }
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
            catch
            {
                if (ReferenceEquals(_loadCts, cts))
                {
                    _isLoading = false;
                    ReleaseActiveInstance();
                }
                return;
            }
            if (ReferenceEquals(_loadCts, cts))
                _isLoading = false;
            if (handle == null || handle.Instance == null)
            {
                handle?.Release();
                if (ReferenceEquals(_loadCts, cts))
                    ReleaseActiveInstance();
                return;
            }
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
                    // Cached PropertyInfo lookup avoids per-instance reflection for Collider/Collider2D without hard-requiring Physics modules.
                    Type t = c.GetType();
                    if (!EnabledPropertyCache.TryGetValue(t, out PropertyInfo enabledProp))
                    {
                        var prop = t.GetProperty("enabled", BindingFlags.Public | BindingFlags.Instance);
                        enabledProp = prop != null && prop.CanWrite && prop.PropertyType == typeof(bool) ? prop : null;
                        EnabledPropertyCache[t] = enabledProp;
                    }
                    enabledProp?.SetValue(c, false);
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
                    // Clear both renderer-level AND per-material-index MaterialPropertyBlocks (M07)
                    // so the 2-pass Fresnel hologram shader's valid/invalid tint is never overridden!
                    r.SetPropertyBlock(null);
                    int matCount = Mathf.Max(1, r.sharedMaterials.Length);
                    for (int m = 0; m < matCount; m++)
                        r.SetPropertyBlock(null, m);
                    var mats = new Material[matCount];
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
            float alphaFactor = Mathf.Lerp(0.76f, 1.0f, 0.5f + 0.5f * Mathf.Sin(_pulseTime));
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
            Shader holoSh = Resources.Load<Shader>("ZeroEngine/HubDecoration/HubGhostHologram")
                            ?? Shader.Find("ZeroEngine/HubDecoration/GhostHologram");
            if (holoSh != null && holoSh.isSupported)
            {
                _usesHologramShader = true;
                _ghostMaterial = new Material(holoSh)
                {
                    name = "HubDecor_GhostHologram2Pass",
                    hideFlags = HideFlags.DontSave,
                    renderQueue = 3110
                };
                return;
            }

            _usesHologramShader = false;
            Shader fallback = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (fallback != null)
                _ghostMaterial = new Material(fallback) { name = "HubDecor_GhostHologramFallback", hideFlags = HideFlags.DontSave };
        }

        private void UpdateMaterialTint(float alphaScale)
        {
            Color tint = _activeValid ? _validTint : _invalidTint;
            if (_ghostMaterial != null)
            {
                if (_usesHologramShader)
                {
                    _ghostMaterial.SetColor(BaseColorId, tint);
                    _ghostMaterial.SetFloat(PulseId, Mathf.Clamp(alphaScale, 0.25f, 1.4f));
                }
                else
                {
                    Color scaled = tint;
                    scaled.a = Mathf.Clamp01(scaled.a * alphaScale);
                    if (_ghostMaterial.HasProperty(BaseColorId)) _ghostMaterial.SetColor(BaseColorId, scaled);
                    if (_ghostMaterial.HasProperty(ColorId)) _ghostMaterial.SetColor(ColorId, scaled);
                }
            }
            Color spriteTint = tint;
            spriteTint.a = Mathf.Clamp01(spriteTint.a * alphaScale);
            for (int i = 0; i < _ghostSpriteRenderers.Count; i++)
            {
                var sr = _ghostSpriteRenderers[i];
                if (sr != null)
                    sr.color = spriteTint;
            }
        }

        private void ReleaseActiveInstance()
        {
            _ghostSpriteRenderers.Clear();
            // F01 + R3-M08: Transfer ownership of CTS, handle, and pivot into locals and clear ALL instance fields
            // BEFORE invoking Cancel/Dispose/Release, isolating each cleanup step so throwing cancellation callbacks
            // or external handle implementations never leak the remaining Ghost pivot or material.
            var cts = _loadCts;
            var handle = _activeHandle;
            var pivot = _pivotGo;
            _loadCts = null;
            _activeHandle = null;
            _pivotGo = null;
            _isLoading = false;

            if (cts != null)
            {
                try { cts.Cancel(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationGhostPreview] Ignoring exception from cancellation callback: {ex.Message}"); }
                try { cts.Dispose(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationGhostPreview] Ignoring exception disposing CTS: {ex.Message}"); }
            }
            if (handle != null)
            {
                try { handle.Release(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationGhostPreview] Ignoring exception releasing ghost handle: {ex.Message}"); }
            }
            if (pivot != null)
            {
                try { DestroySafe(pivot); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationGhostPreview] Ignoring exception destroying ghost pivot: {ex.Message}"); }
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
    /// Optional extension implemented by thumbnail providers that upgrade procedural fallback icons
    /// once asynchronous asset loading (e.g. Addressables) finishes capturing an offscreen studio render (F3).
    /// </summary>
    public interface IHubDecorationAsyncThumbnailProvider : IHubDecorationThumbnailProvider
    {
        event Action<string, Sprite> OnThumbnailReady;
    }

    /// <summary>
    /// Universal thumbnail provider with 3 automatic tiers:
    /// 1) Authored <see cref="HubDecorationDefinitionAsset.PreviewIcon"/>;
    /// 2) Automatic offscreen studio RenderTexture capture of the real 2D/3D prop prefab using a single
    ///    pooled studio rig (Camera + 2 Lights + 144x144 RT), supporting both sync prefabs and async loaders (F3);
    /// 3) Clean generic procedural architectural silhouette fallback (zero game-specific keywords, safe headless).
    /// All generated textures/sprites and studio objects are tracked and disposed deterministically.
    /// </summary>
    public sealed class DefaultHubDecorationThumbnailProvider : IHubDecorationAsyncThumbnailProvider
    {
        private const int StudioSize = 144;
        private static readonly Vector3 StudioOrigin = new Vector3(14000f, -4096f, 14000f);

        private static readonly Color[] GenericPalette =
        {
            new Color(0.98f, 0.72f, 0.30f, 1f), // Warm Amber
            new Color(0.32f, 0.88f, 0.66f, 1f), // Emerald Mint
            new Color(0.88f, 0.28f, 0.38f, 1f), // Crimson Coral
            new Color(0.36f, 0.82f, 0.98f, 1f), // Cyan Frost
            new Color(0.82f, 0.56f, 0.96f, 1f), // Amethyst
            new Color(0.84f, 0.86f, 0.92f, 1f)  // Titanium Mist
        };

        private readonly HubDecorationCatalogAsset _catalog;
        private readonly IHubDecorationAssetLoader _loader;
        private readonly bool _enableOffscreenRender;
        private readonly bool _allowEditModeOffscreen;
        private readonly Dictionary<string, Sprite> _cache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _pendingAsyncKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<(string key, HubDecorationDefinitionAsset def)> _asyncCaptureQueue = new Queue<(string, HubDecorationDefinitionAsset)>();
        private readonly List<UnityEngine.Object> _ownedAssets = new List<UnityEngine.Object>();
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();
        private bool _asyncPumpActive;
        private bool _disposed;

        // Pooled studio rig (created lazily on first GPU capture, reused for every item, F3)
        private GameObject _studioStageRoot;
        private GameObject _studioCamGo;
        private Camera _studioCam;
        private GameObject _studioKeyLightGo;
        private Light _studioKeyLight;
        private GameObject _studioFillLightGo;
        private Light _studioFillLight;
        private RenderTexture _studioRt;

        public int OwnedAssetCount => _ownedAssets.Count;
        public int PendingAsyncCount => _pendingAsyncKeys.Count;
        public event Action<string, Sprite> OnThumbnailReady;
        /// <summary>
        /// Internal test seam allowing headless/Null-GPU unit tests to verify the exact real async studio
        /// serialization queue without requiring a hardware graphics device (F12).
        /// </summary>
        internal Func<string, GameObject, Sprite> CaptureOverrideForTests { get; set; }

        public DefaultHubDecorationThumbnailProvider(
            HubDecorationCatalogAsset catalog = null,
            IHubDecorationAssetLoader loader = null,
            bool enableOffscreenRender = true,
            bool allowEditModeOffscreen = false)
        {
            _catalog = catalog ?? HubDecorationRuntime.CatalogAsset;
            _loader = loader ?? HubDecorationRuntime.AssetLoader;
            _enableOffscreenRender = enableOffscreenRender;
            _allowEditModeOffscreen = allowEditModeOffscreen;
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

            // Tier 2: Offscreen studio RenderTexture snapshot (sync fast path OR non-blocking async upgrade, F3)
            Sprite generated = null;
            bool canCaptureOffscreen = _enableOffscreenRender &&
                                       (Application.isPlaying || _allowEditModeOffscreen) &&
                                       def != null &&
                                       (CaptureOverrideForTests != null || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null);
            if (canCaptureOffscreen)
                generated = TryCaptureOrScheduleOffscreenThumbnail(key, def);

            // Tier 3: Clean generic procedural architectural silhouette fallback (immediately returned while async loads)
            if (generated == null)
                generated = BuildProceduralIconSprite(key, def);

            _cache[key] = generated;
            return generated;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            OnThumbnailReady = null;
            _pendingAsyncKeys.Clear();
            _asyncCaptureQueue.Clear();
            _asyncPumpActive = false;
            try { _disposeCts.Cancel(); } catch { }
            _disposeCts.Dispose();
            _cache.Clear();
            DisposeStudioRig();
            for (int i = _ownedAssets.Count - 1; i >= 0; i--)
                DestroySafe(_ownedAssets[i]);
            _ownedAssets.Clear();
        }

        private Sprite TryCaptureOrScheduleOffscreenThumbnail(string key, HubDecorationDefinitionAsset def)
        {
            if (_loader == null || _disposed) return null;

            EnsureStudioRig();
            if (_studioStageRoot == null) return null;

            // I08: Never mount a second instance into _studioStageRoot while an async studio capture
            // is occupying it — serialize through the queue so prefabs NEVER photobomb each other!
            if (_asyncPumpActive)
            {
                EnqueueAsyncCapture(key, def);
                return null;
            }

            Task<IHubDecorationHandle> task;
            try
            {
                task = _loader.MountAsync(def.AssetKey, def.DirectPrefab, _studioStageRoot.transform, _disposeCts.Token);
            }
            catch
            {
                return null;
            }

            if (task == null)
                return null;

            if (!task.IsCompleted)
            {
                _asyncPumpActive = true;
                _pendingAsyncKeys.Add(key);
                _ = PumpAsyncQueueAsync(key, def, task);
                return null;
            }

            if (task.Status != TaskStatus.RanToCompletion)
                return null;

            IHubDecorationHandle handle = task.Result;
            if (handle == null)
                return null;

            try
            {
                return RenderMountedInstanceToSprite(def.DecorationId, handle.Instance);
            }
            finally
            {
                try { handle.Release(); } catch { }
            }
        }

        private void EnqueueAsyncCapture(string key, HubDecorationDefinitionAsset def)
        {
            if (_disposed || !_pendingAsyncKeys.Add(key))
                return;
            _asyncCaptureQueue.Enqueue((key, def));
            if (!_asyncPumpActive)
            {
                _asyncPumpActive = true;
                _ = PumpAsyncQueueAsync(null, null, null);
            }
        }

        private async Task PumpAsyncQueueAsync(string firstKey, HubDecorationDefinitionAsset firstDef, Task<IHubDecorationHandle> firstTask)
        {
            try
            {
                if (firstTask != null)
                    await CaptureOneAsync(firstKey, firstDef, firstTask);

                while (!_disposed && _asyncCaptureQueue.Count > 0)
                {
                    var (nextKey, nextDef) = _asyncCaptureQueue.Dequeue();
                    if (_disposed || nextDef == null || _loader == null || _studioStageRoot == null)
                    {
                        _pendingAsyncKeys.Remove(nextKey);
                        continue;
                    }

                    Task<IHubDecorationHandle> nextTask = null;
                    try
                    {
                        nextTask = _loader.MountAsync(nextDef.AssetKey, nextDef.DirectPrefab, _studioStageRoot.transform, _disposeCts.Token);
                    }
                    catch
                    {
                        _pendingAsyncKeys.Remove(nextKey);
                        continue;
                    }

                    if (nextTask == null)
                    {
                        _pendingAsyncKeys.Remove(nextKey);
                        continue;
                    }

                    await CaptureOneAsync(nextKey, nextDef, nextTask);
                }
            }
            finally
            {
                _asyncPumpActive = false;
            }
        }

        private async Task CaptureOneAsync(string key, HubDecorationDefinitionAsset def, Task<IHubDecorationHandle> task)
        {
            IHubDecorationHandle handle = null;
            try
            {
                handle = await task;
                if (_disposed || handle == null || handle.Instance == null)
                    return;

                Sprite captured = RenderMountedInstanceToSprite(def.DecorationId, handle.Instance);
                if (captured != null && !_disposed)
                {
                    _cache[key] = captured;
                    OnThumbnailReady?.Invoke(key, captured);
                }
            }
            catch
            {
                // Ignore cancelled/faulted async thumbnail captures; procedural silhouette stays active.
            }
            finally
            {
                _pendingAsyncKeys.Remove(key);
                if (handle != null)
                {
                    try { handle.Release(); } catch { }
                }
            }
        }

        private void EnsureStudioRig()
        {
            if (_studioStageRoot != null && (CaptureOverrideForTests != null || _studioCam != null))
                return;

            if (_studioStageRoot == null)
            {
                _studioStageRoot = new GameObject("[HubDecorThumbStudio]") { hideFlags = HideFlags.DontSave };
                _studioStageRoot.transform.position = StudioOrigin;
            }

            if (CaptureOverrideForTests != null)
                return;

            _studioCamGo = new GameObject("[HubDecorThumbCam]") { hideFlags = HideFlags.DontSave };
            _studioCamGo.transform.SetParent(_studioStageRoot.transform, false);
            _studioCam = _studioCamGo.AddComponent<Camera>();
            _studioCam.enabled = false;
            _studioCam.cameraType = CameraType.Preview;
            _studioCam.cullingMask = ~(1 << 5);
            _studioCam.clearFlags = CameraClearFlags.SolidColor;
            _studioCam.backgroundColor = new Color(0.065f, 0.078f, 0.112f, 1f);
            _studioCam.fieldOfView = 32f;
            _studioCam.nearClipPlane = 0.05f;
            _studioCam.allowHDR = false;
            _studioCam.allowMSAA = false;

            _studioKeyLightGo = new GameObject("[HubDecorThumbKeyLight]") { hideFlags = HideFlags.DontSave };
            _studioKeyLightGo.transform.SetParent(_studioStageRoot.transform, false);
            _studioKeyLight = _studioKeyLightGo.AddComponent<Light>();
            _studioKeyLight.type = LightType.Point;
            _studioKeyLight.color = new Color(1f, 0.96f, 0.90f, 1f);
            _studioKeyLight.intensity = 3.0f;
            _studioKeyLight.enabled = false;

            _studioFillLightGo = new GameObject("[HubDecorThumbFillLight]") { hideFlags = HideFlags.DontSave };
            _studioFillLightGo.transform.SetParent(_studioStageRoot.transform, false);
            _studioFillLight = _studioFillLightGo.AddComponent<Light>();
            _studioFillLight.type = LightType.Point;
            _studioFillLight.color = new Color(0.55f, 0.72f, 0.98f, 1f);
            _studioFillLight.intensity = 1.5f;
            _studioFillLight.enabled = false;

            _studioRt = new RenderTexture(StudioSize, StudioSize, 16, RenderTextureFormat.ARGB32)
            {
                name = "HubDecor_ThumbStudioRT",
                hideFlags = HideFlags.DontSave
            };
            _studioRt.Create();
        }

        private void DisposeStudioRig()
        {
            if (_studioCam != null)
            {
                try { _studioCam.targetTexture = null; } catch { }
            }
            if (_studioRt != null)
            {
                try { _studioRt.Release(); } catch { }
                DestroySafe(_studioRt);
                _studioRt = null;
            }
            DestroySafe(_studioStageRoot);
            _studioStageRoot = null;
            _studioCamGo = null;
            _studioCam = null;
            _studioKeyLightGo = null;
            _studioKeyLight = null;
            _studioFillLightGo = null;
            _studioFillLight = null;
        }

        private Sprite RenderMountedInstanceToSprite(string decorationId, GameObject instance)
        {
            if (_disposed || instance == null)
                return null;

            if (CaptureOverrideForTests != null)
                return CaptureOverrideForTests(decorationId, instance);

            EnsureStudioRig();
            if (_studioCam == null || _studioRt == null)
                return null;

            if (instance.transform.parent != _studioStageRoot.transform)
                instance.transform.SetParent(_studioStageRoot.transform, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;

            var renderers = instance.GetComponentsInChildren<Renderer>(true);
            if (renderers == null || renderers.Length == 0)
                return null;

            // Safely seed bounds from first non-null enabled renderer (fallback any non-null renderer, F3).
            Bounds bounds = default;
            bool hasBounds = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled) continue;
                if (!hasBounds) { bounds = r.bounds; hasBounds = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (!hasBounds)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null) continue;
                    if (!hasBounds) { bounds = r.bounds; hasBounds = true; }
                    else bounds.Encapsulate(r.bounds);
                }
            }
            if (!hasBounds)
                return null;

            float radius = Mathf.Max(0.45f, bounds.extents.magnitude);
            Vector3 center = bounds.center;

            _studioCam.farClipPlane = radius * 12f + 12f;
            float dist = (radius / Mathf.Sin(_studioCam.fieldOfView * 0.5f * Mathf.Deg2Rad)) * 1.18f;
            _studioCamGo.transform.position = center + new Vector3(radius * 0.24f, radius * 0.22f, -dist);
            _studioCamGo.transform.LookAt(center, Vector3.up);

            _studioKeyLight.range = radius * 10f + 10f;
            _studioKeyLightGo.transform.position = center + new Vector3(-radius * 1.2f, radius * 1.4f, -radius * 2.0f);
            _studioFillLight.range = radius * 10f + 10f;
            _studioFillLightGo.transform.position = center + new Vector3(radius * 1.5f, radius * 0.5f, -radius * 1.6f);

            RenderTexture prevActive = RenderTexture.active;
            bool activeRtSwapped = false;
            Texture2D tex = null;
            bool texOwned = false;

            try
            {
                _studioKeyLight.enabled = true;
                _studioFillLight.enabled = true;
                _studioCam.targetTexture = _studioRt;
                _studioCam.Render();

                RenderTexture.active = _studioRt;
                activeRtSwapped = true;

                tex = new Texture2D(StudioSize, StudioSize, TextureFormat.RGBA32, false)
                {
                    name = $"HubThumb_{decorationId}",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave
                };
                tex.ReadPixels(new Rect(0, 0, StudioSize, StudioSize), 0, 0);
                tex.Apply(false, false);

                if (!HasVisibleSilhouette(tex, _studioCam.backgroundColor))
                    return null;

                var sprite = Sprite.Create(tex, new Rect(0, 0, StudioSize, StudioSize), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = $"HubThumbSprite_{decorationId}";
                sprite.hideFlags = HideFlags.DontSave;
                _ownedAssets.Add(tex);
                _ownedAssets.Add(sprite);
                texOwned = true;
                return sprite;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (_studioKeyLight != null) _studioKeyLight.enabled = false;
                if (_studioFillLight != null) _studioFillLight.enabled = false;
                if (activeRtSwapped)
                {
                    try { RenderTexture.active = prevActive; } catch { }
                }
                if (_studioCam != null)
                {
                    try { _studioCam.targetTexture = null; } catch { }
                }
                if (tex != null && !texOwned)
                    DestroySafe(tex);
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

            Color accent = PickGenericAccentColor(id, def?.Category);
            Color bgTop = new Color(0.08f, 0.095f, 0.135f, 1f);
            Color bgBot = new Color(0.045f, 0.052f, 0.078f, 1f);
            var px = new Color32[size * size];

            int shapeKind = ResolveGenericShapeKind(def);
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

        private static Color PickGenericAccentColor(string id, string category)
        {
            string seed = !string.IsNullOrWhiteSpace(category) ? category.Trim() : (id ?? string.Empty);
            uint h = 2166136261u;
            for (int i = 0; i < seed.Length; i++)
            {
                h ^= char.ToLowerInvariant(seed[i]);
                h *= 16777619u;
            }
            return GenericPalette[h % (uint)GenericPalette.Length];
        }

        private static int ResolveGenericShapeKind(HubDecorationDefinitionAsset def)
        {
            if (def == null)
                return 0;

            Vector3 fp = def.FootprintSize;
            // Flat / thin wall panel
            if (fp.z > 0.001f && fp.z <= 0.35f && fp.y >= 0.6f)
                return 1;
            // Small tabletop / stacked prop
            if ((def.PlacementMask & HubPlacementMask.AttachedSurface) != 0 && (def.PlacementMask & HubPlacementMask.Zone) == 0)
                return 2;
            // Wide table / canopy prop
            if (fp.x >= 1.2f && fp.y < fp.x * 1.25f)
                return 3;
            // Default upright standing column / fixture
            return 0;
        }

        private static bool EvaluateSilhouette(int kind, float u, float v)
        {
            switch (kind)
            {
                case 1: // Wall frame / panel
                    return u >= 0.26f && u <= 0.74f && v >= 0.24f && v <= 0.78f;
                case 2: // Compact diamond crest
                    return Mathf.Abs(u - 0.5f) + Mathf.Abs(v - 0.58f) <= 0.22f;
                case 3: // Wide canopy / console top
                    float d1 = Vector2.Distance(new Vector2(u, v), new Vector2(0.50f, 0.60f));
                    float d2 = Vector2.Distance(new Vector2(u, v), new Vector2(0.36f, 0.52f));
                    float d3 = Vector2.Distance(new Vector2(u, v), new Vector2(0.64f, 0.54f));
                    return d1 < 0.17f || d2 < 0.12f || d3 < 0.12f;
                default: // Standing fixture / beacon
                    return Vector2.Distance(new Vector2(u, v), new Vector2(0.50f, 0.66f)) < 0.16f;
            }
        }

        private static bool EvaluatePedestal(int kind, float u, float v)
        {
            switch (kind)
            {
                case 1:
                    return u >= 0.22f && u <= 0.78f && v >= 0.76f && v <= 0.82f;
                case 2:
                    return u >= 0.34f && u <= 0.66f && v >= 0.22f && v <= 0.36f;
                case 3:
                    return u >= 0.38f && u <= 0.62f && v >= 0.22f && v <= 0.44f;
                default:
                    bool post = Mathf.Abs(u - 0.5f) <= 0.045f && v >= 0.24f && v <= 0.56f;
                    bool basePad = u >= 0.30f && u <= 0.70f && v >= 0.18f && v <= 0.26f;
                    return post || basePad;
            }
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
