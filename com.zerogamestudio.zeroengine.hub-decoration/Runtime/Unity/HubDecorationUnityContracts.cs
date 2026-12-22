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

        public bool IsValid => DirectPrefab != null || !string.IsNullOrWhiteSpace(AssetKey);

        public HubFestivalResolvedAsset(GameObject directPrefab, string assetKey = null, Vector3 surfaceLocalOffset = default)
        {
            DirectPrefab = directPrefab;
            AssetKey = (assetKey ?? string.Empty).Trim();
            SurfaceLocalOffset = surfaceLocalOffset;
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
    /// Lightweight default 2D/3D-safe world-space slot highlight beacon (no colliders, no raycasts,
    /// HideFlags.DontSave, deterministic zero-leak disposal).
    /// </summary>
    public sealed class DefaultHubSlotHighlighter : IHubSlotHighlighter
    {
        private readonly Color _normalColor;
        private readonly Color _warningColor;
        private readonly float _verticalOffset;
        private GameObject _beaconGo;
        private Material _beaconMat;
        private bool _disposed;

        public DefaultHubSlotHighlighter(
            Color? normalColor = null,
            Color? warningColor = null,
            float verticalOffset = 2.35f)
        {
            _normalColor = normalColor ?? new Color(0.855f, 0.180f, 0.275f, 0.90f);
            _warningColor = warningColor ?? new Color(0.886f, 0.651f, 0.290f, 0.92f);
            _verticalOffset = verticalOffset;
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

            EnsureBeacon();
            if (_beaconGo == null) return;

            _beaconGo.SetActive(true);
            _beaconGo.transform.position = parent.TransformPoint(offset) + Vector3.up * _verticalOffset;
            if (_beaconMat != null)
            {
                Color c = slot.IsSuspendedByFestival ? _warningColor : _normalColor;
                if (_beaconMat.HasProperty("_BaseColor")) _beaconMat.SetColor("_BaseColor", c);
                if (_beaconMat.HasProperty("_Color")) _beaconMat.SetColor("_Color", c);
            }
        }

        public void Hide()
        {
            if (_beaconGo != null)
                _beaconGo.SetActive(false);
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (_beaconGo != null && _beaconGo.activeSelf)
                _beaconGo.transform.Rotate(Vector3.up, 72f * Mathf.Min(unscaledDeltaTime, 0.05f), Space.Self);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_beaconGo != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_beaconGo);
                else UnityEngine.Object.DestroyImmediate(_beaconGo);
                _beaconGo = null;
            }
            if (_beaconMat != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_beaconMat);
                else UnityEngine.Object.DestroyImmediate(_beaconMat);
                _beaconMat = null;
            }
        }

        private void EnsureBeacon()
        {
            if (_beaconGo != null) return;
            _beaconGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _beaconGo.name = "[HubDecoration] SlotSelectionBeacon";
            _beaconGo.hideFlags = HideFlags.DontSave;
            var col = _beaconGo.GetComponent<Collider>();
            if (col != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(col);
                else UnityEngine.Object.DestroyImmediate(col);
            }
            _beaconGo.transform.localScale = new Vector3(0.36f, 0.36f, 0.36f);
            _beaconGo.transform.localRotation = Quaternion.Euler(45f, 45f, 0f);

            Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            if (sh != null)
            {
                _beaconMat = new Material(sh) { hideFlags = HideFlags.DontSave };
                if (_beaconMat.HasProperty("_BaseColor")) _beaconMat.SetColor("_BaseColor", _normalColor);
                if (_beaconMat.HasProperty("_Color")) _beaconMat.SetColor("_Color", _normalColor);
                var rend = _beaconGo.GetComponent<Renderer>();
                if (rend != null)
                {
                    rend.sharedMaterial = _beaconMat;
                    rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    rend.receiveShadows = false;
                }
            }
        }
    }
}
