using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    [CreateAssetMenu(
        fileName = "DisplayPolicy",
        menuName = "ZeroEngine/Services/Display Policy",
        order = 10)]
    public sealed class DisplayPolicyAsset : ScriptableObject
    {
        [SerializeField] private DisplayPolicy policy = DisplayPolicy.CreateDefault();

        public DisplayPolicy Policy => policy;

        public DisplayPolicy CreateRuntimePolicy() =>
            policy != null ? policy.Clone() : DisplayPolicy.CreateDefault();

        public IReadOnlyList<string> Validate()
        {
            var warnings = new List<string>();
            if (policy == null)
            {
                warnings.Add("DisplayPolicy payload is null; defaults will be used.");
                return warnings;
            }

            policy.Validate(warnings);
            return warnings;
        }
    }
}
