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
        public void OutlineDriver_UnchangedBindRenderers_IsZeroOpAndDiffClearsOnlyRemovedRenderers()
        {
            var bodyA = new GameObject("BodyA").AddComponent<SpriteRenderer>();
            var bodyB = new GameObject("BodyB").AddComponent<SpriteRenderer>();
            var applier = new CountingOutlineApplier();

            using var driver = new ReplicatedSilhouetteOutlineDriver(
                styleId => styleId == 1 ? new ReplicatedOutlineStyle(Color.yellow, 2) : default,
                applier);

            try
            {
                driver.BindRenderers(new Renderer[] { bodyA });
                driver.ApplyState(new ReplicatedOutlineState(bodyStyleId: 1, weaponStyleId: 0));
                int applyAfterInit = applier.ApplyCount;
                int clearAfterInit = applier.ClearCount;
                Assert.That(applyAfterInit, Is.EqualTo(1));
                Assert.That(clearAfterInit, Is.EqualTo(0));

                // Repeated identical per-frame BindRenderers must NOT clear or reapply (zero RT/MPB churn).
                driver.BindRenderers(new Renderer[] { bodyA });
                driver.BindRenderers(new Renderer[] { bodyA });
                Assert.That(applier.ClearCount, Is.EqualTo(clearAfterInit));
                Assert.That(applier.ApplyCount, Is.EqualTo(applyAfterInit));

                // Adding a second renderer must NOT clear bodyA.
                driver.BindRenderers(new Renderer[] { bodyA, bodyB });
                Assert.That(applier.ClearCount, Is.EqualTo(clearAfterInit));
                Assert.That(applier.LastCleared, Is.Null);

                // Removing bodyA clears ONLY bodyA, never bodyB.
                driver.BindRenderers(new Renderer[] { bodyB });
                Assert.That(applier.ClearCount, Is.EqualTo(clearAfterInit + 1));
                Assert.That(applier.LastCleared, Is.SameAs(bodyA));

                // HasActiveOutline & Reapply coordinate external MPB writers without stale suppression.
                Assert.That(driver.HasActiveOutline(bodyB), Is.True);
                Assert.That(driver.HasActiveOutline(bodyA), Is.False);
                int beforeReapply = applier.ApplyCount;
                driver.Reapply();
                Assert.That(applier.ApplyCount, Is.EqualTo(beforeReapply + 1));
            }
            finally
            {
                driver.Dispose();
                Object.DestroyImmediate(bodyB.gameObject);
                Object.DestroyImmediate(bodyA.gameObject);
            }
        }

        private sealed class CountingOutlineApplier : IReplicatedOutlineApplier
        {
            public int ApplyCount { get; private set; }
            public int ClearCount { get; private set; }
            public Renderer LastCleared { get; private set; }

            public void Apply(Renderer renderer, in ReplicatedOutlineStyle style) => ApplyCount++;

            public void Clear(Renderer renderer)
            {
                ClearCount++;
                LastCleared = renderer;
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
