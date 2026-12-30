using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class GlobalVolumePresetHostTests
    {
        [Test]
        public void ApplyNullOrZeroWeight_DoesNotSpawnHostGameObject()
        {
            using var host = new GlobalVolumePresetHost("TestPresetHost_Null", 210f);
            host.Apply(null);
            Assert.IsFalse(host.IsActive);
            Assert.IsNull(host.Volume);
            Assert.IsNull(host.CurrentProfile);
            Assert.That(host.CurrentWeight, Is.EqualTo(0f));

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            try
            {
                host.Apply(profile, 0f);
                host.Apply(profile, float.NaN);
                host.Apply(profile, -0.5f);
                Assert.IsFalse(host.IsActive);
                Assert.IsNull(host.Volume);
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void ApplyAndSwitchProfiles_ReusesDontSaveGlobalVolume_AndClearDisablesCleanly()
        {
            var profileA = ScriptableObject.CreateInstance<VolumeProfile>();
            var profileB = ScriptableObject.CreateInstance<VolumeProfile>();
            try
            {
                using var host = new GlobalVolumePresetHost("TestPresetHost_Switch", 225f, layer: 2, dontDestroyOnLoad: false);
                host.Apply(profileA, 1.5f);

                Assert.IsTrue(host.IsActive);
                Assert.IsNotNull(host.Volume);
                var firstVolume = host.Volume;
                Assert.IsTrue(firstVolume.isGlobal);
                Assert.That(firstVolume.priority, Is.EqualTo(225f));
                Assert.That(firstVolume.gameObject.layer, Is.EqualTo(2));
                Assert.That(firstVolume.gameObject.hideFlags, Is.EqualTo(HideFlags.DontSave));
                Assert.AreSame(profileA, firstVolume.sharedProfile);
                Assert.That(firstVolume.weight, Is.EqualTo(1f));

                host.Apply(profileB, 0.65f);
                Assert.AreSame(firstVolume, host.Volume);
                Assert.AreSame(profileB, firstVolume.sharedProfile);
                Assert.That(firstVolume.weight, Is.EqualTo(0.65f).Within(0.0001f));

                host.Clear();
                Assert.IsFalse(host.IsActive);
                Assert.IsFalse(firstVolume.enabled);
                Assert.IsNull(firstVolume.sharedProfile);
                Assert.That(firstVolume.weight, Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(profileA);
                Object.DestroyImmediate(profileB);
            }
        }

        [Test]
        public void ExternalHostDestruction_SelfHealsOnNextApply_AndDisposeBlocksFurtherApply()
        {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            try
            {
                var host = new GlobalVolumePresetHost("TestPresetHost_Heal", 200f, dontDestroyOnLoad: false);
                host.Apply(profile, 0.8f);
                var initialGo = host.Volume.gameObject;
                Object.DestroyImmediate(initialGo);

                host.Apply(profile, 0.8f);
                Assert.IsTrue(host.IsActive);
                Assert.IsNotNull(host.Volume);
                Assert.AreSame(profile, host.Volume.sharedProfile);

                var rebuiltGo = host.Volume.gameObject;
                host.Dispose();
                host.Dispose();
                Assert.IsFalse(host.IsActive);
                Assert.IsNull(host.Volume);
                Assert.IsTrue(rebuiltGo == null);

                host.Apply(profile, 1f);
                Assert.IsFalse(host.IsActive);
                Assert.IsNull(host.Volume);
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }
    }
}
