using UnityEngine;

namespace ZeroEngine.Inspector.Samples
{
    public enum StudioLightMode { Soft, Rim, Spot }

    [CreateAssetMenu(menuName="ZeroEngine/Inspector/Studio Light Profile")]
    public sealed class StudioLightProfile : ScriptableObject
    {
        [Tooltip("Relative fixture output")] public float intensity = .72f;
        [Tooltip("Minimum and maximum beam angle, in degrees")] public Vector2 beamRange = new Vector2(18,62);
        public StudioLightMode mode = StudioLightMode.Rim;
        public bool shadows = true;
    }
}
