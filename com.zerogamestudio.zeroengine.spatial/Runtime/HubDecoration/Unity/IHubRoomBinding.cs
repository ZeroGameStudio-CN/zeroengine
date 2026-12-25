using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Host-agnostic room binding interface implemented either by <see cref="HubRoomAnchorBinding"/>
    /// or by an existing project room binding component (such as POB's PobHubPresentationBinding)
    /// without changing existing Prefab GUIDs.
    /// </summary>
    public interface IHubRoomBinding
    {
        string RoomBindingId { get; }
        IReadOnlyList<string> RoomTags { get; }
        Transform RootTransform { get; }
        HubRoomDescriptor BuildRoomDescriptor();
        bool TryResolveTargetAnchor(HubPlacementKind kind, string targetId, out Transform parentTransform, out Vector3 baseLocalOffset);
    }

    /// <summary>
    /// Drop-in universal Unity component exposing Slots, 1D Tracks, and 2D/3D Zones on any hub room or scene.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("ZeroEngine/Hub Decoration/Hub Room Anchor Binding")]
    public sealed class HubRoomAnchorBinding : MonoBehaviour, IHubRoomBinding
    {
        [Serializable]
        public struct SlotAuthoring
        {
            public string slotId;
            public string displayName;
            public string[] allowedTags;
            public string exclusiveGroup;
            public Transform anchorTransform;
            public Vector3 localOffset;
            public Vector3 offsetMin;
            public Vector3 offsetMax;
            public HubRotationMode rotationMode;
            public bool allowFlipX;
            public float scaleMin;
            public float scaleMax;
            public HubSlotFestivalPolicy festivalPolicy;
            public string defaultDecorationId;
            public string defaultVariantId;
            public bool nonPlayerEditable;
            public string spatialConflictGroup;
        }

        [Serializable]
        public struct TrackAuthoring
        {
            public string trackId;
            public string displayName;
            public string[] allowedTags;
            public Vector3 startLocal;
            public Vector3 endLocal;
            public float snapStep;
            public bool allowFlipX;
            public HubRotationMode rotationMode;
            public HubSlotFestivalPolicy festivalPolicy;
            public string spatialConflictGroup;
        }

        [Serializable]
        public struct ZoneAuthoring
        {
            public string zoneId;
            public string displayName;
            public string[] allowedTags;
            public HubZoneOrientation orientation;
            public Vector3 boundsMin;
            public Vector3 boundsMax;
            public float gridCellSize;
            public HubRotationMode rotationMode;
            public bool allowFlipX;
            public bool allowStacking;
            public HubSlotFestivalPolicy festivalPolicy;
            public string spatialConflictGroup;
        }

        [Header("Room Identity & Budgets")]
        [SerializeField] private string roomBindingId = "hub_main";
        [SerializeField] private string[] roomTags = Array.Empty<string>();
        [SerializeField] private string defaultBaseThemeId = string.Empty;
        [SerializeField, Min(1)] private int maxPlacementCount = 64;
        [SerializeField, Min(1)] private int maxComplexityBudget = 128;

        [Header("Named Slots")]
        [SerializeField] private SlotAuthoring[] slots = Array.Empty<SlotAuthoring>();

        [Header("1D Linear Tracks")]
        [SerializeField] private TrackAuthoring[] tracks = Array.Empty<TrackAuthoring>();

        [Header("2D/3D Placement Zones")]
        [SerializeField] private ZoneAuthoring[] zones = Array.Empty<ZoneAuthoring>();

        public string RoomBindingId => string.IsNullOrWhiteSpace(roomBindingId) ? name : roomBindingId.Trim();
        public IReadOnlyList<string> RoomTags => roomTags ?? Array.Empty<string>();
        public Transform RootTransform => transform;
        public SlotAuthoring[] Slots => slots;
        public TrackAuthoring[] Tracks => tracks;
        public ZoneAuthoring[] Zones => zones;

        public HubRoomDescriptor BuildRoomDescriptor()
        {
            var slotDescs = new List<HubSlotDescriptor>(slots != null ? slots.Length : 0);
            if (slots != null)
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    var s = slots[i];
                    if (string.IsNullOrWhiteSpace(s.slotId)) continue;
                    Vector3 anchorLocal;
                    Vector3 anchorEuler = Vector3.zero;
                    Vector3 anchorScale = Vector3.one;
                    if (s.anchorTransform != null)
                    {
                        Matrix4x4 anchorToRoom = transform.worldToLocalMatrix * s.anchorTransform.localToWorldMatrix;
                        anchorLocal = anchorToRoom.MultiplyPoint3x4(s.localOffset);
                        anchorEuler = (Quaternion.Inverse(transform.rotation) * s.anchorTransform.rotation).eulerAngles;
                        anchorScale = new Vector3(
                            anchorToRoom.GetColumn(0).magnitude,
                            anchorToRoom.GetColumn(1).magnitude,
                            anchorToRoom.GetColumn(2).magnitude);
                    }
                    else
                    {
                        anchorLocal = s.localOffset;
                    }
                    slotDescs.Add(new HubSlotDescriptor(
                        s.slotId,
                        s.displayName,
                        s.allowedTags,
                        s.exclusiveGroup,
                        anchorLocal.ToHub(),
                        s.offsetMin.ToHub(),
                        s.offsetMax.ToHub(),
                        s.rotationMode,
                        s.allowFlipX,
                        s.scaleMin > 0.05f ? s.scaleMin : 1f,
                        s.scaleMax > 0.05f ? s.scaleMax : 1f,
                        s.festivalPolicy,
                        s.defaultDecorationId,
                        s.defaultVariantId,
                        isPlayerEditable: !s.nonPlayerEditable,
                        spatialConflictGroup: s.spatialConflictGroup,
                        anchorEulerAngles: anchorEuler.ToHub(),
                        anchorScale: anchorScale.ToHub()));
                }
            }

            var trackDescs = new List<HubTrackDescriptor>(tracks != null ? tracks.Length : 0);
            if (tracks != null)
            {
                for (int i = 0; i < tracks.Length; i++)
                {
                    var t = tracks[i];
                    if (string.IsNullOrWhiteSpace(t.trackId) || (t.endLocal - t.startLocal).sqrMagnitude < 1e-4f)
                        continue;
                    trackDescs.Add(new HubTrackDescriptor(
                        t.trackId,
                        t.startLocal.ToHub(),
                        t.endLocal.ToHub(),
                        t.displayName,
                        t.allowedTags,
                        t.snapStep,
                        t.allowFlipX,
                        t.rotationMode,
                        t.festivalPolicy,
                        t.spatialConflictGroup));
                }
            }

            var zoneDescs = new List<HubZoneDescriptor>(zones != null ? zones.Length : 0);
            if (zones != null)
            {
                for (int i = 0; i < zones.Length; i++)
                {
                    var z = zones[i];
                    if (string.IsNullOrWhiteSpace(z.zoneId)) continue;
                    zoneDescs.Add(new HubZoneDescriptor(
                        z.zoneId,
                        new HubBounds3(z.boundsMin.ToHub(), z.boundsMax.ToHub()),
                        z.orientation,
                        z.displayName,
                        z.allowedTags,
                        z.gridCellSize,
                        z.rotationMode,
                        z.allowFlipX,
                        z.allowStacking,
                        z.festivalPolicy,
                        z.spatialConflictGroup));
                }
            }

            return new HubRoomDescriptor(
                RoomBindingId,
                roomTags,
                defaultBaseThemeId,
                maxPlacementCount,
                maxComplexityBudget,
                slotDescs,
                trackDescs,
                zoneDescs);
        }

        public bool TryResolveTargetAnchor(HubPlacementKind kind, string targetId, out Transform parentTransform, out Vector3 baseLocalOffset)
        {
            parentTransform = transform;
            baseLocalOffset = Vector3.zero;

            if (kind == HubPlacementKind.Slot && slots != null && !string.IsNullOrWhiteSpace(targetId))
            {
                string trimmed = targetId.Trim();
                for (int i = 0; i < slots.Length; i++)
                {
                    if (!string.Equals(slots[i].slotId, trimmed, StringComparison.OrdinalIgnoreCase))
                        continue;

                    parentTransform = slots[i].anchorTransform != null ? slots[i].anchorTransform : transform;
                    baseLocalOffset = slots[i].localOffset;
                    return true;
                }
                return false;
            }

            // Tracks and Zones are authored in room-root local space.
            if (kind == HubPlacementKind.Track || kind == HubPlacementKind.Zone)
                return true;

            return false;
        }

        public void ConfigureForScript(
            string id,
            string[] tags,
            SlotAuthoring[] slotList = null,
            TrackAuthoring[] trackList = null,
            ZoneAuthoring[] zoneList = null,
            string defaultTheme = "",
            int maxCount = 64,
            int maxBudget = 128)
        {
            roomBindingId = id;
            roomTags = tags ?? Array.Empty<string>();
            slots = slotList ?? Array.Empty<SlotAuthoring>();
            tracks = trackList ?? Array.Empty<TrackAuthoring>();
            zones = zoneList ?? Array.Empty<ZoneAuthoring>();
            defaultBaseThemeId = defaultTheme ?? string.Empty;
            maxPlacementCount = Mathf.Max(1, maxCount);
            maxComplexityBudget = Mathf.Max(1, maxBudget);
        }
    }
}
