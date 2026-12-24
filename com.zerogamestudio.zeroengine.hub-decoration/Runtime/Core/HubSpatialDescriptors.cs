using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    public enum HubPlacementKind : byte
    {
        Slot = 0,
        Track = 1,
        Zone = 2,
        AttachedSurface = 3
    }

    [Flags]
    public enum HubPlacementMask : byte
    {
        None = 0,
        Slot = 1 << 0,
        Track = 1 << 1,
        Zone = 1 << 2,
        AttachedSurface = 1 << 3,
        All = Slot | Track | Zone | AttachedSurface
    }

    public enum HubAssetRefKind : byte
    {
        /// <summary>Asset resolved from <c>HubDecorationCatalog</c> by <c>DecorationId</c>.</summary>
        Catalog = 0,
        /// <summary>Seasonal/theme-exclusive prefab resolved from <c>IHubFestivalEntryAssetResolver</c> by stable key <c>festival:&lt;festivalId&gt;:&lt;entryId&gt;</c>.</summary>
        FestivalPrefab = 1
    }

    /// <summary>
    /// Engine-independent typed asset reference preventing silent fallback between catalog items and festival-exclusive prefabs.
    /// </summary>
    public readonly struct HubAssetRef : IEquatable<HubAssetRef>
    {
        public HubAssetRefKind Kind { get; }
        public string AssetId { get; }
        public bool IsValid => !string.IsNullOrWhiteSpace(AssetId);

        public HubAssetRef(HubAssetRefKind kind, string assetId)
        {
            Kind = kind;
            AssetId = (assetId ?? string.Empty).Trim();
        }

        public static HubAssetRef Catalog(string decorationId) => new HubAssetRef(HubAssetRefKind.Catalog, decorationId);

        public static HubAssetRef FestivalPrefab(string festivalId, string entryId)
        {
            string f = (festivalId ?? string.Empty).Trim();
            string e = (entryId ?? string.Empty).Trim();
            string key = string.IsNullOrEmpty(f) || string.IsNullOrEmpty(e) ? string.Empty : $"festival:{f}:{e}";
            return new HubAssetRef(HubAssetRefKind.FestivalPrefab, key);
        }

        public bool Equals(HubAssetRef other) =>
            Kind == other.Kind && string.Equals(AssetId, other.AssetId, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object obj) => obj is HubAssetRef other && Equals(other);

        public override int GetHashCode() =>
            unchecked(((int)Kind * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(AssetId ?? string.Empty));

        public static bool operator ==(HubAssetRef a, HubAssetRef b) => a.Equals(b);
        public static bool operator !=(HubAssetRef a, HubAssetRef b) => !a.Equals(b);
        public override string ToString() => $"{Kind}:{AssetId}";
    }

    public enum HubRotationMode : byte
    {
        Locked = 0,
        Step90Yaw = 1,
        Step45Yaw = 2,
        FreeYaw = 3,
        Free3D = 4,
        Step90RollZ = 5,
        FreeRollZ = 6,
        Step90RollX = 7,
        FreeRollX = 8
    }

    public enum HubZoneOrientation : byte
    {
        FloorXZ = 0,
        WallXY = 1,
        WallZY = 2,
        Volume3D = 3
    }

    /// <summary>
    /// Controls how personal placements and seasonal festival layers arbitrate a slot, track, or zone.
    /// </summary>
    public enum HubSlotFestivalPolicy : byte
    {
        /// <summary>Personal decoration and non-overlapping festival dressing coexist.</summary>
        Coexist = 0,
        /// <summary>During an active festival targeting this slot/area, personal decorations are temporarily suspended (preserved in save) and restored when the festival ends.</summary>
        FestivalOverridesPersonal = 1,
        /// <summary>If the player placed a personal decoration here, the festival skips its override for this slot; when empty, the festival fills it.</summary>
        PersonalOverridesFestival = 2
    }

    /// <summary>
    /// Player-level global preference for how seasonal festivals blend with personal base decorations.
    /// </summary>
    public enum HubFestivalOverlayMode : byte
    {
        /// <summary>Apply both festival atmosphere and festival dressing according to per-slot policies.</summary>
        BlendWithPolicy = 0,
        /// <summary>Keep festival atmosphere (lighting/weather/audio) while never suspending personal objects.</summary>
        AtmosphereOnly = 1,
        /// <summary>Disable all festival presentation overrides on the hub.</summary>
        Off = 2
    }

    public enum HubEntrySourceLayer : byte
    {
        Default = 0,
        Personal = 1,
        Festival = 2
    }

    public enum HubAuthorityMode : byte
    {
        /// <summary>Local player owns this base; editing and save persistence are permitted.</summary>
        LocalOwned = 0,
        /// <summary>Viewing a remote host's base snapshot; editing and local save writes are strictly blocked.</summary>
        RemoteReadOnly = 1,
        /// <summary>Joined a remote host's multiplayer session and awaiting the initial snapshot; editing and local save writes are strictly blocked.</summary>
        GuestPending = 2
    }

    public enum HubParentRemovePolicy : byte
    {
        BlockIfHasChildren = 0,
        CascadeRemoveChildren = 1
    }

    /// <summary>
    /// Named anchor socket inside a hub room (ideal for 2D/2.5D landmark spots, wall frames, consoles, pillars).
    /// </summary>
    public sealed class HubSlotDescriptor
    {
        public string SlotId { get; }
        public string DisplayName { get; }
        public IReadOnlyList<string> AllowedTags { get; }
        public string ExclusiveGroup { get; }
        public HubVec3 AnchorLocalPosition { get; }
        public HubVec3 AnchorEulerAngles { get; }
        public HubVec3 AnchorScale { get; }
        public HubVec3 OffsetMin { get; }
        public HubVec3 OffsetMax { get; }
        public HubRotationMode RotationMode { get; }
        public bool AllowFlipX { get; }
        public float ScaleMin { get; }
        public float ScaleMax { get; }
        public HubSlotFestivalPolicy FestivalPolicy { get; }
        public string DefaultDecorationId { get; }
        public string DefaultVariantId { get; }
        /// <summary>
        /// Explicitly indicates whether players can place personal decorations into this slot.
        /// Dedicated festival scenic anchors set this to <c>false</c> instead of relying on project tag names.
        /// </summary>
        public bool IsPlayerEditable { get; }
        /// <summary>
        /// Optional shared physical-footprint conflict group across Slot, Track, and Zone descriptors in the same room.
        /// </summary>
        public string SpatialConflictGroup { get; }

        public HubSlotDescriptor(
            string slotId,
            string displayName = null,
            IReadOnlyList<string> allowedTags = null,
            string exclusiveGroup = null,
            HubVec3 anchorLocalPosition = default,
            HubVec3 offsetMin = default,
            HubVec3 offsetMax = default,
            HubRotationMode rotationMode = HubRotationMode.Locked,
            bool allowFlipX = true,
            float scaleMin = 1f,
            float scaleMax = 1f,
            HubSlotFestivalPolicy festivalPolicy = HubSlotFestivalPolicy.Coexist,
            string defaultDecorationId = null,
            string defaultVariantId = null,
            bool isPlayerEditable = true,
            string spatialConflictGroup = null,
            HubVec3 anchorEulerAngles = default,
            HubVec3? anchorScale = null)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                throw new ArgumentException("SlotId is required.", nameof(slotId));

            SlotId = slotId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? SlotId : displayName.Trim();
            AllowedTags = HubDescriptorHelpers.CopyNormalizedTags(allowedTags);
            ExclusiveGroup = (exclusiveGroup ?? string.Empty).Trim();
            AnchorLocalPosition = anchorLocalPosition;
            AnchorEulerAngles = anchorEulerAngles;
            AnchorScale = anchorScale.HasValue ? anchorScale.Value : HubVec3.One;
            OffsetMin = HubVec3.Min(offsetMin, offsetMax);
            OffsetMax = HubVec3.Max(offsetMin, offsetMax);
            RotationMode = rotationMode;
            AllowFlipX = allowFlipX;
            float sMin = scaleMin > 0.05f ? scaleMin : 1f;
            float sMax = scaleMax >= sMin ? scaleMax : sMin;
            ScaleMin = sMin;
            ScaleMax = sMax;
            FestivalPolicy = festivalPolicy;
            DefaultDecorationId = (defaultDecorationId ?? string.Empty).Trim();
            DefaultVariantId = (defaultVariantId ?? string.Empty).Trim();
            IsPlayerEditable = isPlayerEditable;
            SpatialConflictGroup = (spatialConflictGroup ?? string.Empty).Trim();
        }

        /// <summary>
        /// Transforms a slot-local <see cref="HubLocalPose"/> into room-local space using the anchor's
        /// full TRS (<see cref="AnchorLocalPosition"/>, <see cref="AnchorEulerAngles"/>, <see cref="AnchorScale"/>),
        /// matching Unity's mounted transform hierarchy for cross-kind conflict checks.
        /// </summary>
        public HubLocalPose ComposeRoomLocalPose(HubLocalPose slotLocalPose)
        {
            HubVec3 scaledOffset = new HubVec3(
                slotLocalPose.Position.X * AnchorScale.X,
                slotLocalPose.Position.Y * AnchorScale.Y,
                slotLocalPose.Position.Z * AnchorScale.Z);
            HubVec3 rotatedOffset = RotateEulerZXY(scaledOffset, AnchorEulerAngles);
            HubVec3 roomPos = AnchorLocalPosition + rotatedOffset;
            HubVec3 roomEuler = ComposeEulerZXY(AnchorEulerAngles, slotLocalPose.EulerAngles);
            HubVec3 roomScale = new HubVec3(
                slotLocalPose.Scale.X * AnchorScale.X,
                slotLocalPose.Scale.Y * AnchorScale.Y,
                slotLocalPose.Scale.Z * AnchorScale.Z);
            return new HubLocalPose(roomPos, roomEuler, roomScale, slotLocalPose.FlipX);
        }

        /// <summary>
        /// Computes the exact room-local AABB of a placed decoration under this anchor by evaluating
        /// the true hierarchical transform <c>M_anchor * M_child</c> (preserving non-commutative
        /// non-uniform anchor scale + child rotation) across all 8 local bounding corners.
        /// </summary>
        public HubBounds3 ComputeRoomLocalFootprint(
            HubLocalPose slotLocalPose,
            HubVec3 baseFootprintSize,
            float clearanceMargin = 0f,
            HubZoneOrientation orientation = HubZoneOrientation.FloorXZ)
        {
            float hx = Math.Max(0.005f, Math.Abs(baseFootprintSize.X * slotLocalPose.Scale.X) * 0.5f);
            float hy = Math.Max(0.005f, Math.Abs(baseFootprintSize.Y * slotLocalPose.Scale.Y) * 0.5f);
            float hz = Math.Max(0.005f, Math.Abs(baseFootprintSize.Z * slotLocalPose.Scale.Z) * 0.5f);

            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

            for (int ix = -1; ix <= 1; ix += 2)
            {
                for (int iy = 0; iy <= 2; iy += 2)
                {
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        // Decoration local corner (bottom-center pivot: X in [-hx,+hx], Y in [0, 2*hy], Z in [-hz,+hz])
                        var localCorner = new HubVec3(ix * hx, iy * hy, iz * hz);
                        // M_child: R_child * localCorner + T_child (scale already applied to hx/hy/hz)
                        HubVec3 slotSpace = RotateEulerZXY(localCorner, slotLocalPose.EulerAngles) + slotLocalPose.Position;
                        // M_anchor: R_anchor * (S_anchor * slotSpace) + T_anchor
                        var scaledInAnchor = new HubVec3(
                            slotSpace.X * AnchorScale.X,
                            slotSpace.Y * AnchorScale.Y,
                            slotSpace.Z * AnchorScale.Z);
                        HubVec3 roomSpace = RotateEulerZXY(scaledInAnchor, AnchorEulerAngles) + AnchorLocalPosition;

                        if (roomSpace.X < minX) minX = roomSpace.X;
                        if (roomSpace.Y < minY) minY = roomSpace.Y;
                        if (roomSpace.Z < minZ) minZ = roomSpace.Z;
                        if (roomSpace.X > maxX) maxX = roomSpace.X;
                        if (roomSpace.Y > maxY) maxY = roomSpace.Y;
                        if (roomSpace.Z > maxZ) maxZ = roomSpace.Z;
                    }
                }
            }

            float pad = Math.Max(0f, clearanceMargin);
            switch (orientation)
            {
                case HubZoneOrientation.FloorXZ:
                    minX -= pad; maxX += pad;
                    minZ -= pad; maxZ += pad;
                    break;
                case HubZoneOrientation.WallXY:
                    minX -= pad; maxX += pad;
                    minY -= pad; maxY += pad;
                    break;
                case HubZoneOrientation.WallZY:
                    minZ -= pad; maxZ += pad;
                    minY -= pad; maxY += pad;
                    break;
                case HubZoneOrientation.Volume3D:
                default:
                    minX -= pad; maxX += pad;
                    minY -= pad; maxY += pad;
                    minZ -= pad; maxZ += pad;
                    break;
            }

            return new HubBounds3(new HubVec3(minX, minY, minZ), new HubVec3(maxX, maxY, maxZ));
        }

        private static HubVec3 ComposeEulerZXY(HubVec3 parentEulerDeg, HubVec3 childEulerDeg)
        {
            bool parentZero = Math.Abs(parentEulerDeg.X) < 1e-4f && Math.Abs(parentEulerDeg.Y) < 1e-4f && Math.Abs(parentEulerDeg.Z) < 1e-4f;
            if (parentZero)
                return childEulerDeg;
            bool childZero = Math.Abs(childEulerDeg.X) < 1e-4f && Math.Abs(childEulerDeg.Y) < 1e-4f && Math.Abs(childEulerDeg.Z) < 1e-4f;
            if (childZero)
                return parentEulerDeg;

            EulerToQuaternionZXY(parentEulerDeg, out double px, out double py, out double pz, out double pw);
            EulerToQuaternionZXY(childEulerDeg, out double cx, out double cy, out double cz, out double cw);

            // q = qParent * qChild
            double qw = pw * cw - px * cx - py * cy - pz * cz;
            double qx = pw * cx + px * cw + py * cz - pz * cy;
            double qy = pw * cy - px * cz + py * cw + pz * cx;
            double qz = pw * cz + px * cy - py * cx + pz * cw;

            // Extract Unity ZXY Euler (R = Ry * Rx * Rz) from composed quaternion
            double sinX = Math.Max(-1.0, Math.Min(1.0, 2.0 * (qw * qx - qy * qz)));
            double rx = Math.Asin(sinX);
            double ry, rz;
            if (Math.Abs(sinX) < 0.999999)
            {
                ry = Math.Atan2(2.0 * (qw * qy + qx * qz), 1.0 - 2.0 * (qx * qx + qy * qy));
                rz = Math.Atan2(2.0 * (qw * qz + qx * qy), 1.0 - 2.0 * (qx * qx + qz * qz));
            }
            else
            {
                ry = Math.Atan2(-2.0 * (qx * qz - qw * qy), 1.0 - 2.0 * (qy * qy + qz * qz));
                rz = 0.0;
            }

            const double r2d = 180.0 / Math.PI;
            return new HubVec3((float)(rx * r2d), (float)(ry * r2d), (float)(rz * r2d));
        }

        private static void EulerToQuaternionZXY(HubVec3 deg, out double x, out double y, out double z, out double w)
        {
            const double halfD2r = Math.PI / 360.0;
            double hx = deg.X * halfD2r, hy = deg.Y * halfD2r, hz = deg.Z * halfD2r;
            double cx = Math.Cos(hx), sx = Math.Sin(hx);
            double cy = Math.Cos(hy), sy = Math.Sin(hy);
            double cz = Math.Cos(hz), sz = Math.Sin(hz);
            // qY * qX * qZ (Unity Quaternion.Euler order)
            w = cy * cx * cz + sy * sx * sz;
            x = cy * sx * cz + sy * cx * sz;
            y = sy * cx * cz - cy * sx * sz;
            z = cy * cx * sz - sy * sx * cz;
        }

        private static HubVec3 RotateEulerZXY(HubVec3 v, HubVec3 eulerDeg)
        {
            if (Math.Abs(eulerDeg.X) < 1e-4f && Math.Abs(eulerDeg.Y) < 1e-4f && Math.Abs(eulerDeg.Z) < 1e-4f)
                return v;
            const double d2r = Math.PI / 180.0;
            float cx = (float)Math.Cos(eulerDeg.X * d2r), sx = (float)Math.Sin(eulerDeg.X * d2r);
            float cy = (float)Math.Cos(eulerDeg.Y * d2r), sy = (float)Math.Sin(eulerDeg.Y * d2r);
            float cz = (float)Math.Cos(eulerDeg.Z * d2r), sz = (float)Math.Sin(eulerDeg.Z * d2r);

            float r00 = cy * cz + sy * sx * sz;
            float r01 = -cy * sz + sy * sx * cz;
            float r02 = sy * cx;
            float r10 = cx * sz;
            float r11 = cx * cz;
            float r12 = -sx;
            float r20 = -sy * cz + cy * sx * sz;
            float r21 = sy * sz + cy * sx * cz;
            float r22 = cy * cx;

            return new HubVec3(
                r00 * v.X + r01 * v.Y + r02 * v.Z,
                r10 * v.X + r11 * v.Y + r12 * v.Z,
                r20 * v.X + r21 * v.Y + r22 * v.Z);
        }
    }

    /// <summary>
    /// 1D linear placement rail/shelf/corridor track supporting interval collision checks and optional snapping.
    /// Ideal for 2D/2.5D side-scroller corridors, shelves, and railings.
    /// </summary>
    public sealed class HubTrackDescriptor
    {
        public string TrackId { get; }
        public string DisplayName { get; }
        public IReadOnlyList<string> AllowedTags { get; }
        public HubVec3 StartLocal { get; }
        public HubVec3 EndLocal { get; }
        public float Length { get; }
        public float SnapStep { get; }
        public bool AllowFlipX { get; }
        public HubRotationMode RotationMode { get; }
        public HubSlotFestivalPolicy FestivalPolicy { get; }
        public string SpatialConflictGroup { get; }
        public HubVec3 Direction { get; }

        public HubTrackDescriptor(
            string trackId,
            HubVec3 startLocal,
            HubVec3 endLocal,
            string displayName = null,
            IReadOnlyList<string> allowedTags = null,
            float snapStep = 0f,
            bool allowFlipX = true,
            HubRotationMode rotationMode = HubRotationMode.Locked,
            HubSlotFestivalPolicy festivalPolicy = HubSlotFestivalPolicy.Coexist,
            string spatialConflictGroup = null)
        {
            if (string.IsNullOrWhiteSpace(trackId))
                throw new ArgumentException("TrackId is required.", nameof(trackId));

            TrackId = trackId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? TrackId : displayName.Trim();
            AllowedTags = HubDescriptorHelpers.CopyNormalizedTags(allowedTags);
            StartLocal = startLocal;
            EndLocal = endLocal;
            Length = (endLocal - startLocal).Magnitude;
            if (Length <= 0.001f)
                throw new ArgumentException("Track StartLocal and EndLocal must be distinct.", nameof(endLocal));
            Direction = (endLocal - startLocal) * (1f / Length);
            SnapStep = snapStep > 0f ? snapStep : 0f;
            AllowFlipX = allowFlipX;
            RotationMode = rotationMode;
            FestivalPolicy = festivalPolicy;
            SpatialConflictGroup = (spatialConflictGroup ?? string.Empty).Trim();
        }

        /// <summary>
        /// Projects the rotated &amp; scaled footprint box half-extents onto the track's unit direction vector
        /// so tracks oriented along X, Y, Z, or diagonals accurately enforce 1D interval collision.
        /// </summary>
        public float ComputeProjectedHalfExtent(HubLocalPose pose, HubVec3 baseFootprintSize, float clearanceMargin = 0f)
        {
            HubBounds3 box = HubBounds3.ComputeFootprint(pose, baseFootprintSize, HubZoneOrientation.Volume3D, 0f);
            HubVec3 half = box.Size * 0.5f;
            float projected =
                Math.Abs(Direction.X) * half.X +
                Math.Abs(Direction.Y) * half.Y +
                Math.Abs(Direction.Z) * half.Z;
            return Math.Max(0.05f, projected + Math.Max(0f, clearanceMargin));
        }

        /// <summary>
        /// Projects the ACTUAL rotated &amp; scaled bounding box center and half-extents onto the track axis,
        /// accurately accounting for bottom-center pivot offsets along vertical (Y) and tilted tracks.
        /// Shared by both <see cref="HubPlacementValidator"/> and <see cref="HubLayerComposer"/>.
        /// </summary>
        public void ComputeProjectedInterval(
            HubLocalPose pose,
            HubVec3 baseFootprintSize,
            float clearanceMargin,
            out float minDistance,
            out float maxDistance)
        {
            HubBounds3 box = HubBounds3.ComputeFootprint(pose, baseFootprintSize, HubZoneOrientation.Volume3D, 0f);
            HubVec3 boxCenter = (box.Min + box.Max) * 0.5f;
            float centerProj = HubVec3.Dot(boxCenter - StartLocal, Direction);
            HubVec3 half = box.Size * 0.5f;
            float halfProj =
                Math.Abs(Direction.X) * half.X +
                Math.Abs(Direction.Y) * half.Y +
                Math.Abs(Direction.Z) * half.Z;
            float extent = Math.Max(0.05f, halfProj + Math.Max(0f, clearanceMargin));
            minDistance = centerProj - extent;
            maxDistance = centerProj + extent;
        }

        public HubVec3 EvaluatePosition(float distanceAlongTrack)
        {
            float clamped = HubVec3.ClampFloat(distanceAlongTrack, 0f, Length);
            if (SnapStep > 0.0001f)
            {
                clamped = (float)Math.Round(clamped / SnapStep) * SnapStep;
                clamped = HubVec3.ClampFloat(clamped, 0f, Length);
            }
            float t = clamped / Length;
            return StartLocal + (EndLocal - StartLocal) * t;
        }

        public float ProjectDistance(HubVec3 localPosition, out float perpendicularDistance)
        {
            HubVec3 seg = EndLocal - StartLocal;
            HubVec3 rel = localPosition - StartLocal;
            float invLenSq = 1f / Math.Max(1e-6f, seg.SqrMagnitude);
            float t = HubVec3.ClampFloat(HubVec3.Dot(rel, seg) * invLenSq, 0f, 1f);
            HubVec3 closest = StartLocal + seg * t;
            perpendicularDistance = (localPosition - closest).Magnitude;
            return t * Length;
        }
    }

    /// <summary>
    /// 2D planar or 3D volumetric free/grid placement zone with footprint collision checks and optional surface stacking.
    /// Ideal for top-down, isometric, and full 3D bases/houses/camps.
    /// </summary>
    public sealed class HubZoneDescriptor
    {
        public string ZoneId { get; }
        public string DisplayName { get; }
        public IReadOnlyList<string> AllowedTags { get; }
        public HubZoneOrientation Orientation { get; }
        public HubBounds3 Bounds { get; }
        public float GridCellSize { get; }
        public HubRotationMode RotationMode { get; }
        public bool AllowFlipX { get; }
        public bool AllowStacking { get; }
        public HubSlotFestivalPolicy FestivalPolicy { get; }
        public string SpatialConflictGroup { get; }

        public HubZoneDescriptor(
            string zoneId,
            HubBounds3 bounds,
            HubZoneOrientation orientation = HubZoneOrientation.FloorXZ,
            string displayName = null,
            IReadOnlyList<string> allowedTags = null,
            float gridCellSize = 0f,
            HubRotationMode rotationMode = HubRotationMode.Step90Yaw,
            bool allowFlipX = false,
            bool allowStacking = true,
            HubSlotFestivalPolicy festivalPolicy = HubSlotFestivalPolicy.Coexist,
            string spatialConflictGroup = null)
        {
            if (string.IsNullOrWhiteSpace(zoneId))
                throw new ArgumentException("ZoneId is required.", nameof(zoneId));

            ZoneId = zoneId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? ZoneId : displayName.Trim();
            AllowedTags = HubDescriptorHelpers.CopyNormalizedTags(allowedTags);
            Orientation = orientation;
            Bounds = bounds;
            GridCellSize = gridCellSize > 0f ? gridCellSize : 0f;
            RotationMode = rotationMode;
            AllowFlipX = allowFlipX;
            AllowStacking = allowStacking;
            FestivalPolicy = festivalPolicy;
            SpatialConflictGroup = (spatialConflictGroup ?? string.Empty).Trim();
        }

        public HubVec3 PinNormalAxis(HubVec3 localPos)
        {
            return Orientation switch
            {
                HubZoneOrientation.FloorXZ => new HubVec3(localPos.X, Bounds.Min.Y, localPos.Z),
                HubZoneOrientation.WallXY => new HubVec3(localPos.X, localPos.Y, Bounds.Min.Z),
                HubZoneOrientation.WallZY => new HubVec3(Bounds.Min.X, localPos.Y, localPos.Z),
                _ => localPos
            };
        }

        public HubVec3 SnapPosition(HubVec3 localPos)
        {
            // Planar orientations always pin their normal axis even when GridCellSize == 0 (free placement).
            HubVec3 pinned = PinNormalAxis(localPos);
            if (GridCellSize <= 0.0001f)
                return pinned;

            float gx = Bounds.Min.X + (float)Math.Round((pinned.X - Bounds.Min.X) / GridCellSize) * GridCellSize;
            float gy = Bounds.Min.Y + (float)Math.Round((pinned.Y - Bounds.Min.Y) / GridCellSize) * GridCellSize;
            float gz = Bounds.Min.Z + (float)Math.Round((pinned.Z - Bounds.Min.Z) / GridCellSize) * GridCellSize;

            return Orientation switch
            {
                HubZoneOrientation.FloorXZ => new HubVec3(gx, Bounds.Min.Y, gz),
                HubZoneOrientation.WallXY => new HubVec3(gx, gy, Bounds.Min.Z),
                HubZoneOrientation.WallZY => new HubVec3(Bounds.Min.X, gy, gz),
                _ => new HubVec3(gx, gy, gz)
            };
        }
    }

    /// <summary>
    /// Complete immutable spatial contract for one decoratable hub/base room.
    /// </summary>
    public sealed class HubRoomDescriptor
    {
        private readonly Dictionary<string, HubSlotDescriptor> _slotsById;
        private readonly Dictionary<string, HubTrackDescriptor> _tracksById;
        private readonly Dictionary<string, HubZoneDescriptor> _zonesById;

        public string RoomBindingId { get; }
        public IReadOnlyList<string> RoomTags { get; }
        public string DefaultBaseThemeId { get; }
        public int MaxPlacementCount { get; }
        public int MaxComplexityBudget { get; }
        public IReadOnlyList<HubSlotDescriptor> Slots { get; }
        public IReadOnlyList<HubTrackDescriptor> Tracks { get; }
        public IReadOnlyList<HubZoneDescriptor> Zones { get; }

        public HubRoomDescriptor(
            string roomBindingId,
            IReadOnlyList<string> roomTags = null,
            string defaultBaseThemeId = null,
            int maxPlacementCount = 64,
            int maxComplexityBudget = 128,
            IReadOnlyList<HubSlotDescriptor> slots = null,
            IReadOnlyList<HubTrackDescriptor> tracks = null,
            IReadOnlyList<HubZoneDescriptor> zones = null)
        {
            if (string.IsNullOrWhiteSpace(roomBindingId))
                throw new ArgumentException("RoomBindingId is required.", nameof(roomBindingId));

            RoomBindingId = roomBindingId.Trim();
            RoomTags = HubDescriptorHelpers.CopyNormalizedTags(roomTags);
            DefaultBaseThemeId = (defaultBaseThemeId ?? string.Empty).Trim();
            MaxPlacementCount = maxPlacementCount > 0 ? maxPlacementCount : 64;
            MaxComplexityBudget = maxComplexityBudget > 0 ? maxComplexityBudget : 128;

            var slotList = new List<HubSlotDescriptor>();
            _slotsById = new Dictionary<string, HubSlotDescriptor>(StringComparer.OrdinalIgnoreCase);
            if (slots != null)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    var s = slots[i];
                    if (s == null || _slotsById.ContainsKey(s.SlotId)) continue;
                    slotList.Add(s);
                    _slotsById[s.SlotId] = s;
                }
            }
            Slots = slotList;

            var trackList = new List<HubTrackDescriptor>();
            _tracksById = new Dictionary<string, HubTrackDescriptor>(StringComparer.OrdinalIgnoreCase);
            if (tracks != null)
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    var t = tracks[i];
                    if (t == null || _tracksById.ContainsKey(t.TrackId)) continue;
                    trackList.Add(t);
                    _tracksById[t.TrackId] = t;
                }
            }
            Tracks = trackList;

            var zoneList = new List<HubZoneDescriptor>();
            _zonesById = new Dictionary<string, HubZoneDescriptor>(StringComparer.OrdinalIgnoreCase);
            if (zones != null)
            {
                for (int i = 0; i < zones.Count; i++)
                {
                    var z = zones[i];
                    if (z == null || _zonesById.ContainsKey(z.ZoneId)) continue;
                    zoneList.Add(z);
                    _zonesById[z.ZoneId] = z;
                }
            }
            Zones = zoneList;
        }

        public bool HasTag(string tag) => HubDescriptorHelpers.ContainsTag(RoomTags, tag);
        public bool TryGetSlot(string slotId, out HubSlotDescriptor slot)
        {
            slot = null;
            return !string.IsNullOrWhiteSpace(slotId) && _slotsById.TryGetValue(slotId.Trim(), out slot);
        }

        public bool TryGetTrack(string trackId, out HubTrackDescriptor track)
        {
            track = null;
            return !string.IsNullOrWhiteSpace(trackId) && _tracksById.TryGetValue(trackId.Trim(), out track);
        }

        public bool TryGetZone(string zoneId, out HubZoneDescriptor zone)
        {
            zone = null;
            return !string.IsNullOrWhiteSpace(zoneId) && _zonesById.TryGetValue(zoneId.Trim(), out zone);
        }
    }

    internal static class HubDescriptorHelpers
    {
        public static IReadOnlyList<string> CopyNormalizedTags(IReadOnlyList<string> tags)
        {
            if (tags == null || tags.Count == 0)
                return Array.Empty<string>();

            var list = new List<string>(tags.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tags.Count; i++)
            {
                string t = tags[i]?.Trim();
                if (!string.IsNullOrEmpty(t) && seen.Add(t))
                    list.Add(t);
            }
            return list;
        }

        public static bool ContainsTag(IReadOnlyList<string> tags, string query)
        {
            if (string.IsNullOrWhiteSpace(query) || tags == null || tags.Count == 0)
                return false;

            string trimmed = query.Trim();
            for (int i = 0; i < tags.Count; i++)
            {
                if (string.Equals(tags[i], trimmed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool AnyTagMatches(IReadOnlyList<string> allowedTags, IReadOnlyList<string> itemTags)
        {
            if (allowedTags == null || allowedTags.Count == 0)
                return true;
            if (itemTags == null || itemTags.Count == 0)
                return false;

            for (int i = 0; i < allowedTags.Count; i++)
            {
                if (ContainsTag(itemTags, allowedTags[i]))
                    return true;
            }
            return false;
        }

        public static HubPlacementMask ToMask(HubPlacementKind kind) => kind switch
        {
            HubPlacementKind.Slot => HubPlacementMask.Slot,
            HubPlacementKind.Track => HubPlacementMask.Track,
            HubPlacementKind.Zone => HubPlacementMask.Zone,
            HubPlacementKind.AttachedSurface => HubPlacementMask.AttachedSurface,
            _ => HubPlacementMask.None
        };
    }
}
