using UnityEngine;

namespace ZeroEngine.Combat.Projectiles
{
    /// <summary>
    /// Explicit opt-in surface blocker marker for entity-attached colliders (such as giant boss hands,
    /// deployable shields, or moving solid platforms) under <see cref="BeamSurfaceClipPolicy.StaticAndMarkedBlockers"/>.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("ZeroEngine/Combat/Beam Surface Blocker")]
    public sealed class BeamSurfaceBlocker : MonoBehaviour, IBeamSurfaceBlocker
    {
        [SerializeField] private bool blocksBeams = true;
        [SerializeField] private bool applyToChildren = false;

        public bool BlocksBeams => isActiveAndEnabled && blocksBeams;
        public bool ApplyToChildren => applyToChildren;

        public void SetBlocksBeams(bool enabled) => blocksBeams = enabled;
        public void SetApplyToChildren(bool enabled) => applyToChildren = enabled;
    }
}
