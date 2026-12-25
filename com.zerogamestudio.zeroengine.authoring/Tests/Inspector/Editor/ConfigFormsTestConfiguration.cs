using System;
using UnityEngine;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class ConfigFormsTestConfiguration : ScriptableObject
    {
        [Serializable] public struct Entry { public string name; public float weight; }
        public float cooldown = 4;
        [NonSerialized] internal bool limitDuringSave;
        private void OnValidate()
        {
            if (limitDuringSave && cooldown > .5f) cooldown = .5f;
        }

        public int keep = 9;
        public Vector2 interval = new Vector2(2,8);
        public bool shadows = true;
        public Entry[] steps = { new() { name = "Alpha", weight = 1 }, new() { name = "Beta", weight = 2 } };
    }
}
