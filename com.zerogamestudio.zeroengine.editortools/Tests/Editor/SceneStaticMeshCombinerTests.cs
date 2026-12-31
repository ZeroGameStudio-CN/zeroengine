using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.EditorTools.SceneOptimization;
using Object = UnityEngine.Object;

namespace ZeroEngine.EditorTools.Tests
{
    [TestFixture]
    public sealed class SceneStaticMeshCombinerTests
    {
        private readonly List<Object> _createdObjects = new();
        private Shader _fallbackShader;

        [SetUp]
        public void SetUp()
        {
            _fallbackShader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Hidden/InternalErrorShader")
                ?? Shader.Find("Standard");
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            }
            _createdObjects.Clear();
        }

        private Material CreateMaterial(string name)
        {
            var mat = new Material(_fallbackShader) { name = name };
            _createdObjects.Add(mat);
            return mat;
        }

        private GameObject CreateRoot(string name)
        {
            var go = new GameObject(name);
            _createdObjects.Add(go);
            return go;
        }

        private Mesh CreateGridMesh(string name, int cellsX, int cellsZ, float size = 4f, bool markNoLongerReadable = false)
        {
            int vx = cellsX + 1;
            int vz = cellsZ + 1;
            var verts = new Vector3[vx * vz];
            var normals = new Vector3[vx * vz];
            var colors = new Color32[vx * vz];
            var uvs = new Vector2[vx * vz];

            for (int z = 0; z < vz; z++)
            {
                for (int x = 0; x < vx; x++)
                {
                    int idx = z * vx + x;
                    float fx = (float)x / cellsX;
                    float fz = (float)z / cellsZ;
                    verts[idx] = new Vector3((fx - 0.5f) * size, Mathf.Sin(fx * Mathf.PI) * 0.15f, (fz - 0.5f) * size);
                    normals[idx] = Vector3.up;
                    colors[idx] = new Color32((byte)(fx * 255), (byte)(fz * 255), 180, 255);
                    uvs[idx] = new Vector2(fx, fz);
                }
            }

            var indices = new int[cellsX * cellsZ * 6];
            int p = 0;
            for (int z = 0; z < cellsZ; z++)
            {
                for (int x = 0; x < cellsX; x++)
                {
                    int i0 = z * vx + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + vx;
                    int i3 = i2 + 1;
                    indices[p++] = i0;
                    indices[p++] = i2;
                    indices[p++] = i1;
                    indices[p++] = i1;
                    indices[p++] = i2;
                    indices[p++] = i3;
                }
            }

            var mesh = new Mesh { name = name };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0, calculateBounds: true);
            if (markNoLongerReadable)
                mesh.UploadMeshData(markNoLongerReadable: true);
            _createdObjects.Add(mesh);
            return mesh;
        }

        [Test]
        public void ReadbackUtility_ClonesNonReadableMeshAndPreservesAttributes()
        {
            Mesh source = CreateGridMesh("NonReadableGrid", 4, 4, markNoLongerReadable: true);
            Assert.That(source.isReadable, Is.False);

            Mesh clone = EditorMeshReadbackUtility.CreateReadableClone(source);
            Assert.That(clone, Is.Not.Null);
            _createdObjects.Add(clone);

            Assert.That(clone.isReadable, Is.True);
            Assert.That(clone.vertexCount, Is.EqualTo(source.vertexCount));
            Assert.That(clone.GetIndexCount(0), Is.EqualTo(source.GetIndexCount(0)));
            Assert.That(clone.colors32.Length, Is.EqualTo(source.vertexCount));
            Assert.That(clone.normals.Length, Is.EqualTo(source.vertexCount));

            Mesh flipped = EditorMeshReadbackUtility.CreateReadableClone(source, flipTriangleWinding: true);
            Assert.That(flipped, Is.Not.Null);
            _createdObjects.Add(flipped);
            int[] origTris = clone.triangles;
            int[] flipTris = flipped.triangles;
            Assert.That(flipTris[0], Is.EqualTo(origTris[0]));
            Assert.That(flipTris[1], Is.EqualTo(origTris[2]));
            Assert.That(flipTris[2], Is.EqualTo(origTris[1]));
        }

        [Test]
        public void MeshSimplifier_ReducesTrianglesOnNonReadableMeshAndPreservesAttributes()
        {
            Mesh dense = CreateGridMesh("DenseGrid", 16, 16, size: 10f, markNoLongerReadable: true);
            int sourceTris = (int)(dense.GetIndexCount(0) / 3u);
            Assert.That(sourceTris, Is.EqualTo(512));

            Mesh lod = SceneMeshSimplifier.Simplify(dense, 0.35f, new SceneMeshSimplifyOptions
            {
                PreserveVisualAttributes = true
            });
            Assert.That(lod, Is.Not.Null);
            _createdObjects.Add(lod);

            int lodTris = (int)(lod.GetIndexCount(0) / 3u);
            Assert.That(lodTris, Is.GreaterThanOrEqualTo(12));
            Assert.That(lodTris, Is.LessThan(sourceTris * 0.70f));
            Assert.That(lod.colors32.Length, Is.EqualTo(lod.vertexCount));
            Assert.That(lod.normals.Length, Is.EqualTo(lod.vertexCount));
        }

        [Test]
        public void Combiner_MergesSpatialPeersPreservesCollidersAndHandlesNegativeScale()
        {
            GameObject root = CreateRoot("CombineRoot");
            Material mat = CreateMaterial("MatA");
            Mesh mesh = CreateGridMesh("UnitTile", 2, 2, size: 2f, markNoLongerReadable: true);

            GameObject a = CreateChildRenderer(root.transform, "PropA", new Vector3(0f, 0f, 0f), Vector3.one, mesh, mat);
            a.AddComponent<BoxCollider>();
            GameObject b = CreateChildRenderer(root.transform, "PropB_Mirrored", new Vector3(4f, 0f, 0f), new Vector3(-1f, 1f, 1f), mesh, mat);
            GameObject excluded = CreateChildRenderer(root.transform, "PropExcluded", new Vector3(2f, 0f, 0f), Vector3.one, mesh, mat);

            SceneStaticMeshCombineReport report = SceneStaticMeshCombiner.CombineHierarchy(root.transform, new SceneStaticMeshCombineOptions
            {
                SpatialCellSize = 32f,
                AllowNegativeScale = true,
                ExcludePredicate = r => r.gameObject == excluded
            });

            Assert.That(report.SourceRendererCount, Is.EqualTo(3));
            Assert.That(report.ExcludedRendererCount, Is.EqualTo(1));
            Assert.That(report.CombinedSourceRendererCount, Is.EqualTo(2));
            Assert.That(report.CombinedBatchCount, Is.EqualTo(1));
            Assert.That(a.GetComponent<MeshRenderer>().enabled, Is.False);
            Assert.That(b.GetComponent<MeshRenderer>().enabled, Is.False);
            Assert.That(a.GetComponent<BoxCollider>().enabled, Is.True);
            Assert.That(excluded.GetComponent<MeshRenderer>().enabled, Is.True);

            Transform combinedTr = root.transform.Find("Combined_Static_0");
            Assert.That(combinedTr, Is.Not.Null);
            Mesh combinedMesh = combinedTr.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(combinedMesh, Is.Not.Null);
            _createdObjects.Add(combinedMesh);

            // Verify every combined triangle faces +Y (matching upward normals even for the mirrored prop).
            Vector3[] verts = combinedMesh.vertices;
            int[] tris = combinedMesh.triangles;
            for (int t = 0; t < tris.Length; t += 3)
            {
                Vector3 faceNormal = Vector3.Cross(verts[tris[t + 1]] - verts[tris[t]], verts[tris[t + 2]] - verts[tris[t]]);
                Assert.That(faceNormal.y, Is.GreaterThan(0f), $"Triangle {t / 3} had inverted winding.");
            }
        }

        [Test]
        public void Combiner_GeneratesLodGroupAndSimplifiedShadowProxy_WhileRespectingGroupKeys()
        {
            GameObject root = CreateRoot("LodShadowRoot");
            Material mat = CreateMaterial("MatB");
            Mesh dense = CreateGridMesh("DenseChunk", 14, 14, size: 8f, markNoLongerReadable: false);

            CreateChildRenderer(root.transform, "Bg_A", new Vector3(0f, 0f, 0f), Vector3.one, dense, mat);
            CreateChildRenderer(root.transform, "Bg_B", new Vector3(10f, 0f, 0f), Vector3.one, dense, mat);
            CreateChildRenderer(root.transform, "Fg_A", new Vector3(0f, 0f, 10f), Vector3.one, dense, mat);
            CreateChildRenderer(root.transform, "Fg_B", new Vector3(10f, 0f, 10f), Vector3.one, dense, mat);

            SceneStaticMeshCombineReport report = SceneStaticMeshCombiner.CombineHierarchy(root.transform, new SceneStaticMeshCombineOptions
            {
                SpatialCellSize = 48f,
                GenerateLodGroup = true,
                ApplyLodGroupToGroupedBatches = false,
                GenerateSimplifiedShadowProxy = true,
                ShadowProxyTriangleRatio = 0.25f,
                GroupKeyResolver = r => r.name.StartsWith("Fg_", StringComparison.Ordinal) ? "Foreground" : string.Empty,
                CombinedObjectNameFormatter = (groupKey, tag, seq) =>
                    string.IsNullOrEmpty(groupKey) ? $"Combined_Static_{seq}" : $"Combined_Blocker_{groupKey}_{seq}"
            });

            Assert.That(report.CombinedBatchCount, Is.EqualTo(2));
            Assert.That(report.LodGroupCount, Is.EqualTo(1), "Only non-grouped spatial batch should get LODGroup.");
            Assert.That(report.ShadowProxyCount, Is.EqualTo(2), "Both spatial and grouped batches should get shadow proxies.");
            Assert.That(report.ShadowProxyTriangles, Is.LessThan(report.ShadowProxySourceTriangles * 0.70f));

            Transform bgBatch = FindChildByPrefix(root.transform, "Combined_Static_");
            Transform fgBatch = FindChildByPrefix(root.transform, "Combined_Blocker_Foreground_");
            Assert.That(bgBatch, Is.Not.Null);
            Assert.That(fgBatch, Is.Not.Null);

            Assert.That(bgBatch.GetComponent<LODGroup>(), Is.Not.Null);
            Assert.That(fgBatch.GetComponent<LODGroup>(), Is.Null);
            Assert.That(bgBatch.GetComponent<MeshRenderer>().shadowCastingMode, Is.EqualTo(ShadowCastingMode.Off));
            Assert.That(fgBatch.GetComponent<MeshRenderer>().shadowCastingMode, Is.EqualTo(ShadowCastingMode.Off));

            Transform fgProxy = fgBatch.Find(fgBatch.name + "_ShadowProxy");
            Assert.That(fgProxy, Is.Not.Null);
            Assert.That(fgProxy.GetComponent<MeshRenderer>().shadowCastingMode, Is.EqualTo(ShadowCastingMode.ShadowsOnly));
        }

        private sealed class DummyMarkerBehaviour : MonoBehaviour { }

        [Test]
        public void Combiner_ClearsPureVisualSourceMeshFilters_PreservingCollidersAndScriptedObjects()
        {
            GameObject root = CreateRoot("LosslessStripRoot");
            Material mat = CreateMaterial("MatStrip");
            Mesh mesh = CreateGridMesh("StripTile", 3, 3, size: 3f);

            GameObject pureVisual = CreateChildRenderer(root.transform, "PureVisual", Vector3.zero, Vector3.one, mesh, mat);
            var mc = pureVisual.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;

            GameObject scripted = CreateChildRenderer(root.transform, "ScriptedProp", new Vector3(4f, 0f, 0f), Vector3.one, mesh, mat);
            scripted.AddComponent<DummyMarkerBehaviour>();

            SceneStaticMeshCombineReport report = SceneStaticMeshCombiner.CombineHierarchy(root.transform, new SceneStaticMeshCombineOptions
            {
                SpatialCellSize = 32f,
                ClearSourceMeshFilters = true,
                OptimizeGeneratedMeshes = true
            });

            Assert.That(report.CombinedSourceRendererCount, Is.EqualTo(2));
            Assert.That(report.ClearedSourceMeshFilterCount, Is.EqualTo(1));
            Assert.That(pureVisual.GetComponent<MeshFilter>().sharedMesh, Is.Null, "Pure visual source MeshFilter should be cleared to avoid duplicate bundle serialization.");
            Assert.That(mc.sharedMesh, Is.EqualTo(mesh), "MeshCollider reference must remain intact.");
            Assert.That(scripted.GetComponent<MeshFilter>().sharedMesh, Is.EqualTo(mesh), "Scripted GameObject MeshFilter must remain intact.");
        }

        [Test]
        public void CombineStaticScene_AutoCombinesOnlyBatchingStaticPureVisualObjects()
        {
            GameObject root = CreateRoot("AutoSceneRoot");
            Material mat = CreateMaterial("MatAuto");
            Mesh mesh = CreateGridMesh("AutoTile", 2, 2, size: 2f);

            GameObject staticA = CreateChildRenderer(root.transform, "StaticA", Vector3.zero, Vector3.one, mesh, mat);
            GameObject staticB = CreateChildRenderer(root.transform, "StaticB", new Vector3(3f, 0f, 0f), Vector3.one, mesh, mat);
            GameObject dynamicC = CreateChildRenderer(root.transform, "DynamicC", new Vector3(6f, 0f, 0f), Vector3.one, mesh, mat);
            GameObject scriptedStatic = CreateChildRenderer(root.transform, "ScriptedStatic", new Vector3(9f, 0f, 0f), Vector3.one, mesh, mat);
            scriptedStatic.AddComponent<DummyMarkerBehaviour>();

            GameObjectUtility.SetStaticEditorFlags(staticA, StaticEditorFlags.BatchingStatic);
            GameObjectUtility.SetStaticEditorFlags(staticB, StaticEditorFlags.BatchingStatic);
            GameObjectUtility.SetStaticEditorFlags(scriptedStatic, StaticEditorFlags.BatchingStatic);

            SceneStaticMeshCombineReport report = SceneStaticMeshCombiner.CombineStaticScene(root.scene, new SceneStaticMeshCombineOptions
            {
                SpatialCellSize = 24f,
                ClearSourceMeshFilters = true,
                OptimizeGeneratedMeshes = true
            });

            Assert.That(report.CombinedSourceRendererCount, Is.GreaterThanOrEqualTo(2));
            Assert.That(staticA.GetComponent<MeshRenderer>().enabled, Is.False);
            Assert.That(staticB.GetComponent<MeshRenderer>().enabled, Is.False);
            Assert.That(staticA.GetComponent<MeshFilter>().sharedMesh, Is.Null);
            Assert.That(dynamicC.GetComponent<MeshRenderer>().enabled, Is.True);
            Assert.That(scriptedStatic.GetComponent<MeshRenderer>().enabled, Is.True);
        }

        private static GameObject CreateChildRenderer(Transform parent, string name, Vector3 pos, Vector3 scale, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.TwoSided;
            return go;
        }

        private static Transform FindChildByPrefix(Transform parent, string prefix)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child.name.StartsWith(prefix, StringComparison.Ordinal))
                    return child;
            }
            return null;
        }
    }
}
