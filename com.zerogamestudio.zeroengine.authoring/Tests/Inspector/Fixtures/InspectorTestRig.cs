using UnityEngine;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class InspectorTestRig : MonoBehaviour
    {
        public Vector2 aim = new(.5f, -.25f);
        public bool enabledBeam = true;
        public ScriptableObject linkedProfile;
        [Range(0, 10)] public float authoredRange = 4;
    }
}
