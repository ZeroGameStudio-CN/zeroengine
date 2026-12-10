using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Render.Urp;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests
{
    // Permanent contract: a copied posed shell fragments independently, with caller time and bounded reuse.
    public sealed class IceShellFragmentsTests
    {
        [Test]
        public void IceShell_IsCoreRenderOwned_WithoutUrpOrEditorDependency()
        {
            var assembly = typeof(IceShellFragments).Assembly;
            Assert.That(assembly.GetName().Name, Is.EqualTo("ZeroEngine.Render"));
            Assert.That(assembly.GetReferencedAssemblies().Select(value => value.Name),
                Does.Not.Contain("ZeroEngine.Render.Urp").And.Not.Contain("UnityEditor"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Shell_CopiesPose_AndSeparatesWithoutFollowingActor(bool mirrored)
        {
            var actor = new GameObject("SyntheticIceBody"); var output = new GameObject("SyntheticIceShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var body = actor.AddComponent<SpriteRenderer>(); body.sprite = sprite; body.flipX = mirrored;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>();
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            Assert.That(shader && shader.isSupported && !ShaderUtil.ShaderHasError(shader), Is.True);
            var material = new Material(shader); view.sharedMaterial = material;
            using var shell = new IceShellFragments(filter, view);
            try
            {
                actor.transform.position = new Vector3(5, 3, 0); actor.transform.localScale = new Vector3(mirrored ? -2 : 2, 3, 1);
                Assert.That(shell.Capture(body, 12, 1f, new Vector2(4, 3)), Is.True);
                Assert.That(shell.PieceCount, Is.InRange(4, IceShellFragments.MaximumPieces));
                Assert.That(filter.sharedMesh.vertexCount, Is.GreaterThan(3).And.LessThanOrEqualTo(IceShellFragments.MaximumVertices));
                var captured = filter.sharedMesh.vertices;
                var expected = body.bounds;
                Assert.That(captured.All(p => p.x >= expected.min.x - .001f && p.x <= expected.max.x + .001f && p.y >= expected.min.y - .001f && p.y <= expected.max.y + .001f), Is.True);
                actor.transform.position += new Vector3(20, 30, 0); actor.transform.localScale = Vector3.one * 9;
                shell.Step(0f); Assert.That(filter.sharedMesh.vertices, Is.EqualTo(captured), "A paused shell must not follow the thawed actor.");
                shell.Step(.3f); var moved = filter.sharedMesh.vertices; Assert.That(moved, Is.Not.EqualTo(captured));
                shell.Step(.3f); Assert.That(filter.sharedMesh.vertices, Is.EqualTo(moved));
                shell.Step(1f); Assert.That(shell.IsVisible, Is.False);
                shell.Clear(); Assert.That(filter.sharedMesh, Is.Null); Assert.That(shell.PieceCount, Is.Zero);
                Assert.That(shell.Capture(body, 999, .5f, body.bounds.center), Is.True);
                Assert.That(shell.PieceCount, Is.LessThanOrEqualTo(IceShellFragments.MaximumPieces));
                shell.Clear(); Assert.That(shell.IsVisible, Is.False);
                Assert.That(shell.Capture(null, 12, 1f, Vector2.zero), Is.False); Assert.That(shell.IsVisible, Is.False);
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_CopiesMutableMesh_AndPreservesSourceAndAtlasUvs()
        {
            var actor = new GameObject("SyntheticMeshBody"); var output = new GameObject("SyntheticMeshIce");
            var source = new Mesh { vertices = new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(0, 2, 0) }, uv = new[] { new Vector2(.2f, .3f), new Vector2(.6f, .3f), new Vector2(.4f, .8f) }, triangles = new[] { 0, 1, 2 } };
            var body = actor.AddComponent<MeshRenderer>(); actor.AddComponent<MeshFilter>().sharedMesh = source;
            var shader = BodyVisualResourcesLoader.LoadIceFragments(); var material = new Material(shader); body.sharedMaterial = material;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>(); view.sharedMaterial = material;
            using var shell = new IceShellFragments(filter, view);
            try
            {
                var before = source.vertices; Assert.That(shell.Capture(body, 8, 1f, Vector2.zero), Is.True);
                Assert.That(source.vertices, Is.EqualTo(before)); Assert.That(filter.sharedMesh.uv.All(p => p.x >= .1999f && p.x <= .6001f && p.y >= .2999f && p.y <= .8001f), Is.True);
                var copied = filter.sharedMesh.vertices; source.vertices = before.Select(p => p * 10).ToArray(); source.RecalculateBounds();
                shell.Step(0); Assert.That(filter.sharedMesh.vertices, Is.EqualTo(copied));
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(source); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_ScaleRotationAndFloor_AreContinuousWithoutClipping()
        {
            var actor = new GameObject("SyntheticContinuousBody"); var output = new GameObject("SyntheticContinuousShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var body = actor.AddComponent<SpriteRenderer>(); body.sprite = sprite;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>();
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            var material = new Material(shader); view.sharedMaterial = material;
            using var shell = new IceShellFragments(filter, view);
            try
            {
                actor.transform.position = new Vector3(2, 1, 0); actor.transform.localScale = new Vector3(2, 3, 1);
                Assert.That(shell.Capture(body, 16, 1f, new Vector2(1.5f, 1.2f)), Is.True);
                float floorY = body.bounds.min.y;

                shell.Step(.004f);
                var prev = filter.sharedMesh.vertices;
                float maxDelayJump = 0f;
                for (float t = .006f; t <= .076f; t += .002f)
                {
                    shell.Step(t);
                    var cur = filter.sharedMesh.vertices;
                    for (int i = 0; i < cur.Length; i++)
                    {
                        float d = Vector3.Distance(prev[i], cur[i]);
                        if (d > maxDelayJump) maxDelayJump = d;
                    }
                    prev = cur;
                }
                Assert.That(maxDelayJump, Is.LessThan(.08f), "Delay-end handoff must remain continuous without attitude pop.");

                shell.Step(.636f); var beforeMelt = filter.sharedMesh.vertices;
                shell.Step(.644f); var afterMelt = filter.sharedMesh.vertices;
                float maxMeltJump = 0f;
                for (int i = 0; i < beforeMelt.Length; i++)
                {
                    float d = Vector3.Distance(beforeMelt[i], afterMelt[i]);
                    if (d > maxMeltJump) maxMeltJump = d;
                }
                Assert.That(maxMeltJump, Is.LessThan(.08f), "Melt-tail onset at age 0.64 must not snap scale.");

                var tris = filter.sharedMesh.GetTriangles(0);
                float EdgeSum(Vector3[] v)
                {
                    float sum = 0f;
                    for (int i = 0; i < tris.Length; i += 3)
                        sum += Vector3.Distance(v[tris[i]], v[tris[i + 1]]) + Vector3.Distance(v[tris[i + 1]], v[tris[i + 2]]) + Vector3.Distance(v[tris[i + 2]], v[tris[i]]);
                    return sum;
                }
                shell.Step(.65f); float span65 = EdgeSum(filter.sharedMesh.vertices);
                shell.Step(.80f); float span80 = EdgeSum(filter.sharedMesh.vertices);
                shell.Step(.95f); float span95 = EdgeSum(filter.sharedMesh.vertices);
                Assert.That(span80, Is.LessThan(span65), "Chunks should shrink smoothly during melt tail.");
                Assert.That(span95, Is.LessThan(span80), "Chunks should keep shrinking toward end of life.");

                foreach (float t in new[] { .02f, .08f, .20f, .38f, .55f, .72f, .88f, .95f })
                {
                    shell.Step(t);
                    var verts = filter.sharedMesh.vertices;
                    Assert.That(verts.All(v => v.y >= floorY - .001f), Is.True, $"Vertex dipped below floor plane at t={t}.");
                }
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_VoronoiClipping_IsTranslationInvariantFarFromOrigin()
        {
            var nearActor = new GameObject("NearBody"); var nearOut = new GameObject("NearShell");
            var farActor = new GameObject("FarBody"); var farOut = new GameObject("FarShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            var material = new Material(shader);
            var nearBody = nearActor.AddComponent<SpriteRenderer>(); nearBody.sprite = sprite;
            var farBody = farActor.AddComponent<SpriteRenderer>(); farBody.sprite = sprite;
            var nearFilter = nearOut.AddComponent<MeshFilter>(); var nearView = nearOut.AddComponent<MeshRenderer>(); nearView.sharedMaterial = material;
            var farFilter = farOut.AddComponent<MeshFilter>(); var farView = farOut.AddComponent<MeshRenderer>(); farView.sharedMaterial = material;
            using var nearShell = new IceShellFragments(nearFilter, nearView);
            using var farShell = new IceShellFragments(farFilter, farView);
            try
            {
                var nearPos = new Vector3(5f, 3f, 0f);
                var farPos = new Vector3(50000f, 30000f, 0f);
                var shift = farPos - nearPos;
                nearActor.transform.position = nearPos; nearOut.transform.position = nearPos;
                farActor.transform.position = farPos; farOut.transform.position = farPos;
                nearActor.transform.localScale = new Vector3(2f, 3f, 1f);
                farActor.transform.localScale = new Vector3(2f, 3f, 1f);
                var nearImpact = new Vector2(4.2f, 3.4f);
                var farImpact = nearImpact + (Vector2)shift;

                Assert.That(nearShell.Capture(nearBody, 14, 1f, nearImpact), Is.True);
                Assert.That(farShell.Capture(farBody, 14, 1f, farImpact), Is.True);
                Assert.That(farShell.PieceCount, Is.EqualTo(nearShell.PieceCount));
                var nv = nearFilter.sharedMesh.vertices;
                var fv = farFilter.sharedMesh.vertices;
                Assert.That(fv.Length, Is.EqualTo(nv.Length));
                for (int i = 0; i < nv.Length; i++)
                    Assert.That(Vector3.Distance(nv[i], fv[i]), Is.LessThan(.01f), $"Vertex {i} drifted far from origin.");
            }
            finally { Object.DestroyImmediate(nearActor); Object.DestroyImmediate(nearOut); Object.DestroyImmediate(farActor); Object.DestroyImmediate(farOut); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_HandlesDisposedSingularNonUniformAndFlipY()
        {
            var actor = new GameObject("EdgeCaseBody"); var output = new GameObject("EdgeCaseShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var body = actor.AddComponent<SpriteRenderer>(); body.sprite = sprite;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>();
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            var material = new Material(shader); view.sharedMaterial = material;
            var disposedShell = new IceShellFragments(filter, view);
            disposedShell.Dispose();
            using var activeShell = new IceShellFragments(filter, view);
            try
            {
                actor.transform.position = new Vector3(1f, 2f, 0f);
                Assert.That(activeShell.Capture(body, 10, 1f, new Vector2(1f, 2f)), Is.True);
                var activeMesh = filter.sharedMesh;
                Assert.That(disposedShell.Capture(body, 10, 1f, new Vector2(1f, 2f)), Is.False);
                Assert.That(filter.sharedMesh, Is.SameAs(activeMesh));
                Assert.That(view.enabled, Is.True);

                output.transform.localScale = new Vector3(0f, 1f, 1f);
                Assert.That(activeShell.Capture(body, 10, 1f, new Vector2(1f, 2f)), Is.False);

                output.transform.localScale = new Vector3(2f, .5f, 1f);
                Assert.That(activeShell.Capture(body, 10, 1f, new Vector2(1f, 2f)), Is.True);
                var gpuNormalMat = output.transform.worldToLocalMatrix.transpose;
                foreach (var n in filter.sharedMesh.normals)
                {
                    var worldN = gpuNormalMat.MultiplyVector(n).normalized;
                    Assert.That(worldN.z, Is.GreaterThan(.5f), "Inverse-transpose normal reconstruction must point forward.");
                }

                output.transform.localScale = Vector3.one;
                body.flipY = true;
                Assert.That(activeShell.Capture(body, 10, 1f, new Vector2(1f, 2f)), Is.True);
                var expected = body.bounds;
                Assert.That(filter.sharedMesh.vertices.All(p => p.x >= expected.min.x - .001f && p.x <= expected.max.x + .001f && p.y >= expected.min.y - .001f && p.y <= expected.max.y + .001f), Is.True);
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_ProbesRealFloorWallAndLedge_WithDeterministicStep()
        {
            var actor = new GameObject("AirborneBody"); var output = new GameObject("AirborneShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var body = actor.AddComponent<SpriteRenderer>(); body.sprite = sprite;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>();
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            var material = new Material(shader); view.sharedMaterial = material;
            using var shell = new IceShellFragments(filter, view);
            try
            {
                actor.transform.position = new Vector3(1.5f, 4f, 0f);
                actor.transform.localScale = new Vector3(2f, 2f, 1f);
                const float realFloor = 0f;
                const float wallX = -1.2f;
                bool ProbeFloor(float x, float startY, out IceShellFragments.GroundSurface s)
                {
                    if (x <= 5.5f) { s = new IceShellFragments.GroundSurface(realFloor, Vector2.up); return true; }
                    s = default; return false;
                }
                bool ProbeWall(Vector2 origin, float dirX, float dist, out float hitX)
                {
                    if (dirX < 0f && origin.x > wallX && origin.x - dist <= wallX) { hitX = wallX; return true; }
                    hitX = 0f; return false;
                }
                Assert.That(shell.Capture(body, 16, 2.35f, new Vector2(2f, 4f), ProbeFloor, ProbeWall, true), Is.True);

                shell.Step(1.1f);
                var landed = filter.sharedMesh.vertices;
                Assert.That(landed.Min(v => v.y), Is.LessThan(body.bounds.min.y - 1.5f), "Airborne shell must fall to real floor.");
                Assert.That(landed.Where(v => v.x <= 5.2f).All(v => v.y >= realFloor - .002f), Is.True, "Platform-supported vertices must not clip below realFloor.");
                Assert.That(landed.All(v => v.x >= wallX - .45f), Is.True, "Wall probe should deflect leftward travel.");

                shell.Step(.35f);
                shell.Step(1.1f);
                Assert.That(filter.sharedMesh.vertices, Is.EqualTo(landed));

                shell.Step(1.75f);
                var alphas = filter.sharedMesh.colors.Select(c => c.a).ToArray();
                Assert.That(alphas.Max() - alphas.Min(), Is.GreaterThan(.05f), "Linger melt should stagger across chunks.");
                shell.Step(2.35f);
                Assert.That(shell.IsVisible, Is.False);
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_LingerMelt_FlattensDownwardInFloorSpace_WithoutVerticalSpikes()
        {
            var actor = new GameObject("FlatMeltBody"); var output = new GameObject("FlatMeltShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var body = actor.AddComponent<SpriteRenderer>(); body.sprite = sprite;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>();
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            var material = new Material(shader); view.sharedMaterial = material;
            using var shell = new IceShellFragments(filter, view);
            try
            {
                actor.transform.position = new Vector3(0f, 1.5f, 0f);
                actor.transform.localScale = new Vector3(2f, 2f, 1f);
                const float realFloor = 0f;
                bool ProbeFloor(float x, float startY, out IceShellFragments.GroundSurface s)
                {
                    s = new IceShellFragments.GroundSurface(realFloor, Vector2.up);
                    return true;
                }
                Assert.That(shell.Capture(body, 20, 1.65f, new Vector2(0f, 1.5f), ProbeFloor, null, true), Is.True);

                shell.Step(.75f);
                var settledVerts = filter.sharedMesh.vertices;
                float settledHeight = settledVerts.Max(v => v.y) - realFloor;
                Assert.That(settledVerts.All(v => v.y >= realFloor - .002f), Is.True, "Settled vertices must stay on or above floor.");

                shell.Step(1.45f);
                var meltedVerts = filter.sharedMesh.vertices;
                float meltedHeight = meltedVerts.Max(v => v.y) - realFloor;
                Assert.That(meltedVerts.All(v => v.y >= realFloor - .002f), Is.True, "Melting vertices must stay anchored on or above floor.");
                Assert.That(meltedHeight, Is.LessThan(settledHeight * .88f), "Floor-space melt must flatten chunks downward instead of standing vertically.");
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }

        [Test]
        public void Shell_OverOpenPit_WithFloorProbe_FallsFreelyWithoutPhantomFloorBounce()
        {
            var actor = new GameObject("PitBody"); var output = new GameObject("PitShell");
            var texture = new Texture2D(16, 32); var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 32), new Vector2(.5f, .5f), 16f);
            var body = actor.AddComponent<SpriteRenderer>(); body.sprite = sprite;
            var filter = output.AddComponent<MeshFilter>(); var view = output.AddComponent<MeshRenderer>();
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            var material = new Material(shader); view.sharedMaterial = material;
            using var shell = new IceShellFragments(filter, view);
            try
            {
                actor.transform.position = new Vector3(0f, 4f, 0f);
                actor.transform.localScale = new Vector3(2f, 2f, 1f);
                bool NoFloor(float x, float startY, out IceShellFragments.GroundSurface s) { s = default; return false; }
                Assert.That(shell.Capture(body, 12, 1.65f, new Vector2(0f, 4f), NoFloor, null, true), Is.True);
                shell.Step(1.35f);
                var fallen = filter.sharedMesh.vertices;
                Assert.That(fallen.Max(v => v.y), Is.LessThan(body.bounds.min.y - 3f),
                    "Shards shattered over an open pit must fall freely below old feet without bouncing on a phantom floor.");
            }
            finally { Object.DestroyImmediate(actor); Object.DestroyImmediate(output); Object.DestroyImmediate(sprite); Object.DestroyImmediate(texture); Object.DestroyImmediate(material); }
        }
    }
}
