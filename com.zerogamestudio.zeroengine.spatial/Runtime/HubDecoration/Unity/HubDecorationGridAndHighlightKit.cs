using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Universal 2D/2.5D/3D placement grid &amp; green/red footprint cell visualizer driven by
    /// <see cref="HubRoomDescriptor.Zones"/> and <see cref="HubEditorViewState"/>.
    /// Zero colliders, zero external module dependencies, deterministic zero-leak disposal.
    /// </summary>
    public interface IHubGridVisualizer : IDisposable
    {
        void UpdateGrid(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor, HubEditorViewState state);
        void Hide();
        void Tick(float unscaledDeltaTime);
    }

    /// <summary>
    /// Universal selected-prop visual highlighter that highlights any live mounted 2D/2.5D/3D
    /// decoration <see cref="GameObject"/> using non-destructive <see cref="MaterialPropertyBlock"/>
    /// glow modulation plus a crisp procedural 3D corner-bracket wireframe bounding box.
    /// </summary>
    public interface IHubSelectionHighlighter : IDisposable
    {
        void HighlightTarget(GameObject mountedInstance, Color accentColor, bool isInvalidPreview);
        void Clear();
        void Tick(float unscaledDeltaTime);
    }

    /// <summary>
    /// Optional extension implemented by highlighters that can suspend/refresh captured renderer color baselines
    /// across external in-place visual changes (such as decoration variant swaps).
    /// </summary>
    public interface IHubSelectionHighlighterRefreshable : IHubSelectionHighlighter
    {
        void PrepareForExternalVisualChange(GameObject mountedInstance);
        void RefreshTargetBaseline(GameObject mountedInstance);
    }

    /// <summary>
    /// High-clarity analytic placement grid &amp; footprint visualizer supporting <see cref="HubZoneOrientation.FloorXZ"/>,
    /// <see cref="HubZoneOrientation.WallXY"/>, <see cref="HubZoneOrientation.WallZY"/>, and
    /// <see cref="HubZoneOrientation.Volume3D"/> in URP, Built-in, and headless Unity hosts.
    /// Uses a zero-dependency analytic <c>fwidth</c> AA shader (1 quad per zone, zero vertex rebuilds on cursor/drag move)
    /// with radial cursor spotlight, intersection ticks, depth rail, emerald valid pulse, animated diagonal crimson
    /// hazard stripes on collision, and vertical corner collision beacons for 2.5D/3D legibility.
    /// Falls back automatically to batched procedural vertex-colored geometry when the shader is unavailable.
    /// </summary>
    public sealed class DefaultHubGridVisualizer : IHubGridVisualizer
    {
        private static readonly Color DefaultValidColor = new Color(0.14f, 0.92f, 0.68f, 1f);
        private static readonly Color DefaultInvalidColor = new Color(0.98f, 0.22f, 0.30f, 1f);
        private static readonly Color DefaultGridLineColor = new Color(0.58f, 0.88f, 1.0f, 1f);
        private static readonly Color DefaultOccupiedColor = new Color(0.95f, 0.72f, 0.30f, 1f);

        private static readonly int GridColorId = Shader.PropertyToID("_GridColor");
        private static readonly int WashColorId = Shader.PropertyToID("_WashColor");
        private static readonly int GridParamsId = Shader.PropertyToID("_GridParams");
        private static readonly int ZoneBoundsId = Shader.PropertyToID("_ZoneBounds");
        private static readonly int ActiveTileId = Shader.PropertyToID("_ActiveTile");
        private static readonly int ActiveTileColorId = Shader.PropertyToID("_ActiveTileColor");
        private static readonly int ActiveTileStyleId = Shader.PropertyToID("_ActiveTileStyle");
        private static readonly int SecondaryTileId = Shader.PropertyToID("_SecondaryTile");
        private static readonly int SecondaryTileColorId = Shader.PropertyToID("_SecondaryTileColor");
        private static readonly int ZoneStyleId = Shader.PropertyToID("_ZoneStyle");

        private sealed class ZoneQuadEntry
        {
            public string ZoneId;
            public GameObject Go;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Mesh Mesh;
            public MaterialPropertyBlock Mpb;
            public Vector4 CachedActiveStyle;
            public bool IsFocused;
            public float LastSliceY;
            public Vector3 LastMin;
            public Vector3 LastMax;
            public HubZoneOrientation LastOrientation;
        }

        private readonly Color _validColor;
        private readonly Color _invalidColor;
        private readonly Color _gridColor;

        private GameObject _rootGo;
        private bool _useAnalyticShader;
        private Material _analyticGridMaterial;
        private readonly List<ZoneQuadEntry> _zoneQuads = new List<ZoneQuadEntry>(4);

        private MeshFilter _gridMeshFilter;
        private MeshRenderer _gridRenderer;
        private Mesh _gridMesh;
        private Material _gridMaterial;

        private MeshFilter _tileMeshFilter;
        private MeshRenderer _tileRenderer;
        private Mesh _tileMesh;
        private Material _tileMaterial;

        private readonly List<Vector3> _verts = new List<Vector3>(512);
        private readonly List<Color> _colors = new List<Color>(512);
        private readonly List<int> _tris = new List<int>(768);

        private float _pulseTime;
        private float _unscaledClock;
        private bool _hasActiveInvalidTile;
        private bool _disposed;

        public bool IsVisible => _rootGo != null && _rootGo.activeSelf;
        public bool UsesAnalyticShader => _useAnalyticShader;
        public int GridVertexCount => (_gridMesh != null ? _gridMesh.vertexCount : 0) + (_useAnalyticShader ? _zoneQuads.Count * 4 : 0);
        public int TileVertexCount => _tileMesh != null ? _tileMesh.vertexCount : 0;
        public bool HasActiveInvalidTile => _hasActiveInvalidTile;

        public DefaultHubGridVisualizer(
            Color? validColor = null,
            Color? invalidColor = null,
            Color? gridColor = null)
        {
            _validColor = validColor ?? DefaultValidColor;
            _invalidColor = invalidColor ?? DefaultInvalidColor;
            _gridColor = gridColor ?? DefaultGridLineColor;
        }

        public void UpdateGrid(IHubRoomBinding roomBinding, HubRoomDescriptor roomDescriptor, HubEditorViewState state)
        {
            if (_disposed || roomBinding == null || roomBinding.RootTransform == null ||
                roomDescriptor == null || state == null || state.IsReadOnly ||
                !state.GridVisible || roomDescriptor.Zones.Count == 0)
            {
                Hide();
                return;
            }

            EnsureObjects(roomBinding.RootTransform);
            if (_rootGo == null)
                return;

            _rootGo.SetActive(true);
            if (_rootGo.transform.parent != roomBinding.RootTransform)
                _rootGo.transform.SetParent(roomBinding.RootTransform, false);
            _rootGo.transform.localPosition = Vector3.zero;
            _rootGo.transform.localRotation = Quaternion.identity;
            _rootGo.transform.localScale = Vector3.one;

            string activeZoneId = state.TargetKind == HubEditorTargetKind.Zone && state.HasSelectedZone
                ? state.SelectedZone.ZoneId
                : string.Empty;

            float activeSliceY = state.HasMovePreview ? state.MovePreviewPosition.Y : state.GridCursorPosition.Y;

            // 1. Update analytic AA zone quads (zero vertex rebuilds during drag/cursor movement!)
            if (_useAnalyticShader)
                UpdateAnalyticZoneQuads(roomDescriptor, state, activeZoneId, activeSliceY);

            // 2. Build occupied footprint outlines + Volume3D pillars (and legacy procedural lines if fallback)
            ClearBuffers();
            if (!_useAnalyticShader)
            {
                for (int i = 0; i < roomDescriptor.Zones.Count; i++)
                {
                    HubZoneDescriptor zone = roomDescriptor.Zones[i];
                    bool isFocused = string.Equals(zone.ZoneId, activeZoneId, StringComparison.OrdinalIgnoreCase);
                    AppendZoneGridProcedural(zone, isFocused, isFocused ? activeSliceY : zone.Bounds.Min.Y);
                }
            }
            else
            {
                for (int i = 0; i < roomDescriptor.Zones.Count; i++)
                {
                    HubZoneDescriptor zone = roomDescriptor.Zones[i];
                    bool isFocused = string.Equals(zone.ZoneId, activeZoneId, StringComparison.OrdinalIgnoreCase);
                    if (zone.Orientation == HubZoneOrientation.Volume3D && isFocused)
                        AppendVolume3DCornerPillars(zone);
                }
            }

            if (state.ZonePlacements != null)
            {
                for (int i = 0; i < state.ZonePlacements.Count; i++)
                {
                    var zp = state.ZonePlacements[i];
                    if (zp.IsSelected)
                        continue;
                    if (!roomDescriptor.TryGetZone(zp.ZoneId, out var z))
                        continue;
                    bool isFocused = string.Equals(z.ZoneId, activeZoneId, StringComparison.OrdinalIgnoreCase);
                    HubBounds3 box = HubBounds3.ComputeFootprint(zp.LocalPose, zp.FootprintSize, z.Orientation, 0f);
                    Color occBorder = new Color(DefaultOccupiedColor.r, DefaultOccupiedColor.g, DefaultOccupiedColor.b, isFocused ? 0.62f : 0.14f);
                    Color occFill = new Color(DefaultOccupiedColor.r, DefaultOccupiedColor.g, DefaultOccupiedColor.b, isFocused ? 0.11f : 0.02f);
                    AppendFootprintOnZone(z, box, occFill, occBorder, borderWidth: isFocused ? 0.052f : 0.026f, drawCross: false, extraLift: 0.014f);
                }
            }
            CommitBuffersToMesh(_gridMesh);

            // 3. Build dynamic active footprint 3D accents (vertical collision beacons + crisp ground frame)
            ClearBuffers();
            _hasActiveInvalidTile = false;
            if (state.TargetKind == HubEditorTargetKind.Zone &&
                state.HasSelectedZone &&
                roomDescriptor.TryGetZone(state.SelectedZone.ZoneId, out HubZoneDescriptor activeZone))
            {
                HubBounds3 cursorBox = HubBounds3.ComputeFootprint(
                    new HubLocalPose(state.GridCursorPosition, state.GridCursorEuler, HubVec3.One),
                    state.GridCursorFootprint,
                    activeZone.Orientation,
                    0f);

                if (!_useAnalyticShader)
                {
                    AppendDepthGuideRail(activeZone, state.HasMovePreview ? state.MovePreviewPosition : state.GridCursorPosition, state.HasMovePreview && !state.MovePreviewValid);
                }
                else if (activeZone.Orientation == HubZoneOrientation.Volume3D &&
                         activeZone.Bounds.Max.Y - activeZone.Bounds.Min.Y > 0.25f)
                {
                    // Vertical Y elevation line for Volume3D
                    Vector3 min = activeZone.Bounds.Min.ToUnity();
                    Vector3 max = activeZone.Bounds.Max.ToUnity();
                    HubVec3 pos = state.HasMovePreview ? state.MovePreviewPosition : state.GridCursorPosition;
                    bool bad = state.HasMovePreview && !state.MovePreviewValid;
                    Color railCol = bad
                        ? new Color(_invalidColor.r, _invalidColor.g, _invalidColor.b, 0.72f)
                        : new Color(_validColor.r, _validColor.g, _validColor.b, 0.68f);
                    AddStripXY(
                        new Vector3(Mathf.Clamp(pos.X, min.x, max.x), min.y, Mathf.Clamp(pos.Z, min.z, max.z)),
                        new Vector3(Mathf.Clamp(pos.X, min.x, max.x), max.y, Mathf.Clamp(pos.Z, min.z, max.z)),
                        0.048f, railCol);
                }

                if (state.HasMovePreview)
                {
                    HubBounds3 previewBox = HubBounds3.ComputeFootprint(
                        new HubLocalPose(state.MovePreviewPosition, state.MovePreviewEuler, HubVec3.One),
                        state.MovePreviewFootprint,
                        activeZone.Orientation,
                        0f);
                    Color prevColor = state.MovePreviewValid ? _validColor : _invalidColor;
                    _hasActiveInvalidTile = !state.MovePreviewValid;

                    if (!_useAnalyticShader)
                    {
                        Color curFill = new Color(_validColor.r, _validColor.g, _validColor.b, 0.16f);
                        Color curBorder = new Color(_validColor.r, _validColor.g, _validColor.b, 0.65f);
                        AppendFootprintOnZone(activeZone, cursorBox, curFill, curBorder, borderWidth: 0.06f, drawCross: false, extraLift: 0.022f);
                        AppendFootprintOnZone(
                            activeZone, previewBox,
                            new Color(prevColor.r, prevColor.g, prevColor.b, state.MovePreviewValid ? 0.30f : 0.42f),
                            new Color(prevColor.r, prevColor.g, prevColor.b, 0.98f),
                            borderWidth: 0.088f, drawCross: !state.MovePreviewValid, extraLift: 0.032f);
                    }
                    else
                    {
                        // Analytic shader draws crisp AA tile + animated diagonal stripes; add subtle 3D corner accents / vertical red beacons!
                        AppendAnalyticTile3DAccent(activeZone, previewBox, prevColor, isInvalid: !state.MovePreviewValid);
                    }
                }
                else
                {
                    bool valid = state.GridCursorValidation.IsValid;
                    _hasActiveInvalidTile = !valid;
                    Color tileColor = valid ? _validColor : _invalidColor;
                    if (!_useAnalyticShader)
                    {
                        AppendFootprintOnZone(
                            activeZone, cursorBox,
                            new Color(tileColor.r, tileColor.g, tileColor.b, valid ? 0.28f : 0.40f),
                            new Color(tileColor.r, tileColor.g, tileColor.b, 0.96f),
                            borderWidth: 0.085f, drawCross: !valid, extraLift: 0.026f);
                    }
                    else
                    {
                        AppendAnalyticTile3DAccent(activeZone, cursorBox, tileColor, isInvalid: !valid);
                    }
                }
            }
            CommitBuffersToMesh(_tileMesh);
            ApplyTilePulse(1f);
        }

        public void Hide()
        {
            if (_rootGo != null)
                _rootGo.SetActive(false);
            _hasActiveInvalidTile = false;
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (_rootGo == null || !_rootGo.activeSelf)
                return;

            float dt = Mathf.Min(unscaledDeltaTime, 0.05f);
            float speed = _hasActiveInvalidTile ? 6.5f : 3.2f;
            _pulseTime += dt * speed;
            _unscaledClock += dt;
            float pulse = Mathf.Lerp(0.76f, 1.0f, 0.5f + 0.5f * Mathf.Sin(_pulseTime));
            ApplyTilePulse(pulse);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _zoneQuads.Count; i++)
                DestroySafe(_zoneQuads[i].Mesh);
            _zoneQuads.Clear();
            DestroySafe(_rootGo);
            DestroySafe(_gridMesh);
            DestroySafe(_tileMesh);
            DestroySafe(_gridMaterial);
            DestroySafe(_tileMaterial);
            DestroySafe(_analyticGridMaterial);
            _rootGo = null;
            _gridMeshFilter = null;
            _gridRenderer = null;
            _tileMeshFilter = null;
            _tileRenderer = null;
            _gridMesh = null;
            _tileMesh = null;
            _gridMaterial = null;
            _tileMaterial = null;
            _analyticGridMaterial = null;
        }

        private void EnsureObjects(Transform parent)
        {
            if (_rootGo != null) return;

            Shader analyticSh = Resources.Load<Shader>("ZeroEngine/HubDecoration/HubPlacementGrid")
                                ?? Shader.Find("ZeroEngine/HubDecoration/PlacementGrid");
            Shader fallbackSh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            _useAnalyticShader = analyticSh != null && analyticSh.isSupported;
            if (!_useAnalyticShader && fallbackSh == null)
                return;

            _rootGo = new GameObject("[HubDecoration] PlacementGridOverlay")
            {
                hideFlags = HideFlags.DontSave
            };
            _rootGo.transform.SetParent(parent, false);

            if (_useAnalyticShader)
            {
                _analyticGridMaterial = new Material(analyticSh)
                {
                    name = "HubDecor_AnalyticGridMat",
                    hideFlags = HideFlags.DontSave,
                    renderQueue = 3095
                };
            }

            Shader auxSh = fallbackSh ?? analyticSh;
            _gridMaterial = new Material(auxSh) { name = "HubDecor_GridLinesMat", hideFlags = HideFlags.DontSave, renderQueue = 3098 };
            _tileMaterial = new Material(auxSh) { name = "HubDecor_FootprintTileMat", hideFlags = HideFlags.DontSave, renderQueue = 3106 };
            if (fallbackSh == null && _useAnalyticShader)
            {
                _gridMaterial.SetFloat("_VertexColorMode", 1f);
                _tileMaterial.SetFloat("_VertexColorMode", 1f);
            }
            SetMatColor(_gridMaterial, Color.white);
            SetMatColor(_tileMaterial, Color.white);

            _gridMesh = new Mesh { name = "HubDecor_GridLinesMesh", hideFlags = HideFlags.DontSave };
            _tileMesh = new Mesh { name = "HubDecor_FootprintTileMesh", hideFlags = HideFlags.DontSave };

            var gridGo = new GameObject("GridLines", typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.DontSave };
            gridGo.transform.SetParent(_rootGo.transform, false);
            _gridMeshFilter = gridGo.GetComponent<MeshFilter>();
            _gridMeshFilter.sharedMesh = _gridMesh;
            _gridRenderer = gridGo.GetComponent<MeshRenderer>();
            _gridRenderer.sharedMaterial = _gridMaterial;
            _gridRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _gridRenderer.receiveShadows = false;

            var tileGo = new GameObject("FootprintTiles", typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.DontSave };
            tileGo.transform.SetParent(_rootGo.transform, false);
            _tileMeshFilter = tileGo.GetComponent<MeshFilter>();
            _tileMeshFilter.sharedMesh = _tileMesh;
            _tileRenderer = tileGo.GetComponent<MeshRenderer>();
            _tileRenderer.sharedMaterial = _tileMaterial;
            _tileRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _tileRenderer.receiveShadows = false;
        }

        private void UpdateAnalyticZoneQuads(HubRoomDescriptor roomDescriptor, HubEditorViewState state, string activeZoneId, float activeSliceY)
        {
            int zoneCount = roomDescriptor.Zones.Count;
            while (_zoneQuads.Count < zoneCount)
            {
                int idx = _zoneQuads.Count;
                var go = new GameObject($"AnalyticZoneQuad_{idx}", typeof(MeshFilter), typeof(MeshRenderer))
                {
                    hideFlags = HideFlags.DontSave
                };
                go.transform.SetParent(_rootGo.transform, false);
                var mesh = new Mesh { name = $"HubDecor_ZoneQuadMesh_{idx}", hideFlags = HideFlags.DontSave };
                var mf = go.GetComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = _analyticGridMaterial;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                _zoneQuads.Add(new ZoneQuadEntry
                {
                    Go = go,
                    Filter = mf,
                    Renderer = mr,
                    Mesh = mesh,
                    Mpb = new MaterialPropertyBlock(),
                    LastSliceY = float.NaN
                });
            }

            for (int i = zoneCount; i < _zoneQuads.Count; i++)
                _zoneQuads[i].Go.SetActive(false);

            for (int i = 0; i < zoneCount; i++)
            {
                HubZoneDescriptor zone = roomDescriptor.Zones[i];
                var entry = _zoneQuads[i];
                entry.Go.SetActive(true);
                entry.ZoneId = zone.ZoneId;

                bool isFocused = string.Equals(zone.ZoneId, activeZoneId, StringComparison.OrdinalIgnoreCase);
                entry.IsFocused = isFocused;

                Vector3 min = zone.Bounds.Min.ToUnity();
                Vector3 max = zone.Bounds.Max.ToUnity();
                float sliceY = zone.Orientation == HubZoneOrientation.Volume3D
                    ? Mathf.Clamp(isFocused ? activeSliceY : min.y, min.y, max.y)
                    : min.y;

                bool geomChanged = entry.LastOrientation != zone.Orientation ||
                                   entry.LastMin != min ||
                                   entry.LastMax != max ||
                                   !Mathf.Approximately(entry.LastSliceY, sliceY);
                if (geomChanged)
                {
                    RebuildZoneQuadMesh(entry.Mesh, zone.Orientation, min, max, sliceY);
                    entry.LastOrientation = zone.Orientation;
                    entry.LastMin = min;
                    entry.LastMax = max;
                    entry.LastSliceY = sliceY;
                }

                // Compute UV-space (sizeU, sizeV, focusU, focusV, activeTile, secondaryTile, depthRailU)
                float sizeU, sizeV;
                float focusU, focusV;
                float railU = -1f;
                Vector4 activeRect = Vector4.zero;
                Vector4 secondaryRect = Vector4.zero;
                Color activeColor = _validColor;
                Vector4 activeStyle = new Vector4(0f, 0f, 1f, _unscaledClock);

                HubVec3 focusPos = state.HasMovePreview ? state.MovePreviewPosition : state.GridCursorPosition;
                MapZonePlaneMetrics(zone, min, max, focusPos, out sizeU, out sizeV, out focusU, out focusV);

                if (isFocused && state.TargetKind == HubEditorTargetKind.Zone)
                {
                    railU = Mathf.Clamp(focusU, 0f, sizeU);
                    HubBounds3 cursorBox = HubBounds3.ComputeFootprint(
                        new HubLocalPose(state.GridCursorPosition, state.GridCursorEuler, HubVec3.One),
                        state.GridCursorFootprint,
                        zone.Orientation,
                        0f);

                    if (state.HasMovePreview)
                    {
                        secondaryRect = MapBoundsToZoneUV(zone, min, cursorBox);
                        HubBounds3 previewBox = HubBounds3.ComputeFootprint(
                            new HubLocalPose(state.MovePreviewPosition, state.MovePreviewEuler, HubVec3.One),
                            state.MovePreviewFootprint,
                            zone.Orientation,
                            0f);
                        activeRect = MapBoundsToZoneUV(zone, min, previewBox);
                        bool valid = state.MovePreviewValid;
                        activeColor = valid ? _validColor : _invalidColor;
                        activeStyle = new Vector4(1f, valid ? 0f : 1f, 1f, _unscaledClock);
                    }
                    else
                    {
                        activeRect = MapBoundsToZoneUV(zone, min, cursorBox);
                        bool valid = state.GridCursorValidation.IsValid;
                        activeColor = valid ? _validColor : _invalidColor;
                        activeStyle = new Vector4(1f, valid ? 0f : 1f, 1f, _unscaledClock);
                    }
                }
                else
                {
                    focusU = sizeU * 0.5f;
                    focusV = sizeV * 0.5f;
                }

                float cell = zone.GridCellSize > 0.05f ? zone.GridCellSize : 1.0f;
                bool isFloor = zone.Orientation == HubZoneOrientation.FloorXZ || zone.Orientation == HubZoneOrientation.Volume3D;
                float focusRadius = Mathf.Clamp(Mathf.Max(sizeU, sizeV) * 0.36f, 4.2f, 9.5f);

                entry.CachedActiveStyle = activeStyle;
                var mpb = entry.Mpb;
                mpb.Clear();
                // Keep FloorXZ color crisp & bloom-safe at shallow 2.5D viewing angles while preserving distinct cells
                Color calibratedGrid = isFloor
                    ? new Color(_gridColor.r * 0.72f, _gridColor.g * 0.86f, _gridColor.b * 0.94f, 0.86f)
                    : new Color(_gridColor.r * 0.86f, _gridColor.g * 0.92f, _gridColor.b * 0.96f, 0.92f);
                mpb.SetColor(GridColorId, calibratedGrid);
                mpb.SetColor(WashColorId, new Color(_gridColor.r * 0.16f, _gridColor.g * 0.30f, _gridColor.b * 0.44f, isFloor ? 0.055f : 0.062f));
                mpb.SetVector(GridParamsId, new Vector4(cell, 2f, isFloor ? 1.25f : 1.38f, focusRadius));
                mpb.SetVector(ZoneBoundsId, new Vector4(sizeU, sizeV, focusU, focusV));
                mpb.SetVector(ActiveTileId, activeRect);
                mpb.SetColor(ActiveTileColorId, activeColor);
                mpb.SetVector(ActiveTileStyleId, activeStyle);
                mpb.SetVector(SecondaryTileId, secondaryRect);
                mpb.SetColor(SecondaryTileColorId, new Color(_validColor.r, _validColor.g, _validColor.b, 0.65f));
                mpb.SetVector(ZoneStyleId, new Vector4(isFocused ? 1f : 0f, isFocused ? 1f : 0.18f, isFloor ? 0.058f : 0.052f, railU));
                entry.Renderer.SetPropertyBlock(mpb);
            }
        }

        private static void RebuildZoneQuadMesh(Mesh mesh, HubZoneOrientation orientation, Vector3 min, Vector3 max, float sliceY)
        {
            Vector3 p0, p1, p2, p3;
            if (orientation == HubZoneOrientation.WallXY)
            {
                float z = min.z - 0.055f;
                p0 = new Vector3(min.x, min.y, z);
                p1 = new Vector3(min.x, max.y, z);
                p2 = new Vector3(max.x, max.y, z);
                p3 = new Vector3(max.x, min.y, z);
            }
            else if (orientation == HubZoneOrientation.WallZY)
            {
                float x = min.x + 0.055f;
                p0 = new Vector3(x, min.y, min.z);
                p1 = new Vector3(x, max.y, min.z);
                p2 = new Vector3(x, max.y, max.z);
                p3 = new Vector3(x, min.y, max.z);
            }
            else
            {
                float y = sliceY + 0.055f;
                p0 = new Vector3(min.x, y, min.z);
                p1 = new Vector3(min.x, y, max.z);
                p2 = new Vector3(max.x, y, max.z);
                p3 = new Vector3(max.x, y, min.z);
            }

            mesh.Clear();
            mesh.SetVertices(new[] { p0, p1, p2, p3 });
            mesh.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) });
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            mesh.RecalculateBounds();
        }

        private static void MapZonePlaneMetrics(HubZoneDescriptor zone, Vector3 min, Vector3 max, HubVec3 focusPos, out float sizeU, out float sizeV, out float focusU, out float focusV)
        {
            if (zone.Orientation == HubZoneOrientation.WallXY)
            {
                sizeU = Mathf.Max(0.1f, max.x - min.x);
                sizeV = Mathf.Max(0.1f, max.y - min.y);
                focusU = focusPos.X - min.x;
                focusV = focusPos.Y - min.y;
            }
            else if (zone.Orientation == HubZoneOrientation.WallZY)
            {
                sizeU = Mathf.Max(0.1f, max.z - min.z);
                sizeV = Mathf.Max(0.1f, max.y - min.y);
                focusU = focusPos.Z - min.z;
                focusV = focusPos.Y - min.y;
            }
            else
            {
                sizeU = Mathf.Max(0.1f, max.x - min.x);
                sizeV = Mathf.Max(0.1f, max.z - min.z);
                focusU = focusPos.X - min.x;
                focusV = focusPos.Z - min.z;
            }
        }

        private static Vector4 MapBoundsToZoneUV(HubZoneDescriptor zone, Vector3 min, HubBounds3 box)
        {
            if (zone.Orientation == HubZoneOrientation.WallXY)
                return new Vector4(box.Min.X - min.x, box.Min.Y - min.y, box.Max.X - min.x, box.Max.Y - min.y);
            if (zone.Orientation == HubZoneOrientation.WallZY)
                return new Vector4(box.Min.Z - min.z, box.Min.Y - min.y, box.Max.Z - min.z, box.Max.Y - min.y);
            return new Vector4(box.Min.X - min.x, box.Min.Z - min.z, box.Max.X - min.x, box.Max.Z - min.z);
        }

        private void AppendVolume3DCornerPillars(HubZoneDescriptor zone)
        {
            Vector3 min = zone.Bounds.Min.ToUnity();
            Vector3 max = zone.Bounds.Max.ToUnity();
            if (max.y - min.y <= 0.25f) return;
            Color pillarCol = new Color(_gridColor.r, _gridColor.g, _gridColor.b, 0.35f);
            AddStripXY(new Vector3(min.x, min.y, min.z), new Vector3(min.x, max.y, min.z), 0.036f, pillarCol);
            AddStripXY(new Vector3(max.x, min.y, min.z), new Vector3(max.x, max.y, min.z), 0.036f, pillarCol);
            AddStripXY(new Vector3(min.x, min.y, max.z), new Vector3(min.x, max.y, max.z), 0.036f, pillarCol);
            AddStripXY(new Vector3(max.x, min.y, max.z), new Vector3(max.x, max.y, max.z), 0.036f, pillarCol);
        }

        private void AppendAnalyticTile3DAccent(HubZoneDescriptor zone, HubBounds3 box, Color tileColor, bool isInvalid)
        {
            Color borderCol = new Color(tileColor.r, tileColor.g, tileColor.b, isInvalid ? 0.98f : 0.88f);
            if (zone.Orientation == HubZoneOrientation.WallXY)
            {
                float z = zone.Bounds.Min.Z - 0.082f;
                AddBorderXY(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, z, isInvalid ? 0.058f : 0.040f, borderCol);
                if (isInvalid)
                {
                    AddStripXY(new Vector3(box.Min.X, box.Min.Y, z - 0.004f), new Vector3(box.Max.X, box.Max.Y, z - 0.004f), 0.055f, borderCol);
                    AddStripXY(new Vector3(box.Min.X, box.Max.Y, z - 0.004f), new Vector3(box.Max.X, box.Min.Y, z - 0.004f), 0.055f, borderCol);
                }
                return;
            }
            if (zone.Orientation == HubZoneOrientation.WallZY)
            {
                float x = zone.Bounds.Min.X + 0.082f;
                AddBorderZY(box.Min.Z, box.Min.Y, box.Max.Z, box.Max.Y, x, isInvalid ? 0.058f : 0.040f, borderCol);
                if (isInvalid)
                {
                    AddStripZY(new Vector3(x + 0.004f, box.Min.Y, box.Min.Z), new Vector3(x + 0.004f, box.Max.Y, box.Max.Z), 0.055f, borderCol);
                    AddStripZY(new Vector3(x + 0.004f, box.Max.Y, box.Min.Z), new Vector3(x + 0.004f, box.Min.Y, box.Max.Z), 0.055f, borderCol);
                }
                return;
            }

            float baseY = zone.Orientation == HubZoneOrientation.Volume3D
                ? Mathf.Clamp(box.Min.Y, zone.Bounds.Min.Y, zone.Bounds.Max.Y)
                : zone.Bounds.Min.Y;
            float y = baseY + 0.082f;

            // Crisp lifted outer ring accent on FloorXZ/Volume3D
            AddBorderXZ(box.Min.X, box.Min.Z, box.Max.X, box.Max.Z, y, isInvalid ? 0.072f : 0.048f, borderCol);

            if (isInvalid)
            {
                // Vertical crimson corner beacons + front X so collision stays unmistakable at shallow 2.5D angles
                float beaconH = 0.72f;
                float bw = 0.058f;
                AddStripXY(new Vector3(box.Min.X, y, box.Min.Z), new Vector3(box.Min.X, y + beaconH, box.Min.Z), bw, borderCol);
                AddStripXY(new Vector3(box.Max.X, y, box.Min.Z), new Vector3(box.Max.X, y + beaconH, box.Min.Z), bw, borderCol);
                AddStripXY(new Vector3(box.Min.X, y, box.Max.Z), new Vector3(box.Min.X, y + beaconH, box.Max.Z), bw, borderCol);
                AddStripXY(new Vector3(box.Max.X, y, box.Max.Z), new Vector3(box.Max.X, y + beaconH, box.Max.Z), bw, borderCol);
                AddStripXY(new Vector3(box.Min.X, y + 0.04f, box.Min.Z), new Vector3(box.Max.X, y + beaconH, box.Min.Z), bw * 0.85f, borderCol);
                AddStripXY(new Vector3(box.Min.X, y + beaconH, box.Min.Z), new Vector3(box.Max.X, y + 0.04f, box.Min.Z), bw * 0.85f, borderCol);
            }
            else
            {
                // Subtle short corner anchor ticks (0.18m high) showing crisp valid snap lock
                float tickH = 0.18f;
                float tw = 0.036f;
                Color tickCol = new Color(tileColor.r, tileColor.g, tileColor.b, 0.78f);
                AddStripXY(new Vector3(box.Min.X, y, box.Min.Z), new Vector3(box.Min.X, y + tickH, box.Min.Z), tw, tickCol);
                AddStripXY(new Vector3(box.Max.X, y, box.Min.Z), new Vector3(box.Max.X, y + tickH, box.Min.Z), tw, tickCol);
                AddStripXY(new Vector3(box.Min.X, y, box.Max.Z), new Vector3(box.Min.X, y + tickH, box.Max.Z), tw, tickCol);
                AddStripXY(new Vector3(box.Max.X, y, box.Max.Z), new Vector3(box.Max.X, y + tickH, box.Max.Z), tw, tickCol);
            }
        }

        private void AppendZoneGridProcedural(HubZoneDescriptor zone, bool isFocused, float activeSliceY)
        {
            float cell = zone.GridCellSize > 0.05f ? zone.GridCellSize : 1.0f;
            float alphaMul = isFocused ? 1.0f : 0.16f;
            bool isFloor = zone.Orientation == HubZoneOrientation.FloorXZ || zone.Orientation == HubZoneOrientation.Volume3D;
            float floorBoost = (isFocused && isFloor) ? 1.35f : 1.0f;

            Color wash = new Color(_gridColor.r, _gridColor.g, _gridColor.b, Mathf.Clamp01((isFloor ? 0.11f : 0.075f) * alphaMul));
            Color minorLine = new Color(_gridColor.r, _gridColor.g, _gridColor.b, Mathf.Clamp01(0.38f * alphaMul * floorBoost));
            Color majorLine = new Color(_gridColor.r, _gridColor.g, _gridColor.b, Mathf.Clamp01(0.62f * alphaMul * floorBoost));
            Color borderCol = new Color(_gridColor.r, _gridColor.g, _gridColor.b, Mathf.Clamp01(0.88f * alphaMul * floorBoost));

            float minorW = isFocused ? (isFloor ? 0.044f : 0.030f) : 0.020f;
            float majorW = isFocused ? (isFloor ? 0.068f : 0.048f) : 0.028f;
            float borderW = isFocused ? (isFloor ? 0.095f : 0.068f) : 0.038f;

            Vector3 min = zone.Bounds.Min.ToUnity();
            Vector3 max = zone.Bounds.Max.ToUnity();

            if (zone.Orientation == HubZoneOrientation.WallXY)
            {
                float z = min.z - 0.06f;
                AddQuadXY(min.x, min.y, max.x, max.y, z, wash);
                int xSteps = Mathf.Clamp(Mathf.RoundToInt((max.x - min.x) / cell), 1, 128);
                for (int i = 1; i < xSteps; i++)
                {
                    float x = min.x + i * cell;
                    if (x >= max.x - 0.01f) break;
                    bool major = (i % 2) == 0;
                    AddStripXY(new Vector3(x, min.y, z - 0.004f), new Vector3(x, max.y, z - 0.004f), major ? majorW : minorW, major ? majorLine : minorLine);
                }
                int ySteps = Mathf.Clamp(Mathf.RoundToInt((max.y - min.y) / cell), 1, 128);
                for (int j = 1; j < ySteps; j++)
                {
                    float y = min.y + j * cell;
                    if (y >= max.y - 0.01f) break;
                    bool major = (j % 2) == 0;
                    AddStripXY(new Vector3(min.x, y, z - 0.004f), new Vector3(max.x, y, z - 0.004f), major ? majorW : minorW, major ? majorLine : minorLine);
                }
                AddBorderXY(min.x, min.y, max.x, max.y, z - 0.008f, borderW, borderCol);
                return;
            }

            if (zone.Orientation == HubZoneOrientation.WallZY)
            {
                float x = min.x + 0.06f;
                AddQuadZY(min.z, min.y, max.z, max.y, x, wash);
                int zSteps = Mathf.Clamp(Mathf.RoundToInt((max.z - min.z) / cell), 1, 128);
                for (int i = 1; i < zSteps; i++)
                {
                    float zv = min.z + i * cell;
                    if (zv >= max.z - 0.01f) break;
                    bool major = (i % 2) == 0;
                    AddStripZY(new Vector3(x + 0.004f, min.y, zv), new Vector3(x + 0.004f, max.y, zv), major ? majorW : minorW, major ? majorLine : minorLine);
                }
                int ySteps = Mathf.Clamp(Mathf.RoundToInt((max.y - min.y) / cell), 1, 128);
                for (int j = 1; j < ySteps; j++)
                {
                    float y = min.y + j * cell;
                    if (y >= max.y - 0.01f) break;
                    bool major = (j % 2) == 0;
                    AddStripZY(new Vector3(x + 0.004f, y, min.z), new Vector3(x + 0.004f, y, max.z), major ? majorW : minorW, major ? majorLine : minorLine);
                }
                AddBorderZY(min.z, min.y, max.z, max.y, x + 0.008f, borderW, borderCol);
                return;
            }

            {
                float sliceBaseY = zone.Orientation == HubZoneOrientation.Volume3D
                    ? Mathf.Clamp(activeSliceY, min.y, max.y)
                    : min.y;
                float y = sliceBaseY + 0.06f;
                AddQuadXZ(min.x, min.z, max.x, max.z, y, wash);
                int xSteps = Mathf.Clamp(Mathf.RoundToInt((max.x - min.x) / cell), 1, 128);
                for (int i = 1; i < xSteps; i++)
                {
                    float x = min.x + i * cell;
                    if (x >= max.x - 0.01f) break;
                    bool major = (i % 2) == 0;
                    AddStripXZ(new Vector3(x, y + 0.004f, min.z), new Vector3(x, y + 0.004f, max.z), major ? majorW : minorW, major ? majorLine : minorLine);
                }
                int zSteps = Mathf.Clamp(Mathf.RoundToInt((max.z - min.z) / cell), 1, 128);
                for (int j = 1; j < zSteps; j++)
                {
                    float zv = min.z + j * cell;
                    if (zv >= max.z - 0.01f) break;
                    bool major = (j % 2) == 0;
                    AddStripXZ(new Vector3(min.x, y + 0.004f, zv), new Vector3(max.x, y + 0.004f, zv), major ? majorW : minorW, major ? majorLine : minorLine);
                }
                AddBorderXZ(min.x, min.z, max.x, max.z, y + 0.008f, borderW, borderCol);
                if (zone.Orientation == HubZoneOrientation.Volume3D && isFocused)
                    AppendVolume3DCornerPillars(zone);
            }
        }

        private void AppendDepthGuideRail(HubZoneDescriptor zone, HubVec3 activePos, bool invalid)
        {
            Color railCol = invalid
                ? new Color(_invalidColor.r, _invalidColor.g, _invalidColor.b, 0.72f)
                : new Color(_validColor.r, _validColor.g, _validColor.b, 0.68f);
            Color tickCol = invalid
                ? new Color(_invalidColor.r, _invalidColor.g, _invalidColor.b, 0.90f)
                : new Color(0.95f, 0.98f, 1.0f, 0.85f);

            float cell = zone.GridCellSize > 0.05f ? zone.GridCellSize : 0.8f;
            Vector3 min = zone.Bounds.Min.ToUnity();
            Vector3 max = zone.Bounds.Max.ToUnity();

            if (zone.Orientation == HubZoneOrientation.FloorXZ || zone.Orientation == HubZoneOrientation.Volume3D)
            {
                float sliceY = zone.Orientation == HubZoneOrientation.Volume3D
                    ? Mathf.Clamp(activePos.Y, min.y, max.y)
                    : min.y;
                float y = sliceY + 0.082f;
                float x = Mathf.Clamp(activePos.X, min.x, max.x);
                AddStripXZ(new Vector3(x, y, min.z), new Vector3(x, y, max.z), 0.075f, railCol);

                int zSteps = Mathf.Clamp(Mathf.RoundToInt((max.z - min.z) / cell), 1, 64);
                for (int j = 0; j <= zSteps; j++)
                {
                    float zv = min.z + j * cell;
                    if (zv > max.z + 0.01f) break;
                    bool isCurrentRow = Mathf.Abs(zv - activePos.Z) < cell * 0.35f;
                    float tickHalf = isCurrentRow ? 0.30f : 0.16f;
                    AddStripXZ(
                        new Vector3(x - tickHalf, y + 0.003f, zv),
                        new Vector3(x + tickHalf, y + 0.003f, zv),
                        isCurrentRow ? 0.090f : 0.048f,
                        isCurrentRow ? tickCol : railCol);
                }

                if (zone.Orientation == HubZoneOrientation.Volume3D && max.y - min.y > 0.25f)
                {
                    float z = Mathf.Clamp(activePos.Z, min.z, max.z);
                    AddStripXY(new Vector3(x, min.y, z), new Vector3(x, max.y, z), 0.052f, railCol);
                }
            }
            else if (zone.Orientation == HubZoneOrientation.WallXY)
            {
                float z = min.z - 0.078f;
                float x = Mathf.Clamp(activePos.X, min.x, max.x);
                AddStripXY(new Vector3(x, min.y, z), new Vector3(x, max.y, z), 0.048f, railCol);
            }
        }

        private void AppendFootprintOnZone(
            HubZoneDescriptor zone,
            HubBounds3 box,
            Color fillColor,
            Color borderColor,
            float borderWidth,
            bool drawCross,
            float extraLift)
        {
            if (zone.Orientation == HubZoneOrientation.WallXY)
            {
                float z = zone.Bounds.Min.Z - 0.06f - extraLift;
                AddQuadXY(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, z, fillColor);
                AddBorderXY(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y, z - 0.004f, borderWidth, borderColor);
                if (drawCross)
                {
                    AddStripXY(new Vector3(box.Min.X, box.Min.Y, z - 0.006f), new Vector3(box.Max.X, box.Max.Y, z - 0.006f), borderWidth * 0.78f, borderColor);
                    AddStripXY(new Vector3(box.Min.X, box.Max.Y, z - 0.006f), new Vector3(box.Max.X, box.Min.Y, z - 0.006f), borderWidth * 0.78f, borderColor);
                }
                return;
            }

            if (zone.Orientation == HubZoneOrientation.WallZY)
            {
                float x = zone.Bounds.Min.X + 0.06f + extraLift;
                AddQuadZY(box.Min.Z, box.Min.Y, box.Max.Z, box.Max.Y, x, fillColor);
                AddBorderZY(box.Min.Z, box.Min.Y, box.Max.Z, box.Max.Y, x + 0.004f, borderWidth, borderColor);
                if (drawCross)
                {
                    AddStripZY(new Vector3(x + 0.006f, box.Min.Y, box.Min.Z), new Vector3(x + 0.006f, box.Max.Y, box.Max.Z), borderWidth * 0.78f, borderColor);
                    AddStripZY(new Vector3(x + 0.006f, box.Max.Y, box.Min.Z), new Vector3(x + 0.006f, box.Min.Y, box.Max.Z), borderWidth * 0.78f, borderColor);
                }
                return;
            }

            {
                float baseY = zone.Orientation == HubZoneOrientation.Volume3D
                    ? Mathf.Clamp(box.Min.Y, zone.Bounds.Min.Y, zone.Bounds.Max.Y)
                    : zone.Bounds.Min.Y;
                float y = baseY + 0.06f + extraLift;
                AddQuadXZ(box.Min.X, box.Min.Z, box.Max.X, box.Max.Z, y, fillColor);
                AddBorderXZ(box.Min.X, box.Min.Z, box.Max.X, box.Max.Z, y + 0.004f, borderWidth * 1.25f, borderColor);
                if (drawCross)
                {
                    AddStripXZ(new Vector3(box.Min.X, y + 0.006f, box.Min.Z), new Vector3(box.Max.X, y + 0.006f, box.Max.Z), borderWidth * 1.05f, borderColor);
                    AddStripXZ(new Vector3(box.Min.X, y + 0.006f, box.Max.Z), new Vector3(box.Max.X, y + 0.006f, box.Min.Z), borderWidth * 1.05f, borderColor);
                    float beaconH = 0.72f;
                    float bw = 0.058f;
                    AddStripXY(new Vector3(box.Min.X, y, box.Min.Z), new Vector3(box.Min.X, y + beaconH, box.Min.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Max.X, y, box.Min.Z), new Vector3(box.Max.X, y + beaconH, box.Min.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Min.X, y, box.Max.Z), new Vector3(box.Min.X, y + beaconH, box.Max.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Max.X, y, box.Max.Z), new Vector3(box.Max.X, y + beaconH, box.Max.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Min.X, y + 0.04f, box.Min.Z), new Vector3(box.Max.X, y + beaconH, box.Min.Z), bw * 0.85f, borderColor);
                    AddStripXY(new Vector3(box.Min.X, y + beaconH, box.Min.Z), new Vector3(box.Max.X, y + 0.04f, box.Min.Z), bw * 0.85f, borderColor);
                }
            }
        }

        private void ClearBuffers()
        {
            _verts.Clear();
            _colors.Clear();
            _tris.Clear();
        }

        private void CommitBuffersToMesh(Mesh mesh)
        {
            if (mesh == null) return;
            mesh.Clear();
            if (_verts.Count == 0) return;
            mesh.SetVertices(_verts);
            mesh.SetColors(_colors);
            mesh.SetTriangles(_tris, 0);
            mesh.RecalculateBounds();
        }

        private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col)
        {
            int idx = _verts.Count;
            _verts.Add(a); _verts.Add(b); _verts.Add(c); _verts.Add(d);
            _colors.Add(col); _colors.Add(col); _colors.Add(col); _colors.Add(col);
            _tris.Add(idx); _tris.Add(idx + 1); _tris.Add(idx + 2);
            _tris.Add(idx); _tris.Add(idx + 2); _tris.Add(idx + 3);
        }

        private void AddQuadXZ(float x0, float z0, float x1, float z1, float y, Color col) =>
            AddQuad(new Vector3(x0, y, z0), new Vector3(x0, y, z1), new Vector3(x1, y, z1), new Vector3(x1, y, z0), col);

        private void AddQuadXY(float x0, float y0, float x1, float y1, float z, Color col) =>
            AddQuad(new Vector3(x0, y0, z), new Vector3(x0, y1, z), new Vector3(x1, y1, z), new Vector3(x1, y0, z), col);

        private void AddQuadZY(float z0, float y0, float z1, float y1, float x, Color col) =>
            AddQuad(new Vector3(x, y0, z0), new Vector3(x, y1, z0), new Vector3(x, y1, z1), new Vector3(x, y0, z1), col);

        private void AddStripXZ(Vector3 a, Vector3 b, float width, Color col)
        {
            Vector3 d = b - a;
            float len = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            if (len < 1e-4f) return;
            float hw = width * 0.5f;
            Vector3 perp = new Vector3(-d.z / len * hw, 0f, d.x / len * hw);
            AddQuad(a - perp, b - perp, b + perp, a + perp, col);
        }

        private void AddStripXY(Vector3 a, Vector3 b, float width, Color col)
        {
            Vector3 d = b - a;
            float len = Mathf.Sqrt(d.x * d.x + d.y * d.y);
            if (len < 1e-4f) return;
            float hw = width * 0.5f;
            Vector3 perp = new Vector3(-d.y / len * hw, d.x / len * hw, 0f);
            AddQuad(a - perp, b - perp, b + perp, a + perp, col);
        }

        private void AddStripZY(Vector3 a, Vector3 b, float width, Color col)
        {
            Vector3 d = b - a;
            float len = Mathf.Sqrt(d.z * d.z + d.y * d.y);
            if (len < 1e-4f) return;
            float hw = width * 0.5f;
            Vector3 perp = new Vector3(0f, d.z / len * hw, -d.y / len * hw);
            AddQuad(a - perp, b - perp, b + perp, a + perp, col);
        }

        private void AddBorderXZ(float x0, float z0, float x1, float z1, float y, float w, Color col)
        {
            AddStripXZ(new Vector3(x0, y, z0), new Vector3(x1, y, z0), w, col);
            AddStripXZ(new Vector3(x0, y, z1), new Vector3(x1, y, z1), w, col);
            AddStripXZ(new Vector3(x0, y, z0), new Vector3(x0, y, z1), w, col);
            AddStripXZ(new Vector3(x1, y, z0), new Vector3(x1, y, z1), w, col);
        }

        private void AddBorderXY(float x0, float y0, float x1, float y1, float z, float w, Color col)
        {
            AddStripXY(new Vector3(x0, y0, z), new Vector3(x1, y0, z), w, col);
            AddStripXY(new Vector3(x0, y1, z), new Vector3(x1, y1, z), w, col);
            AddStripXY(new Vector3(x0, y0, z), new Vector3(x0, y1, z), w, col);
            AddStripXY(new Vector3(x1, y0, z), new Vector3(x1, y1, z), w, col);
        }

        private void AddBorderZY(float z0, float y0, float z1, float y1, float x, float w, Color col)
        {
            AddStripZY(new Vector3(x, y0, z0), new Vector3(x, y0, z1), w, col);
            AddStripZY(new Vector3(x, y1, z0), new Vector3(x, y1, z1), w, col);
            AddStripZY(new Vector3(x, y0, z0), new Vector3(x, y1, z0), w, col);
            AddStripZY(new Vector3(x, y0, z1), new Vector3(x, y1, z1), w, col);
        }

        private void ApplyTilePulse(float alphaMul)
        {
            if (_tileMaterial != null)
                SetMatColor(_tileMaterial, new Color(1f, 1f, 1f, Mathf.Clamp01(alphaMul)));

            if (_useAnalyticShader)
            {
                for (int i = 0; i < _zoneQuads.Count; i++)
                {
                    var entry = _zoneQuads[i];
                    if (!entry.IsFocused || entry.Renderer == null || !entry.Go.activeSelf)
                        continue;
                    Vector4 style = entry.CachedActiveStyle;
                    style.z = Mathf.Clamp01(alphaMul);
                    style.w = _unscaledClock;
                    entry.CachedActiveStyle = style;
                    entry.Mpb.SetVector(ActiveTileStyleId, style);
                    entry.Renderer.SetPropertyBlock(entry.Mpb);
                }
            }
        }

        private static void SetMatColor(Material mat, Color c)
        {
            if (mat == null) return;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }

    /// <summary>
    /// Non-destructive live selection highlighter for any mounted 2D/2.5D/3D prop <see cref="GameObject"/>.
    /// Applies a subtle pulsing highlight via <see cref="MaterialPropertyBlock"/> (never mutating shared materials,
    /// cleanly clearing MPB back to null when the renderer originally had no MPB so SRP Batcher resumes)
    /// plus a zero-GC cached 3D corner-bracket wireframe bounding box with a subtle ground anchor halo.
    /// </summary>
    public sealed class DefaultHubSelectionHighlighter : IHubSelectionHighlighterRefreshable
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private sealed class RendererBackup
        {
            public Renderer Renderer;
            public SpriteRenderer SpriteRenderer;
            public Color OriginalSpriteColor;
            public int MaterialSlotCount;
            public bool[] OriginalSlotHadMpb;
            public MaterialPropertyBlock[] OriginalSlotBlocks;
            public bool[] SlotHasEmission;
            public Color[] SlotBaseEmission;
            public bool[] SlotHasBaseColor;
            public Color[] SlotBaseColor;
            public bool[] SlotHasLegacyColor;
            public Color[] SlotLegacyColor;
        }

        private readonly List<RendererBackup> _backups = new List<RendererBackup>(8);
        private readonly MaterialPropertyBlock _workBlock = new MaterialPropertyBlock();
        private readonly MaterialPropertyBlock _rendererLevelScratch = new MaterialPropertyBlock();

        // Pooled scratch buffers for zero-GC Tick() bounds & mesh rebuilds (F2)
        private readonly List<Renderer> _scratchRenderers = new List<Renderer>(16);
        private readonly List<Vector3> _scratchVerts = new List<Vector3>(512);
        private readonly List<int> _scratchTris = new List<int>(768);

        private GameObject _currentTarget;
        private Color _accentColor = new Color(0.16f, 0.92f, 0.72f, 1f);
        private bool _isInvalidPreview;
        private float _pulseTime;
        private bool _disposed;

        private GameObject _boxGo;
        private MeshFilter _boxMeshFilter;
        private MeshRenderer _boxRenderer;
        private Mesh _boxMesh;
        private Material _boxMaterial;

        private bool _hasLastBoxBounds;
        private Vector3 _lastBoxCenter;
        private Vector3 _lastBoxExtents;

        public GameObject CurrentTarget => _currentTarget;
        public bool IsHighlighting => _currentTarget != null && _boxGo != null && _boxGo.activeSelf;
        public int HighlightedRendererCount => _backups.Count;
        public int BoxMeshRebuildCount { get; private set; }

        private bool _suspendedForExternalUpdate;

        public void HighlightTarget(GameObject mountedInstance, Color accentColor, bool isInvalidPreview)
        {
            if (_disposed || mountedInstance == null)
            {
                Clear();
                return;
            }

            Color effectiveAccent = isInvalidPreview ? new Color(0.98f, 0.24f, 0.32f, 1f) : accentColor;
            bool targetChanged = !ReferenceEquals(_currentTarget, mountedInstance);

            if (targetChanged || _suspendedForExternalUpdate)
            {
                if (targetChanged)
                {
                    RestoreRenderers();
                    _hasLastBoxBounds = false;
                }
                _suspendedForExternalUpdate = false;
                _currentTarget = mountedInstance;
                CaptureRenderers(mountedInstance);
            }

            _accentColor = effectiveAccent;
            _isInvalidPreview = isInvalidPreview;
            RebuildCornerBracketBox(mountedInstance, force: false);
            ApplyHighlightPulse(0.85f);
        }

        public void PrepareForExternalVisualChange(GameObject mountedInstance)
        {
            if (_disposed || mountedInstance == null || !ReferenceEquals(_currentTarget, mountedInstance))
                return;

            RestoreRenderers();
            _suspendedForExternalUpdate = true;
        }

        public void RefreshTargetBaseline(GameObject mountedInstance)
        {
            if (_disposed || mountedInstance == null || !ReferenceEquals(_currentTarget, mountedInstance))
                return;

            if (!_suspendedForExternalUpdate)
                RestoreRenderers();
            _suspendedForExternalUpdate = false;
            CaptureRenderers(mountedInstance);
            RebuildCornerBracketBox(mountedInstance, force: false);
            ApplyHighlightPulse(0.85f);
        }

        public void Clear()
        {
            RestoreRenderers();
            _currentTarget = null;
            _suspendedForExternalUpdate = false;
            _isInvalidPreview = false;
            _hasLastBoxBounds = false;
            if (_boxGo != null)
                _boxGo.SetActive(false);
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (_disposed || _currentTarget == null)
                return;

            // Dirty-checked: 0 GC & 0 GPU mesh uploads when target bounds are stationary (F2)
            RebuildCornerBracketBox(_currentTarget, force: false);

            float speed = _isInvalidPreview ? 7.0f : 3.6f;
            _pulseTime += Mathf.Min(unscaledDeltaTime, 0.05f) * speed;
            float pulse = Mathf.Lerp(0.55f, 1.0f, 0.5f + 0.5f * Mathf.Sin(_pulseTime));
            ApplyHighlightPulse(pulse);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            RestoreRenderers();
            _currentTarget = null;
            _hasLastBoxBounds = false;
            DestroySafe(_boxGo);
            DestroySafe(_boxMesh);
            DestroySafe(_boxMaterial);
            _boxGo = null;
            _boxMeshFilter = null;
            _boxRenderer = null;
            _boxMesh = null;
            _boxMaterial = null;
        }

        private void CaptureRenderers(GameObject root)
        {
            _backups.Clear();
            _scratchRenderers.Clear();
            CollectOwnedRenderers(root.transform, root.transform, _scratchRenderers);
            for (int i = 0; i < _scratchRenderers.Count; i++)
            {
                Renderer r = _scratchRenderers[i];
                if (r == null) continue;

                var backup = new RendererBackup
                {
                    Renderer = r,
                    SpriteRenderer = r as SpriteRenderer
                };

                if (backup.SpriteRenderer != null)
                {
                    backup.OriginalSpriteColor = backup.SpriteRenderer.color;
                }
                else
                {
                    Material[] mats = r.sharedMaterials;
                    int slotCount = mats != null && mats.Length > 0 ? mats.Length : 1;
                    backup.MaterialSlotCount = slotCount;
                    backup.OriginalSlotHadMpb = new bool[slotCount];
                    backup.OriginalSlotBlocks = new MaterialPropertyBlock[slotCount];
                    backup.SlotHasEmission = new bool[slotCount];
                    backup.SlotBaseEmission = new Color[slotCount];
                    backup.SlotHasBaseColor = new bool[slotCount];
                    backup.SlotBaseColor = new Color[slotCount];
                    backup.SlotHasLegacyColor = new bool[slotCount];
                    backup.SlotLegacyColor = new Color[slotCount];

                    // Read renderer-level MPB strictly read-only; highlighting writes exclusively to per-material
                    // slot blocks so renderer-level external keys (I17) are NEVER mutated and no-MPB renderers
                    // return cleanly to HasPropertyBlock()==false on Clear() (I07).
                    _rendererLevelScratch.Clear();
                    bool hasRendererBlock = r.HasPropertyBlock();
                    if (hasRendererBlock)
                        r.GetPropertyBlock(_rendererLevelScratch);

                    for (int m = 0; m < slotCount; m++)
                    {
                        var slotBlock = new MaterialPropertyBlock();
                        r.GetPropertyBlock(slotBlock, m);
                        bool hadSlot = !slotBlock.isEmpty;
                        backup.OriginalSlotHadMpb[m] = hadSlot;
                        if (hadSlot)
                            backup.OriginalSlotBlocks[m] = slotBlock;

                        Material sm = mats != null && m < mats.Length ? mats[m] : r.sharedMaterial;
                        if (sm == null) continue;

                        if (sm.HasProperty(EmissionColorId))
                        {
                            backup.SlotHasEmission[m] = true;
                            Color c = sm.GetColor(EmissionColorId);
                            if (hasRendererBlock && HasMpbColorKey(_rendererLevelScratch, EmissionColorId))
                                c = ReadOrFallbackColor(_rendererLevelScratch, EmissionColorId, c);
                            if (hadSlot && HasMpbColorKey(slotBlock, EmissionColorId))
                                c = ReadOrFallbackColor(slotBlock, EmissionColorId, c);
                            backup.SlotBaseEmission[m] = c;
                        }

                        if (sm.HasProperty(BaseColorId))
                        {
                            backup.SlotHasBaseColor[m] = true;
                            Color c = sm.GetColor(BaseColorId);
                            if (hasRendererBlock && HasMpbColorKey(_rendererLevelScratch, BaseColorId))
                                c = ReadOrFallbackColor(_rendererLevelScratch, BaseColorId, c);
                            if (hadSlot && HasMpbColorKey(slotBlock, BaseColorId))
                                c = ReadOrFallbackColor(slotBlock, BaseColorId, c);
                            backup.SlotBaseColor[m] = c;
                        }

                        if (sm.HasProperty(ColorId))
                        {
                            backup.SlotHasLegacyColor[m] = true;
                            Color c = sm.GetColor(ColorId);
                            if (hasRendererBlock && HasMpbColorKey(_rendererLevelScratch, ColorId))
                                c = ReadOrFallbackColor(_rendererLevelScratch, ColorId, c);
                            if (hadSlot && HasMpbColorKey(slotBlock, ColorId))
                                c = ReadOrFallbackColor(slotBlock, ColorId, c);
                            backup.SlotLegacyColor[m] = c;
                        }
                    }
                }

                _backups.Add(backup);
            }
        }

        private static bool HasMpbColorKey(MaterialPropertyBlock block, int propId) =>
            block != null && (block.HasColor(propId) || block.HasVector(propId));

        private static void CollectOwnedRenderers(Transform root, Transform current, List<Renderer> output)
        {
            if (current == null)
                return;
            if (current != root && current.GetComponent<HubDecorationPoseRootMarker>() != null)
                return;
            var r = current.GetComponent<Renderer>();
            if (r != null)
                output.Add(r);
            for (int i = 0; i < current.childCount; i++)
                CollectOwnedRenderers(root, current.GetChild(i), output);
        }

        private static Color ReadOrFallbackColor(MaterialPropertyBlock block, int propId, Color fallback)
        {
            if (block != null && (block.HasColor(propId) || block.HasVector(propId)))
                return block.GetColor(propId);
            return fallback;
        }

        private void RestoreRenderers()
        {
            for (int i = 0; i < _backups.Count; i++)
            {
                var b = _backups[i];
                if (b.Renderer == null) continue;
                if (b.SpriteRenderer != null)
                {
                    b.SpriteRenderer.color = b.OriginalSpriteColor;
                    continue;
                }

                // Restore ONLY per-material slot blocks: null for slots that originally had no slot block
                // (so no-MPB renderers return cleanly to HasPropertyBlock()==false and future sharedMaterial
                // changes are never shadowed, I07), while renderer-level external MPB keys stay untouched (I17).
                for (int m = 0; m < b.MaterialSlotCount; m++)
                {
                    if (b.OriginalSlotHadMpb != null && m < b.OriginalSlotHadMpb.Length && b.OriginalSlotHadMpb[m])
                        b.Renderer.SetPropertyBlock(b.OriginalSlotBlocks[m], m);
                    else
                        b.Renderer.SetPropertyBlock(null, m);
                }
            }
            _backups.Clear();
        }

        private void ApplyHighlightPulse(float pulse)
        {
            if (_suspendedForExternalUpdate)
                return;

            float rimBoost = Mathf.Lerp(0.18f, 0.42f, pulse);
            float tintMix = Mathf.Lerp(0.10f, 0.24f, pulse);

            for (int i = 0; i < _backups.Count; i++)
            {
                var b = _backups[i];
                if (b.Renderer == null) continue;

                if (b.SpriteRenderer != null)
                {
                    b.SpriteRenderer.color = Color.Lerp(b.OriginalSpriteColor, _accentColor, tintMix);
                    continue;
                }

                for (int m = 0; m < b.MaterialSlotCount; m++)
                {
                    _workBlock.Clear();
                    if (b.OriginalSlotHadMpb != null && m < b.OriginalSlotHadMpb.Length && b.OriginalSlotHadMpb[m])
                        b.Renderer.GetPropertyBlock(_workBlock, m);
                    else if (b.Renderer.HasPropertyBlock())
                        b.Renderer.GetPropertyBlock(_workBlock);

                    if (b.SlotHasEmission[m])
                        _workBlock.SetColor(EmissionColorId, b.SlotBaseEmission[m] + _accentColor * rimBoost);
                    if (b.SlotHasBaseColor[m])
                        _workBlock.SetColor(BaseColorId, Color.Lerp(b.SlotBaseColor[m], _accentColor, tintMix));
                    else if (b.SlotHasLegacyColor[m])
                        _workBlock.SetColor(ColorId, Color.Lerp(b.SlotLegacyColor[m], _accentColor, tintMix));

                    b.Renderer.SetPropertyBlock(_workBlock, m);
                }
            }

            if (_boxMaterial != null)
            {
                Color boxCol = _accentColor;
                boxCol.a = Mathf.Lerp(0.72f, 1.0f, pulse);
                if (_boxMaterial.HasProperty(BaseColorId)) _boxMaterial.SetColor(BaseColorId, boxCol);
                if (_boxMaterial.HasProperty(ColorId)) _boxMaterial.SetColor(ColorId, boxCol);
            }
        }

        private void EnsureBoxObjects()
        {
            if (_boxGo != null) return;
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) return;

            _boxGo = new GameObject("[HubDecoration] SelectionBracketBox") { hideFlags = HideFlags.DontSave };
            _boxMaterial = new Material(sh) { name = "HubDecor_SelectionBoxMat", hideFlags = HideFlags.DontSave, renderQueue = 3115 };
            _boxMesh = new Mesh { name = "HubDecor_SelectionBoxMesh", hideFlags = HideFlags.DontSave };

            _boxMeshFilter = _boxGo.AddComponent<MeshFilter>();
            _boxMeshFilter.sharedMesh = _boxMesh;
            _boxRenderer = _boxGo.AddComponent<MeshRenderer>();
            _boxRenderer.sharedMaterial = _boxMaterial;
            _boxRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _boxRenderer.receiveShadows = false;
        }

        private void RebuildCornerBracketBox(GameObject root, bool force)
        {
            if (root == null) return;
            EnsureBoxObjects();
            if (_boxGo == null || _boxMesh == null) return;

            _scratchRenderers.Clear();
            CollectOwnedRenderers(root.transform, root.transform, _scratchRenderers);
            Bounds bounds = default;
            bool hasBounds = false;
            for (int i = 0; i < _scratchRenderers.Count; i++)
            {
                var r = _scratchRenderers[i];
                if (r == null || !r.enabled) continue;
                if (!hasBounds)
                {
                    bounds = r.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(r.bounds);
                }
            }

            if (!hasBounds)
                bounds = new Bounds(root.transform.position + Vector3.up * 0.6f, new Vector3(0.9f, 1.2f, 0.9f));

            bounds.Expand(0.14f);
            Vector3 size = bounds.size;
            size.x = Mathf.Max(0.45f, size.x);
            size.y = Mathf.Max(0.45f, size.y);
            size.z = Mathf.Max(0.30f, size.z);
            bounds.size = size;

            if (!_boxGo.activeSelf)
                _boxGo.SetActive(true);

            bool centerChanged = !_hasLastBoxBounds || (bounds.center - _lastBoxCenter).sqrMagnitude > 1e-6f;
            bool extentsChanged = !_hasLastBoxBounds || (bounds.extents - _lastBoxExtents).sqrMagnitude > 1e-6f;

            if (centerChanged || force)
            {
                _boxGo.transform.position = bounds.center;
                _boxGo.transform.rotation = Quaternion.identity;
                _boxGo.transform.localScale = Vector3.one;
                _lastBoxCenter = bounds.center;
            }

            if (extentsChanged || force)
            {
                BuildCornerBracketMesh(_boxMesh, bounds.extents);
                _lastBoxExtents = bounds.extents;
                _hasLastBoxBounds = true;
                BoxMeshRebuildCount++;
            }
        }

        private void BuildCornerBracketMesh(Mesh mesh, Vector3 ext)
        {
            _scratchVerts.Clear();
            _scratchTris.Clear();

            float armX = Mathf.Min(ext.x * 0.45f, 0.34f);
            float armY = Mathf.Min(ext.y * 0.45f, 0.34f);
            float armZ = Mathf.Min(ext.z * 0.45f, 0.30f);
            float thick = 0.042f;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 corner = new Vector3(sx * ext.x, sy * ext.y, sz * ext.z);
                        AddBeam(_scratchVerts, _scratchTris, corner, corner + new Vector3(-sx * armX, 0f, 0f), thick);
                        AddBeam(_scratchVerts, _scratchTris, corner, corner + new Vector3(0f, -sy * armY, 0f), thick);
                        AddBeam(_scratchVerts, _scratchTris, corner, corner + new Vector3(0f, 0f, -sz * armZ), thick);
                    }
                }
            }

            // Subtle base grounding frame at bottom face so selected prop feels firmly anchored to the surface
            float by = -ext.y + 0.025f;
            float baseThick = 0.026f;
            Vector3 b0 = new Vector3(-ext.x, by, -ext.z);
            Vector3 b1 = new Vector3(ext.x, by, -ext.z);
            Vector3 b2 = new Vector3(ext.x, by, ext.z);
            Vector3 b3 = new Vector3(-ext.x, by, ext.z);
            AddBeam(_scratchVerts, _scratchTris, b0, b1, baseThick);
            AddBeam(_scratchVerts, _scratchTris, b1, b2, baseThick);
            AddBeam(_scratchVerts, _scratchTris, b2, b3, baseThick);
            AddBeam(_scratchVerts, _scratchTris, b3, b0, baseThick);

            mesh.Clear();
            mesh.SetVertices(_scratchVerts);
            mesh.SetTriangles(_scratchTris, 0);
            mesh.RecalculateBounds();
        }

        private static void AddBeam(List<Vector3> verts, List<int> tris, Vector3 a, Vector3 b, float thickness)
        {
            Vector3 dir = b - a;
            float len = dir.magnitude;
            if (len < 1e-4f) return;
            dir /= len;

            Vector3 up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
            Vector3 side1 = Vector3.Cross(dir, up).normalized * (thickness * 0.5f);
            Vector3 side2 = Vector3.Cross(dir, side1).normalized * (thickness * 0.5f);

            AddQuad(verts, tris, a - side1, b - side1, b + side1, a + side1);
            AddQuad(verts, tris, a - side2, b - side2, b + side2, a + side2);
        }

        private static void AddQuad(List<Vector3> verts, List<int> tris, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
        {
            int idx = verts.Count;
            verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
