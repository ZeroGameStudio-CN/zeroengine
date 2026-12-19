using System.Runtime.CompilerServices;
using UnityEngine;
using ZeroEngine.Combat.Core;

[assembly: InternalsVisibleTo("ZeroEngine.Combat.Physics2D.Tests.Editor")]

namespace ZeroEngine.Combat.Physics2D
{
    public static class CombatPhysics2DConversions
    {
        public static CombatVector3 ToPlanarCombatVector3(this Vector2 value) => new(value.x, value.y, 0f);
        public static CombatVector3 ToPlanarCombatVector3(this Vector3 value) => new(value.x, value.y, 0f);
        public static Vector2 ToVector2(this CombatVector3 value) => new(value.X, value.Y);

        /// <summary>
        /// Projects an arbitrary Unity quaternion onto a strict planar Z-axis rotation so 2D anticipation
        /// volumes always match Physics2D's XY-plane orientation.
        /// </summary>
        public static CombatQuaternion ToPlanarCombatQuaternion(this Quaternion value)
        {
            float halfRad = value.eulerAngles.z * (Mathf.Deg2Rad * 0.5f);
            return new CombatQuaternion(0f, 0f, Mathf.Sin(halfRad), Mathf.Cos(halfRad));
        }

        public static Quaternion ToUnityQuaternion2D(this CombatQuaternion value) => new(value.X, value.Y, value.Z, value.W);
    }
}
