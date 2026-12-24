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
    /// Batched vertex-colored procedural mesh grid visualizer supporting <see cref="HubZoneOrientation.FloorXZ"/>,
    /// <see cref="HubZoneOrientation.WallXY"/>, <see cref="HubZoneOrientation.WallZY"/>, and
    /// <see cref="HubZoneOrientation.Volume3D"/> in URP, Built-in, and headless Unity hosts.
    /// Renders:
    /// 1) Crisp placement grid planes with major/minor lines and perimeter frame;
    /// 2) Subtle occupied footprint outlines under existing zone props;
    /// 3) Vivid emerald-cyan (valid) or vivid crimson-red + X-cross (collision / out-of-bounds) active footprint tiles;
    /// 4) Z-depth / vertical guide rail with row tick marks so 2.5D/3D depth layering is unmistakably clear.
    /// </summary>
    public sealed class DefaultHubGridVisualizer : IHubGridVisualizer
    {
        private static readonly Color DefaultValidColor = new Color(0.14f, 0.92f, 0.68f, 1f);
        private static readonly Color DefaultInvalidColor = new Color(0.98f, 0.22f, 0.30f, 1f);
        private static readonly Color DefaultGridLineColor = new Color(0.68f, 0.88f, 0.98f, 1f);
        private static readonly Color DefaultOccupiedColor = new Color(0.95f, 0.72f, 0.30f, 1f);

        private readonly Color _validColor;
        private readonly Color _invalidColor;
        private readonly Color _gridColor;

        private GameObject _rootGo;
        private MeshFilter _gridMeshFilter;
        private MeshRenderer _gridRenderer;
        private Mesh _gridMesh;
        private Material _gridMaterial;

        private MeshFilter _tileMeshFilter;
        private MeshRenderer _tileRenderer;
        private Mesh _tileMesh;
        private Material _tileMaterial;

        private readonly List<Vector3> _verts = new List<Vector3>(1024);
        private readonly List<Color> _colors = new List<Color>(1024);
        private readonly List<int> _tris = new List<int>(1536);

        private float _pulseTime;
        private bool _hasActiveInvalidTile;
        private bool _disposed;

        public bool IsVisible => _rootGo != null && _rootGo.activeSelf;
        public int GridVertexCount => _gridMesh != null ? _gridMesh.vertexCount : 0;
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
            _rootGo.transform.SetParent(roomBinding.RootTransform, false);
            _rootGo.transform.localPosition = Vector3.zero;
            _rootGo.transform.localRotation = Quaternion.identity;
            _rootGo.transform.localScale = Vector3.one;

            string activeZoneId = state.TargetKind == HubEditorTargetKind.Zone && state.HasSelectedZone
                ? state.SelectedZone.ZoneId
                : string.Empty;

            // 1. Build static-per-refresh zone grid planes + occupied prop outlines
            ClearBuffers();
            float activeSliceY = state.HasMovePreview ? state.MovePreviewPosition.Y : state.GridCursorPosition.Y;
            for (int i = 0; i < roomDescriptor.Zones.Count; i++)
            {
                HubZoneDescriptor zone = roomDescriptor.Zones[i];
                bool isFocused = string.Equals(zone.ZoneId, activeZoneId, StringComparison.OrdinalIgnoreCase);
                AppendZoneGrid(zone, isFocused, isFocused ? activeSliceY : zone.Bounds.Min.Y);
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
                    Color occFill = new Color(DefaultOccupiedColor.r, DefaultOccupiedColor.g, DefaultOccupiedColor.b, isFocused ? 0.14f : 0.02f);
                    AppendFootprintOnZone(z, box, occFill, occBorder, borderWidth: isFocused ? 0.058f : 0.030f, drawCross: false, extraLift: 0.014f);
                }
            }
            CommitBuffersToMesh(_gridMesh);

            // 2. Build dynamic active footprint tile(s) + Z-depth / vertical guide rail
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

                // Depth / axis guide rail across the entire zone at the active coordinate
                AppendDepthGuideRail(activeZone, state.HasMovePreview ? state.MovePreviewPosition : state.GridCursorPosition, state.HasMovePreview && !state.MovePreviewValid);

                if (state.HasMovePreview)
                {
                    // Keep subtle emerald outline on current safe position + vivid crimson RED X-tile on blocked target!
                    Color curFill = new Color(_validColor.r, _validColor.g, _validColor.b, 0.16f);
                    Color curBorder = new Color(_validColor.r, _validColor.g, _validColor.b, 0.65f);
                    AppendFootprintOnZone(activeZone, cursorBox, curFill, curBorder, borderWidth: 0.06f, drawCross: false, extraLift: 0.022f);

                    HubBounds3 previewBox = HubBounds3.ComputeFootprint(
                        new HubLocalPose(state.MovePreviewPosition, state.MovePreviewEuler, HubVec3.One),
                        state.MovePreviewFootprint,
                        activeZone.Orientation,
                        0f);
                    Color prevColor = state.MovePreviewValid ? _validColor : _invalidColor;
                    _hasActiveInvalidTile = !state.MovePreviewValid;
                    AppendFootprintOnZone(
                        activeZone,
                        previewBox,
                        new Color(prevColor.r, prevColor.g, prevColor.b, state.MovePreviewValid ? 0.30f : 0.42f),
                        new Color(prevColor.r, prevColor.g, prevColor.b, 0.98f),
                        borderWidth: 0.088f,
                        drawCross: !state.MovePreviewValid,
                        extraLift: 0.032f);
                }
                else
                {
                    bool valid = state.GridCursorValidation.IsValid;
                    _hasActiveInvalidTile = !valid;
                    Color tileColor = valid ? _validColor : _invalidColor;
                    AppendFootprintOnZone(
                        activeZone,
                        cursorBox,
                        new Color(tileColor.r, tileColor.g, tileColor.b, valid ? 0.28f : 0.40f),
                        new Color(tileColor.r, tileColor.g, tileColor.b, 0.96f),
                        borderWidth: 0.085f,
                        drawCross: !valid,
                        extraLift: 0.026f);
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
            if (_rootGo == null || !_rootGo.activeSelf || _tileMaterial == null)
                return;

            float speed = _hasActiveInvalidTile ? 6.5f : 3.2f;
            _pulseTime += Mathf.Min(unscaledDeltaTime, 0.05f) * speed;
            float pulse = Mathf.Lerp(0.76f, 1.0f, 0.5f + 0.5f * Mathf.Sin(_pulseTime));
            ApplyTilePulse(pulse);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DestroySafe(_rootGo);
            DestroySafe(_gridMesh);
            DestroySafe(_tileMesh);
            DestroySafe(_gridMaterial);
            DestroySafe(_tileMaterial);
            _rootGo = null;
            _gridMeshFilter = null;
            _gridRenderer = null;
            _tileMeshFilter = null;
            _tileRenderer = null;
            _gridMesh = null;
            _tileMesh = null;
            _gridMaterial = null;
            _tileMaterial = null;
        }

        private void EnsureObjects(Transform parent)
        {
            if (_rootGo != null) return;

            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) return;

            _rootGo = new GameObject("[HubDecoration] PlacementGridOverlay")
            {
                hideFlags = HideFlags.DontSave
            };
            _rootGo.transform.SetParent(parent, false);

            _gridMaterial = new Material(sh) { name = "HubDecor_GridLinesMat", hideFlags = HideFlags.DontSave, renderQueue = 3095 };
            _tileMaterial = new Material(sh) { name = "HubDecor_FootprintTileMat", hideFlags = HideFlags.DontSave, renderQueue = 3105 };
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

        private void AppendZoneGrid(HubZoneDescriptor zone, bool isFocused, float activeSliceY)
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

            // FloorXZ and Volume3D (ground plane grid, or active elevation slice for Volume3D)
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

                // For Volume3D zones, draw subtle corner height rails from floor to ceiling so elevation is legible.
                if (zone.Orientation == HubZoneOrientation.Volume3D && isFocused && max.y - min.y > 0.25f)
                {
                    Color pillarCol = new Color(_gridColor.r, _gridColor.g, _gridColor.b, 0.35f);
                    AddStripXY(new Vector3(min.x, min.y, min.z), new Vector3(min.x, max.y, min.z), 0.036f, pillarCol);
                    AddStripXY(new Vector3(max.x, min.y, min.z), new Vector3(max.x, max.y, min.z), 0.036f, pillarCol);
                    AddStripXY(new Vector3(min.x, min.y, max.z), new Vector3(min.x, max.y, max.z), 0.036f, pillarCol);
                    AddStripXY(new Vector3(max.x, min.y, max.z), new Vector3(max.x, max.y, max.z), 0.036f, pillarCol);
                }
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
                // Glowing Z-depth guide rail from foreground edge to background edge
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

                // Vertical Y elevation guide rail on Volume3D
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

                int ySteps = Mathf.Clamp(Mathf.RoundToInt((max.y - min.y) / cell), 1, 64);
                for (int j = 0; j <= ySteps; j++)
                {
                    float yv = min.y + j * cell;
                    if (yv > max.y + 0.01f) break;
                    bool isCurrent = Mathf.Abs(yv - activePos.Y) < cell * 0.35f;
                    float tickHalf = isCurrent ? 0.22f : 0.11f;
                    AddStripXY(
                        new Vector3(x - tickHalf, yv, z - 0.003f),
                        new Vector3(x + tickHalf, yv, z - 0.003f),
                        isCurrent ? 0.062f : 0.032f,
                        isCurrent ? tickCol : railCol);
                }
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

            // FloorXZ / Volume3D (draw at item's actual Y elevation for Volume3D)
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
                    // Crisp vertical warning beacons at all 4 corners so RED collision is unmistakable even from shallow 2.5D camera angles!
                    float beaconH = 0.72f;
                    float bw = 0.058f;
                    AddStripXY(new Vector3(box.Min.X, y, box.Min.Z), new Vector3(box.Min.X, y + beaconH, box.Min.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Max.X, y, box.Min.Z), new Vector3(box.Max.X, y + beaconH, box.Min.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Min.X, y, box.Max.Z), new Vector3(box.Min.X, y + beaconH, box.Max.Z), bw, borderColor);
                    AddStripXY(new Vector3(box.Max.X, y, box.Max.Z), new Vector3(box.Max.X, y + beaconH, box.Max.Z), bw, borderColor);
                    // Vertical glowing X across the blocked cell front face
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
    /// cleanly restoring every renderer on Clear/Dispose) plus a crisp 3D corner-bracket wireframe bounding box.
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
            public bool HadPropertyBlock;
            public MaterialPropertyBlock OriginalBlock;
            public bool HasEmission;
            public bool OriginalMpbHadEmission;
            public Color BaseEmission;
            public bool HasBaseColor;
            public bool OriginalMpbHadBaseColor;
            public Color BaseColor;
            public bool HasLegacyColor;
            public bool OriginalMpbHadLegacyColor;
            public Color LegacyColor;
        }

        private readonly List<RendererBackup> _backups = new List<RendererBackup>();
        // Preserves which color keys were authored in the renderer's MPB BEFORE the highlighter ever touched it,
        // so RefreshTargetBaseline() after a sharedMaterial variant swap reads the fresh material color instead of
        // the highlight's restored MPB color.
        private readonly Dictionary<Renderer, (bool hadEmission, bool hadBaseColor, bool hadLegacyColor)> _preHighlightMpbKeyPresence =
            new Dictionary<Renderer, (bool, bool, bool)>();
        private readonly MaterialPropertyBlock _workBlock = new MaterialPropertyBlock();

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

        public GameObject CurrentTarget => _currentTarget;
        public bool IsHighlighting => _currentTarget != null && _boxGo != null && _boxGo.activeSelf;
        public int HighlightedRendererCount => _backups.Count;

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
                    _preHighlightMpbKeyPresence.Clear();
                }
                _suspendedForExternalUpdate = false;
                _currentTarget = mountedInstance;
                CaptureRenderers(mountedInstance, isExternalRefresh: !targetChanged);
            }

            _accentColor = effectiveAccent;
            _isInvalidPreview = isInvalidPreview;
            RebuildCornerBracketBox(mountedInstance);
            ApplyHighlightPulse(0.85f);
        }

        /// <summary>
        /// Restores the highlighted target's colors BEFORE an external system (e.g. variant change) modifies
        /// SpriteRenderer.color or renderer materials/MPB so stale baselines never overwrite new variants.
        /// </summary>
        public void PrepareForExternalVisualChange(GameObject mountedInstance)
        {
            if (_disposed || mountedInstance == null || !ReferenceEquals(_currentTarget, mountedInstance))
                return;

            RestoreRenderers();
            _suspendedForExternalUpdate = true;
        }

        /// <summary>
        /// Re-captures fresh color baselines after an external visual update (e.g. variant swap) completes
        /// and re-applies the active selection pulse on top of the updated colors.
        /// </summary>
        public void RefreshTargetBaseline(GameObject mountedInstance)
        {
            if (_disposed || mountedInstance == null || !ReferenceEquals(_currentTarget, mountedInstance))
                return;

            if (!_suspendedForExternalUpdate)
                RestoreRenderers();
            _suspendedForExternalUpdate = false;
            CaptureRenderers(mountedInstance, isExternalRefresh: true);
            RebuildCornerBracketBox(mountedInstance);
            ApplyHighlightPulse(0.85f);
        }

        public void Clear()
        {
            RestoreRenderers();
            _preHighlightMpbKeyPresence.Clear();
            _currentTarget = null;
            _suspendedForExternalUpdate = false;
            _isInvalidPreview = false;
            if (_boxGo != null)
                _boxGo.SetActive(false);
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (_disposed || _currentTarget == null)
                return;

            // Keep corner bracket synced if prop moved/rotated/flipped in place
            RebuildCornerBracketBox(_currentTarget);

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
            _preHighlightMpbKeyPresence.Clear();
            _currentTarget = null;
            DestroySafe(_boxGo);
            DestroySafe(_boxMesh);
            DestroySafe(_boxMaterial);
            _boxGo = null;
            _boxMeshFilter = null;
            _boxRenderer = null;
            _boxMesh = null;
            _boxMaterial = null;
        }

        private void CaptureRenderers(GameObject root, bool isExternalRefresh = false)
        {
            _backups.Clear();
            var renderers = new List<Renderer>();
            CollectOwnedRenderers(root.transform, root.transform, renderers);
            for (int i = 0; i < renderers.Count; i++)
            {
                Renderer r = renderers[i];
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
                    backup.HadPropertyBlock = r.HasPropertyBlock();
                    if (backup.HadPropertyBlock)
                    {
                        backup.OriginalBlock = new MaterialPropertyBlock();
                        r.GetPropertyBlock(backup.OriginalBlock);
                    }

                    bool origHadEmission;
                    bool origHadBase;
                    bool origHadLegacy;
                    if (isExternalRefresh && _preHighlightMpbKeyPresence.TryGetValue(r, out var prevPresence))
                    {
                        origHadEmission = prevPresence.hadEmission;
                        origHadBase = prevPresence.hadBaseColor;
                        origHadLegacy = prevPresence.hadLegacyColor;
                    }
                    else
                    {
                        origHadEmission = HasMpbColorKey(backup.OriginalBlock, EmissionColorId);
                        origHadBase = HasMpbColorKey(backup.OriginalBlock, BaseColorId);
                        origHadLegacy = HasMpbColorKey(backup.OriginalBlock, ColorId);
                        _preHighlightMpbKeyPresence[r] = (origHadEmission, origHadBase, origHadLegacy);
                    }

                    backup.OriginalMpbHadEmission = origHadEmission;
                    backup.OriginalMpbHadBaseColor = origHadBase;
                    backup.OriginalMpbHadLegacyColor = origHadLegacy;

                    Material sm = r.sharedMaterial;
                    if (sm != null)
                    {
                        backup.HasEmission = sm.HasProperty(EmissionColorId);
                        if (backup.HasEmission)
                        {
                            backup.BaseEmission = origHadEmission && backup.OriginalBlock != null
                                ? ReadOrFallbackColor(backup.OriginalBlock, EmissionColorId, sm.GetColor(EmissionColorId))
                                : sm.GetColor(EmissionColorId);
                        }

                        backup.HasBaseColor = sm.HasProperty(BaseColorId);
                        if (backup.HasBaseColor)
                        {
                            backup.BaseColor = origHadBase && backup.OriginalBlock != null
                                ? ReadOrFallbackColor(backup.OriginalBlock, BaseColorId, sm.GetColor(BaseColorId))
                                : sm.GetColor(BaseColorId);
                        }

                        backup.HasLegacyColor = sm.HasProperty(ColorId);
                        if (backup.HasLegacyColor)
                        {
                            backup.LegacyColor = origHadLegacy && backup.OriginalBlock != null
                                ? ReadOrFallbackColor(backup.OriginalBlock, ColorId, sm.GetColor(ColorId))
                                : sm.GetColor(ColorId);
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
            var localRenderers = current.GetComponents<Renderer>();
            for (int i = 0; i < localRenderers.Length; i++)
            {
                if (localRenderers[i] != null)
                    output.Add(localRenderers[i]);
            }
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

                if (!b.Renderer.HasPropertyBlock())
                    continue;

                // Always read the current MPB and restore ONLY the color keys we modified so any
                // external properties written during selection are preserved. For color keys that did NOT
                // originate from an authored MPB, restore from the renderer's CURRENT sharedMaterial so
                // variant updates made to sharedMaterial are never shadowed by stale pre-variant colors.
                _workBlock.Clear();
                b.Renderer.GetPropertyBlock(_workBlock);
                Material sm = b.Renderer.sharedMaterial;
                if (b.HasEmission)
                {
                    Color restoreEm = !b.OriginalMpbHadEmission && sm != null && sm.HasProperty(EmissionColorId)
                        ? sm.GetColor(EmissionColorId)
                        : b.BaseEmission;
                    _workBlock.SetColor(EmissionColorId, restoreEm);
                }
                if (b.HasBaseColor)
                {
                    Color restoreBase = !b.OriginalMpbHadBaseColor && sm != null && sm.HasProperty(BaseColorId)
                        ? sm.GetColor(BaseColorId)
                        : b.BaseColor;
                    _workBlock.SetColor(BaseColorId, restoreBase);
                }
                else if (b.HasLegacyColor)
                {
                    Color restoreLegacy = !b.OriginalMpbHadLegacyColor && sm != null && sm.HasProperty(ColorId)
                        ? sm.GetColor(ColorId)
                        : b.LegacyColor;
                    _workBlock.SetColor(ColorId, restoreLegacy);
                }
                b.Renderer.SetPropertyBlock(_workBlock);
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

                _workBlock.Clear();
                if (b.Renderer.HasPropertyBlock())
                    b.Renderer.GetPropertyBlock(_workBlock);

                if (b.HasEmission)
                    _workBlock.SetColor(EmissionColorId, b.BaseEmission + _accentColor * rimBoost);
                if (b.HasBaseColor)
                    _workBlock.SetColor(BaseColorId, Color.Lerp(b.BaseColor, _accentColor, tintMix));
                else if (b.HasLegacyColor)
                    _workBlock.SetColor(ColorId, Color.Lerp(b.LegacyColor, _accentColor, tintMix));

                b.Renderer.SetPropertyBlock(_workBlock);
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

        private void RebuildCornerBracketBox(GameObject root)
        {
            if (root == null) return;
            EnsureBoxObjects();
            if (_boxGo == null || _boxMesh == null) return;

            var renderers = new List<Renderer>();
            CollectOwnedRenderers(root.transform, root.transform, renderers);
            Bounds bounds = default;
            bool hasBounds = false;
            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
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

            _boxGo.SetActive(true);
            _boxGo.transform.position = bounds.center;
            _boxGo.transform.rotation = Quaternion.identity;
            _boxGo.transform.localScale = Vector3.one;

            BuildCornerBracketMesh(_boxMesh, bounds.extents);
        }

        private static void BuildCornerBracketMesh(Mesh mesh, Vector3 ext)
        {
            var verts = new List<Vector3>(384);
            var tris = new List<int>(576);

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
                        AddBeam(verts, tris, corner, corner + new Vector3(-sx * armX, 0f, 0f), thick);
                        AddBeam(verts, tris, corner, corner + new Vector3(0f, -sy * armY, 0f), thick);
                        AddBeam(verts, tris, corner, corner + new Vector3(0f, 0f, -sz * armZ), thick);
                    }
                }
            }

            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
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

            // Two crossed quads per arm -> crisp from every camera angle (2D, 2.5D, 3D)!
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
