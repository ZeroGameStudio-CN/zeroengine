using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Shared authoring-to-descriptor and anchor-resolution utility eliminating duplicate conversion code
    /// across <see cref="HubRoomAnchorBinding"/> and game-specific <see cref="IHubRoomBinding"/> adapters.
    /// </summary>
    public static class HubRoomAuthoringUtility
    {
        public static HubRoomDescriptor BuildDescriptor(
            string roomBindingId,
            IReadOnlyList<string> roomTags,
            Transform roomRootTransform,
            string defaultBaseThemeId,
            int maxPlacementCount,
            int maxComplexityBudget,
            IReadOnlyList<HubRoomAnchorBinding.SlotAuthoring> slots,
            IReadOnlyList<HubRoomAnchorBinding.TrackAuthoring> tracks,
            IReadOnlyList<HubRoomAnchorBinding.ZoneAuthoring> zones)
        {
            var slotDescs = new List<HubSlotDescriptor>(slots != null ? slots.Count : 0);
            if (slots != null)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    var s = slots[i];
                    if (string.IsNullOrWhiteSpace(s.slotId)) continue;
                    Vector3 anchorLocal;
                    Vector3 anchorEuler = Vector3.zero;
                    Vector3 anchorScale = Vector3.one;
                    if (roomRootTransform != null && s.anchorTransform != null)
                    {
                        Matrix4x4 anchorToRoom = roomRootTransform.worldToLocalMatrix * s.anchorTransform.localToWorldMatrix;
                        anchorLocal = anchorToRoom.MultiplyPoint3x4(s.localOffset);
                        anchorEuler = (Quaternion.Inverse(roomRootTransform.rotation) * s.anchorTransform.rotation).eulerAngles;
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

            var trackDescs = new List<HubTrackDescriptor>(tracks != null ? tracks.Count : 0);
            if (tracks != null)
            {
                for (int i = 0; i < tracks.Count; i++)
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

            var zoneDescs = new List<HubZoneDescriptor>(zones != null ? zones.Count : 0);
            if (zones != null)
            {
                for (int i = 0; i < zones.Count; i++)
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
                roomBindingId,
                roomTags,
                defaultBaseThemeId,
                Mathf.Max(1, maxPlacementCount),
                Mathf.Max(1, maxComplexityBudget),
                slotDescs,
                trackDescs,
                zoneDescs);
        }

        public static bool TryResolveTargetAnchor(
            Transform roomRootTransform,
            IReadOnlyList<HubRoomAnchorBinding.SlotAuthoring> slots,
            HubPlacementKind kind,
            string targetId,
            out Transform parentTransform,
            out Vector3 baseLocalOffset)
        {
            parentTransform = roomRootTransform;
            baseLocalOffset = Vector3.zero;

            if (kind == HubPlacementKind.Slot && slots != null && !string.IsNullOrWhiteSpace(targetId))
            {
                string trimmed = targetId.Trim();
                for (int i = 0; i < slots.Count; i++)
                {
                    if (!string.Equals(slots[i].slotId, trimmed, StringComparison.OrdinalIgnoreCase))
                        continue;

                    parentTransform = slots[i].anchorTransform != null ? slots[i].anchorTransform : roomRootTransform;
                    baseLocalOffset = slots[i].localOffset;
                    return true;
                }
                return false;
            }

            return kind == HubPlacementKind.Track || kind == HubPlacementKind.Zone;
        }
    }
}
