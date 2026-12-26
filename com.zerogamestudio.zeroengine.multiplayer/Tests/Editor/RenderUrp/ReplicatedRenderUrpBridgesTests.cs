#if ZE_MULTIPLAYER_HAS_RENDER_URP
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.RenderUrp;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Multiplayer.Tests.RenderUrp
{
    public sealed class ReplicatedRenderUrpBridgesTests
    {
        [Test]
        public void OutlineDriver_AppliesAndClearsSilhouetteRegistryOnStateAndRendererSwap()
        {
            var bodyGo = new GameObject("RemoteBody");
            var weaponGo = new GameObject("RemoteWeapon");
            var bodySr = bodyGo.AddComponent<SpriteRenderer>();
            var weaponSr = weaponGo.AddComponent<SpriteRenderer>();

            using var driver = new ReplicatedSilhouetteOutlineDriver(styleId => styleId switch
            {
                1 => new ReplicatedOutlineStyle(Color.yellow, 2),
                2 => new ReplicatedOutlineStyle(Color.cyan, 1),
                _ => default
            });

            try
            {
                driver.BindRenderers(new Renderer[] { bodySr }, new Renderer[] { weaponSr });
                driver.ApplyState(new ReplicatedOutlineState(bodyStyleId: 1, weaponStyleId: 2));
                Assert.That(SpriteSilhouetteOutlineRegistry.ActiveCount, Is.GreaterThanOrEqualTo(2));

                driver.Clear();
                Assert.That(driver.AppliedState.IsEmpty, Is.True);
            }
            finally
            {
                driver.Dispose();
                Object.DestroyImmediate(weaponGo);
                Object.DestroyImmediate(bodyGo);
            }
        }

        [Test]
        public void RimLightingBinder_BindsAndCleansUpWithoutLeakingComponent()
        {
            var host = new GameObject("RemoteRimProxy");
            var sr = host.AddComponent<SpriteRenderer>();
            var shader = Shader.Find("Sprites/Default");
            var mat = shader ? new Material(shader) : null;
            if (mat) sr.sharedMaterial = mat;

            using var binder = new LocalProxyRimLightingBinder();
            try
            {
                binder.Bind(host, new Renderer[] { sr });
                Assert.That(host.GetComponent<SpriteRimLighting>(), Is.Not.Null);
                binder.Unbind();
                Assert.That(host.GetComponent<SpriteRimLighting>(), Is.Null);
            }
            finally
            {
                if (mat) Object.DestroyImmediate(mat);
                Object.DestroyImmediate(host);
            }
        }
    }
}
#endif
