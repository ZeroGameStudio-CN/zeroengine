using UnityEngine;

namespace ZeroEngine.Inspector.Samples
{
    [AddComponentMenu("ZeroEngine/Inspector Samples/Studio Light Rig")]
    public sealed class StudioLightRig : MonoBehaviour
    {
        [Tooltip("Horizontal and vertical displacement of the aim point in local space, in metres.")]
        public Vector2 aimOffset = new(.5f, -.25f);
        public float distance = 4;
        public bool showAim = true;

        private void OnDrawGizmosSelected()
        {
            if (!showAim) return;
            var point = transform.TransformPoint(new Vector3(aimOffset.x, aimOffset.y, distance));
            var previous = Gizmos.color;
            Gizmos.color = new Color(.5f, .78f, 1f);
            Gizmos.DrawLine(transform.position, point);
            Gizmos.DrawWireSphere(point, .08f);
            Gizmos.color = previous;
        }
    }
}
