using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Host-agnostic room binding interface implemented either by <see cref="HubRoomAnchorBinding"/>
    /// or by an existing project room binding component via <see cref="HubRoomAuthoringUtility"/>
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

        public HubRoomDescriptor BuildRoomDescriptor() =>
            HubRoomAuthoringUtility.BuildDescriptor(
                RoomBindingId,
                roomTags,
                transform,
                defaultBaseThemeId,
                maxPlacementCount,
                maxComplexityBudget,
                slots,
                tracks,
                zones);

        public bool TryResolveTargetAnchor(HubPlacementKind kind, string targetId, out Transform parentTransform, out Vector3 baseLocalOffset) =>
            HubRoomAuthoringUtility.TryResolveTargetAnchor(transform, slots, kind, targetId, out parentTransform, out baseLocalOffset);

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
