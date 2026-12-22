using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    public static class HubUnityMathExtensions
    {
        public static Vector3 ToUnity(this HubVec3 v) => new Vector3(v.X, v.Y, v.Z);
        public static HubVec3 ToHub(this Vector3 v) => new HubVec3(v.x, v.y, v.z);

        public static Bounds ToUnity(this HubBounds3 b) => new Bounds(b.Center.ToUnity(), b.Size.ToUnity());
        public static HubBounds3 ToHub(this Bounds b) => new HubBounds3(b.min.ToHub(), b.max.ToHub());

        public static void ApplyLocalPose(Transform target, HubLocalPose pose, Vector3 baseLocalOffset)
        {
            ApplyLocalPose(target, pose, baseLocalOffset, HubZoneOrientation.FloorXZ);
        }

        public static void ApplyLocalPose(Transform target, HubLocalPose pose, Vector3 baseLocalOffset, HubZoneOrientation orientation)
        {
            if (target == null)
                return;

            target.localPosition = baseLocalOffset + pose.Position.ToUnity();
            target.localRotation = Quaternion.Euler(pose.EulerAngles.ToUnity());
            Vector3 scale = pose.Scale.ToUnity();
            if (scale.sqrMagnitude < 1e-6f)
                scale = Vector3.one;
            if (orientation == HubZoneOrientation.WallZY)
            {
                scale.x = Mathf.Abs(scale.x);
                scale.z = pose.FlipX ? -Mathf.Abs(scale.z) : Mathf.Abs(scale.z);
            }
            else
            {
                scale.x = pose.FlipX ? -Mathf.Abs(scale.x) : Mathf.Abs(scale.x);
            }
            target.localScale = scale;
        }
    }
}
