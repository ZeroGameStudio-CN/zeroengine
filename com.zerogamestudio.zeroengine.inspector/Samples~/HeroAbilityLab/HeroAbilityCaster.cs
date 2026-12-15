using UnityEngine;

namespace ZeroEngine.Inspector.Samples.HeroAbilityLab
{
    [AddComponentMenu("ZeroEngine/Inspector Samples/Hero Ability Caster")]
    public sealed class HeroAbilityCaster : MonoBehaviour
    {
        public HeroAbilityProfile primaryAbility;

        [Tooltip("Local horizontal/vertical spawn offset for projectiles and hitboxes, in metres.")]
        public Vector2 castOriginOffset = new Vector2(0.45f, 1.15f);

        [Tooltip("Preview cone arc in degrees.")]
        public float previewArcDegrees = 75f;

        public bool showPreviewGizmo = true;

        private void OnDrawGizmosSelected()
        {
            if (!showPreviewGizmo) return;
            Vector3 origin = transform.TransformPoint(new Vector3(castOriginOffset.x, castOriginOffset.y, 0f));
            float reach = primaryAbility != null ? Mathf.Max(0.5f, primaryAbility.effectiveRange.y) : 4f;
            Color previous = Gizmos.color;
            Gizmos.color = primaryAbility != null ? primaryAbility.accentColor : new Color(0.35f, 0.78f, 1f, 1f);
            Gizmos.DrawWireSphere(origin, 0.14f);
            Gizmos.DrawLine(origin, origin + transform.forward * reach);
            Gizmos.color = previous;
        }
    }
}
