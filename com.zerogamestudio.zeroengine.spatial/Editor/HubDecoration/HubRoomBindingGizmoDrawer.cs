using UnityEditor;
using UnityEngine;
using ZeroEngine.HubDecoration;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.Editor
{
    /// <summary>
    /// Draws clear SceneView gizmos for <see cref="HubRoomAnchorBinding"/> Slots, Tracks, and Zones.
    /// </summary>
    public static class HubRoomBindingGizmoDrawer
    {
        [DrawGizmo(GizmoType.Selected | GizmoType.Active)]
        private static void DrawRoomBindingGizmos(HubRoomAnchorBinding binding, GizmoType gizmoType)
        {
            if (binding == null)
                return;

            Transform root = binding.transform;

            if (binding.Slots != null)
            {
                for (int i = 0; i < binding.Slots.Length; i++)
                {
                    var s = binding.Slots[i];
                    Vector3 worldPos = s.anchorTransform != null
                        ? s.anchorTransform.TransformPoint(s.localOffset)
                        : root.TransformPoint(s.localOffset);

                    Gizmos.color = s.festivalPolicy switch
                    {
                        HubSlotFestivalPolicy.FestivalOverridesPersonal => new Color(1f, 0.55f, 0.2f, 0.9f),
                        HubSlotFestivalPolicy.PersonalOverridesFestival => new Color(0.3f, 0.95f, 0.55f, 0.9f),
                        _ => new Color(0.35f, 0.8f, 1f, 0.9f)
                    };
                    Gizmos.DrawWireSphere(worldPos, 0.32f);
                    Handles.Label(worldPos + Vector3.up * 0.45f, $"{s.slotId} ({s.festivalPolicy})");
                }
            }

            if (binding.Tracks != null)
            {
                Gizmos.color = new Color(0.95f, 0.85f, 0.25f, 0.9f);
                for (int i = 0; i < binding.Tracks.Length; i++)
                {
                    var t = binding.Tracks[i];
                    Vector3 a = root.TransformPoint(t.startLocal);
                    Vector3 b = root.TransformPoint(t.endLocal);
                    Gizmos.DrawLine(a, b);
                    Gizmos.DrawSphere(a, 0.14f);
                    Gizmos.DrawSphere(b, 0.14f);
                    Handles.Label((a + b) * 0.5f + Vector3.up * 0.35f, $"Track:{t.trackId}");
                }
            }

            if (binding.Zones != null)
            {
                Gizmos.color = new Color(0.45f, 0.95f, 0.8f, 0.55f);
                for (int i = 0; i < binding.Zones.Length; i++)
                {
                    var z = binding.Zones[i];
                    Vector3 centerLocal = (z.boundsMin + z.boundsMax) * 0.5f;
                    Vector3 sizeLocal = new Vector3(
                        Mathf.Abs(z.boundsMax.x - z.boundsMin.x),
                        Mathf.Abs(z.boundsMax.y - z.boundsMin.y),
                        Mathf.Abs(z.boundsMax.z - z.boundsMin.z));
                    Matrix4x4 prev = Gizmos.matrix;
                    Gizmos.matrix = root.localToWorldMatrix;
                    Gizmos.DrawWireCube(centerLocal, sizeLocal);
                    Gizmos.matrix = prev;
                    Handles.Label(root.TransformPoint(centerLocal + Vector3.up * (sizeLocal.y * 0.5f + 0.3f)), $"Zone:{z.zoneId}");
                }
            }
        }
    }
}
