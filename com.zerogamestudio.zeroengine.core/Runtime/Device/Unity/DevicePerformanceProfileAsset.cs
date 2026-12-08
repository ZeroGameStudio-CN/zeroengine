using UnityEngine;

namespace ZeroEngine.Device.Unity
{
    [CreateAssetMenu(fileName = "DevicePerformanceProfile", menuName = "ZeroEngine/Device/Performance Profile")]
    public sealed class DevicePerformanceProfileAsset : ScriptableObject
    {
        [SerializeField] private DevicePerformanceProfile profile = new();

        public DevicePerformanceRating Evaluate(DeviceCapabilities capabilities) => profile.Evaluate(capabilities);
    }
}
