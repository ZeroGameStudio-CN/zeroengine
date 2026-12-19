using System.Runtime.CompilerServices;
using UnityEngine;
using ZeroEngine.Combat.Core;

[assembly: InternalsVisibleTo("ZeroEngine.Combat.Physics3D.Tests.Editor")]

namespace ZeroEngine.Combat.Physics3D
{
    public static class CombatPhysics3DConversions
    {
        public static CombatVector3 ToSpatialCombatVector3(this Vector3 value) => new(value.x, value.y, value.z);
        public static Vector3 ToVector3(this CombatVector3 value) => new(value.X, value.Y, value.Z);
        public static CombatQuaternion ToSpatialCombatQuaternion(this Quaternion value) => new(value.x, value.y, value.z, value.w);
        public static Quaternion ToUnityQuaternion3D(this CombatQuaternion value) => new(value.X, value.Y, value.Z, value.W);
    }
}
