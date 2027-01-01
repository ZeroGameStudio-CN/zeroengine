using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        public sealed class SurfaceCache : IDisposable
        {
            private const int MaxTemplates = 64;

            internal sealed class Template
            {
                public Vector3[] Vertices;
                public Vector2[] Uv;
                public int[] Triangles;
                public float[] Thresholds, Alphas, Tones, CenterX, CenterY;
                public int LastUsedStamp;
            }
            private readonly Dictionary<(Sprite, int), Template> entries = new();
            private int accessStamp;
            internal readonly BloodFormation Owner;
            internal SurfaceCache(BloodFormation owner) => Owner = owner;
            internal Template Get(Sprite sprite, BodyVisualSample[] samples, int maximum)
            {
                int stamp = ++accessStamp;
                var key = (sprite, maximum);
                if (entries.TryGetValue(key, out var cached))
                {
                    cached.LastUsedStamp = stamp;
                    return cached;
                }
                int step = Mathf.Max(1, Mathf.CeilToInt(samples.Length / (float)maximum));
                int count = (samples.Length + step - 1) / step;
                var value = new Template
                {
                    Vertices = new Vector3[count * 4],
                    Uv = new Vector2[count * 4],
                    Triangles = new int[count * 6],
                    Thresholds = new float[count],
                    Alphas = new float[count],
                    Tones = new float[count],
                    CenterX = new float[count],
                    CenterY = new float[count],
                    LastUsedStamp = stamp
                };
                for (int cell = 0; cell < count; cell++)
                {
                    var sample = samples[cell * step]; var p = sample.point; var half = sample.size * .5f;
                    int v = cell * 4, t = cell * 6;
                    value.Vertices[v] = p + new Vector3(-half.x, -half.y); value.Vertices[v + 1] = p + new Vector3(-half.x, half.y);
                    value.Vertices[v + 2] = p + new Vector3(half.x, half.y); value.Vertices[v + 3] = p + new Vector3(half.x, -half.y);
                    value.Uv[v] = Vector2.zero; value.Uv[v + 1] = Vector2.up; value.Uv[v + 2] = Vector2.one; value.Uv[v + 3] = Vector2.right;
                    value.Triangles[t] = v; value.Triangles[t + 1] = v + 1; value.Triangles[t + 2] = v + 2;
                    value.Triangles[t + 3] = v; value.Triangles[t + 4] = v + 2; value.Triangles[t + 5] = v + 3;
                    value.Thresholds[cell] = Mathf.Repeat(sample.phase * .61803398875f, 1);
                    value.Tones[cell] = Mathf.Repeat(sample.phase * .41421356f + sample.height * .23f, 1);
                    value.Alphas[cell] = Mathf.Clamp01(sample.color.a);
                    value.CenterX[cell] = p.x;
                    value.CenterY[cell] = p.y;
                }
                if (entries.Count >= MaxTemplates)
                {
                    (Sprite, int) oldestKey = default;
                    int oldestStamp = int.MaxValue;
                    bool found = false;
                    foreach (var pair in entries)
                    {
                        if (pair.Value.LastUsedStamp < oldestStamp)
                        {
                            oldestStamp = pair.Value.LastUsedStamp;
                            oldestKey = pair.Key;
                            found = true;
                        }
                    }
                    if (found) entries.Remove(oldestKey);
                }
                entries.Add(key, value);
                return value;
            }
            private Display parked;
            internal Display Acquire(Profile profile, Shader shader, bool compact)
            {
                if (!compact && parked != null)
                {
                    var display = parked;
                    parked = null;
                    if (display.CanReuse(profile, shader))
                    {
                        display.Begin();
                        return display;
                    }
                    display.Dispose();
                }
                return new Display(profile, shader, this);
            }
            internal void Return(Display display, bool compact)
            {
                if (compact || Owner.disposed || !Owner.caches.Contains(this) || parked != null || !display.Host)
                {
                    display.Dispose();
                    return;
                }
                display.Park();
                parked = display;
            }
            public void Clear()
            {
                parked?.Dispose();
                parked = null;
                entries.Clear();
            }
            public void Dispose()
            {
                Clear();
                Owner.caches.Remove(this);
            }
        }

        internal sealed class Display : IDisposable
        {
            public readonly GameObject Host;
            public readonly SpriteRenderer Proxy;
            public readonly FormationSurface Surface;
            public readonly MaterialPropertyBlock Properties = new();
            private readonly Profile preset;
            private readonly Shader shader;

            public Display(Profile profile, Shader bodyShader, SurfaceCache cache)
            {
                preset = profile;
                shader = bodyShader;
                Host = new GameObject("Temporary profiled blood sprite surface") { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    Proxy = Host.AddComponent<SpriteRenderer>();
                    Proxy.enabled = false;
                    if (profile.bloodOpacity > 0) Surface = new FormationSurface(Host, bodyShader, profile, cache);
                }
                catch { DestroyOwned(Host); throw; }
            }
            public bool CanReuse(Profile profile, Shader bodyShader) =>
                Host && Proxy && preset == profile && shader == bodyShader && (Surface == null || Surface.Intact);
            public void Park()
            {
                Proxy.enabled = false;
                Proxy.sprite = null;
                Proxy.sharedMaterial = null;
                Proxy.SetPropertyBlock(null);
                Surface?.Hide();
                Host.SetActive(false);
            }
            public void Begin()
            {
                Properties.Clear();
                Surface?.Begin();
                Host.SetActive(true);
            }
            public void Dispose()
            {
                Surface?.Dispose();
                DestroyOwned(Host);
            }
        }

        internal sealed class FormationSurface : IDisposable
        {
            private const int MaxCachedGeometries = 48;
            private static readonly int ModeId = Shader.PropertyToID("_Mode");
            private static readonly int ZTestId = Shader.PropertyToID("_ZTest");

            private sealed class Geometry
            {
                public Mesh Mesh;
                public Color32[] Colours;
                public float[] From, Alphas, Shade, Glint;
                public float[] ContactPhases, LocalFrom, SeamEdgeBase, SeamShadeMul, SeamGlintAdd;
                public int Generation;
                public int LastUsedGeneration;
                public float PaintedPeel = -1;
                public float PaintedCoverage = float.NaN, PaintedProgress = float.NaN;
                public Color PaintedBlood;
                public int VisibleCells;
            }
            private readonly GameObject host;
            private readonly MeshFilter filter;
            private readonly MeshRenderer view;
            private readonly Material material;
            private readonly Profile preset;
            private readonly SurfaceCache cache;
            private readonly Dictionary<Sprite, Geometry> geometries = new();
            private int generation = 1;
            private int lastObjectLayer = -1, lastSortingLayer = int.MinValue, lastSortingOrder = int.MinValue;
            private uint lastRenderMask = uint.MaxValue;
            private int lastRenderQueue = -1;
            private float lastZTest = float.NaN;
            private Material lastSourceMaterial;
            private float lastSourceMaterialZTest = 4f;
            private Mesh lastMesh;
            public bool Intact => !disposed && host && filter && view && material;
            public void Begin()
            {
                generation++;
                // Keep a bounded LRU working set across animated weapon poses without nuking active frames.
                while (geometries.Count > MaxCachedGeometries)
                {
                    Sprite oldestKey = null;
                    Geometry oldest = null;
                    int oldestGen = int.MaxValue;
                    foreach (var pair in geometries)
                    {
                        if (pair.Value.LastUsedGeneration < oldestGen)
                        {
                            oldestGen = pair.Value.LastUsedGeneration;
                            oldestKey = pair.Key;
                            oldest = pair.Value;
                        }
                    }
                    if (oldestKey == null) break;
                    if (ReferenceEquals(lastMesh, oldest.Mesh))
                    {
                        filter.sharedMesh = null;
                        lastMesh = null;
                    }
                    DestroyOwned(oldest.Mesh);
                    geometries.Remove(oldestKey);
                }
            }
            private bool disposed;
            public int VisibleCells { get; private set; }
            public FormationSurface(GameObject owner, Shader shader, Profile preset, SurfaceCache cache)
            {
                this.preset = preset; this.cache = cache;
                host = new GameObject("Temporary coagulated blood surface") { hideFlags = HideFlags.HideAndDontSave };
                host.transform.SetParent(owner.transform, false);
                filter = host.AddComponent<MeshFilter>(); view = host.AddComponent<MeshRenderer>(); view.enabled = false;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                material.SetFloat(ModeId, 0); view.sharedMaterial = material;
                view.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; view.receiveShadows = false;
                cache.Owner.CreatedSurfaces++;
            }
            private static float SmoothStep01(float t) => t <= 0f ? 0f : t >= 1f ? 1f : t * t * (3f - 2f * t);

            private Geometry Build(Sprite sprite, BodyVisualSample[] samples)
            {
                var template = cache.Get(sprite, samples, preset.maxSurfaceCells);
                int count = template.Thresholds.Length;
                var from = new float[count];
                var shade = new float[count];
                var glint = new float[count];
                float oneMinusFeather = 1f - preset.cellFeather;
                float minShade = 1f - preset.toneVariation;
                float toneVar = preset.toneVariation;
                float wetAccent = preset.wetAccent;
                const float invGlintSpan = 1f / .06f;
                for (int cell = 0; cell < count; cell++)
                {
                    from[cell] = template.Thresholds[cell] * oneMinusFeather;
                    float tone = template.Tones[cell];
                    shade[cell] = minShade + toneVar * tone;
                    glint[cell] = SmoothStep01((tone - .94f) * invGlintSpan) * wetAccent;
                }
                var value = new Geometry
                {
                    Colours = new Color32[template.Vertices.Length],
                    From = from,
                    Alphas = template.Alphas,
                    Shade = shade,
                    Glint = glint,
                    LastUsedGeneration = generation
                };
                value.Mesh = new Mesh { name = "Owned opaque blood formation cells", hideFlags = HideFlags.HideAndDontSave };
                value.Mesh.vertices = template.Vertices; value.Mesh.uv = template.Uv; value.Mesh.triangles = template.Triangles;
                value.Mesh.MarkDynamic();
                cache.Owner.CreatedMeshes++;
                return value;
            }
            private void SetContacts(Geometry value, Sprite sprite, BodyVisualSample[] samples, Scatter gather, bool withFilm)
            {
                value.PaintedCoverage = float.NaN;
                if (preset.contactReveal > 0)
                {
                    var template = cache.Get(sprite, samples, preset.maxSurfaceCells);
                    var field = gather.GetContactField();
                    int count = template.Thresholds.Length;
                    value.ContactPhases ??= new float[count];
                    value.LocalFrom ??= new float[count];
                    if (withFilm)
                    {
                        value.SeamEdgeBase ??= new float[count];
                        value.SeamShadeMul ??= new float[count];
                        value.SeamGlintAdd ??= new float[count];
                    }
                    var bounds = sprite.bounds;
                    float oneMinusFeather = 1f - preset.cellFeather;
                    var cx = template.CenterX;
                    var cy = template.CenterY;
                    for (int cell = 0; cell < count; cell++)
                    {
                        var center = new Vector3(cx[cell], cy[cell], 0f);
                        float arrival = value.ContactPhases[cell] = field.At(center, bounds);
                        float depth = field.Threshold(arrival);
                        value.LocalFrom[cell] = (depth + (template.Thresholds[cell] - depth) * .10f) * oneMinusFeather;
                        if (withFilm)
                        {
                            float band = FilmOrder(center, bounds, depth);
                            float lobes = 1f - Mathf.Abs(2f * band - 1f);
                            value.SeamEdgeBase[cell] = .085f + .78f * band;
                            value.SeamShadeMul[cell] = .78f + .26f * lobes;
                            value.SeamGlintAdd[cell] = .032f * lobes;
                        }
                    }
                }
                value.Generation = generation;
            }
            public static bool Supports(Pose pose) => pose.sprite && pose.mode == SpriteDrawMode.Simple && pose.mask == SpriteMaskInteraction.None;
            public void Hide() { if (view) view.enabled = false; VisibleCells = 0; }
            public void Draw(Pose pose, BodyVisualSample[] samples, float coverage, float phase, Scatter gather, float progress, float compression, float peel)
            {
                if (disposed) return;
                if (!Supports(pose)) { Hide(); return; }
                var blood = cache.Owner.Map(preset.bloodColour);
                if (compression > 0)
                {
                    // A brief dense, dark silhouette. Respect the player's remapped colour.
                    float value = 1 - .19f * compression;
                    blood.r *= value; blood.g *= value; blood.b *= value;
                }
                // Use a coherent moving break line on the wet surface. Keep the
                // underlying authored sprite fully visible through opened gaps.
                if (peel >= 1) { Hide(); return; }
                float alpha = peel >= 0
                    ? preset.FilmWeight(phase)
                    : Mathf.Min(1, preset.BloodWeight(phase) * (1 + .13f * compression));
                blood.a *= alpha * pose.color.a;
                if (coverage <= 0 || blood.a <= .02f) { Hide(); return; }
                if (!geometries.TryGetValue(pose.sprite, out var geometry))
                {
                    geometry = Build(pose.sprite, samples); geometries.Add(pose.sprite, geometry);
                }
                geometry.LastUsedGeneration = generation;
                bool wantFilm = peel >= 0;
                if (geometry.Generation != generation || (wantFilm && preset.contactReveal > 0 && geometry.SeamEdgeBase == null))
                    SetContacts(geometry, pose.sprite, samples, gather, wantFilm);

                SyncRendererState(pose, geometry.Mesh);
                // Position, sorting and the sprite still follow the actor while the clock is held.
                // Only the vertex colours can be reused when their exact inputs are unchanged.
                if (geometry.PaintedCoverage == coverage && geometry.PaintedProgress == progress &&
                    geometry.PaintedPeel == peel && geometry.PaintedBlood.Equals(blood))
                {
                    ShowCells(geometry);
                    return;
                }
                int visible = PaintCells(geometry, blood, coverage, progress, peel, wantFilm);
                geometry.Mesh.SetColors(geometry.Colours);
                geometry.PaintedPeel = peel;
                geometry.PaintedCoverage = coverage; geometry.PaintedProgress = progress; geometry.PaintedBlood = blood;
                geometry.VisibleCells = visible;
                ShowCells(geometry);
            }

            private void SyncRendererState(Pose pose, Mesh mesh)
            {
                if (lastObjectLayer != pose.objectLayer) { host.layer = lastObjectLayer = pose.objectLayer; }
                var tr = host.transform;
                tr.SetPositionAndRotation(pose.position + Vector3.back * .06f, pose.rotation);
                tr.localScale = new Vector3(pose.flipX ? -1f : 1f, pose.flipY ? -1f : 1f, 1f);
                if (lastSortingLayer != pose.layer) { view.sortingLayerID = lastSortingLayer = pose.layer; }
                int order = pose.order + 2;
                if (lastSortingOrder != order) { view.sortingOrder = lastSortingOrder = order; }
                if (lastRenderMask != pose.renderMask) { view.renderingLayerMask = lastRenderMask = pose.renderMask; }

                var sourceMat = pose.material;
                if (!ReferenceEquals(sourceMat, lastSourceMaterial))
                {
                    lastSourceMaterial = sourceMat;
                    lastSourceMaterialZTest = sourceMat && sourceMat.HasProperty(ZTestId) ? sourceMat.GetFloat(ZTestId) : 4f;
                }
                int queue = Mathf.Max(3020, sourceMat ? sourceMat.renderQueue : 3020);
                if (lastRenderQueue != queue) { material.renderQueue = lastRenderQueue = queue; }
                float zTest = lastSourceMaterialZTest;
                if (lastZTest != zTest) { material.SetFloat(ZTestId, lastZTest = zTest); }
                if (!ReferenceEquals(lastMesh, mesh)) { filter.sharedMesh = lastMesh = mesh; }
            }

            private static byte PackUnit(float value)
                => value <= 0f ? (byte)0 : value >= 1f ? (byte)255 : (byte)(value * 255f + .5f);

            private static void ClearCell(Color32[] colours, int v)
                => colours[v] = colours[v + 1] = colours[v + 2] = colours[v + 3] = default;

            private static bool ApplySeam(float edge, float shadeMul, float glintAdd,
                ref float weight, ref float shade, ref float glint)
            {
                const float invEdgeSpan = 1f / .102f;
                float edgeT = (edge + .053f) * invEdgeSpan;
                if (edgeT <= 0f) return false;
                float lip = 1f - Mathf.Clamp01(Mathf.Abs(edge - .060f) * 10f);
                float ridge = 1f - Mathf.Clamp01(Mathf.Abs(edge - .122f) * 19f);
                shade *= shadeMul * (1f - .42f * lip);
                glint += (.16f * ridge + glintAdd) * Mathf.Min(1f, weight * 2f);
                if (edgeT < 1f) weight *= edgeT * edgeT * (3f - 2f * edgeT);
                return true;
            }

            private int PaintCells(Geometry geometry, Color blood, float coverage, float progress, float peel, bool wantFilm)
            {
                int visible = 0;
                var fromArr = geometry.From;
                var alphas = geometry.Alphas;
                var shadeArr = geometry.Shade;
                var glintArr = geometry.Glint;
                var contactPhases = geometry.ContactPhases;
                var localFromArr = geometry.LocalFrom;
                var seamEdgeBase = wantFilm ? geometry.SeamEdgeBase : null;
                var seamShadeMul = wantFilm ? geometry.SeamShadeMul : null;
                var seamGlintAdd = wantFilm ? geometry.SeamGlintAdd : null;
                var colours = geometry.Colours;
                int count = fromArr.Length;
                float invFeather = 1f / preset.cellFeather;
                const float invArrivalSpan = 1f / .085f;
                float contactReveal = preset.contactReveal;
                float invContactReveal = 1f - contactReveal;
                float bloodR = blood.r, bloodG = blood.g, bloodB = blood.b, bloodA = blood.a;

                for (int cell = 0; cell < count; cell++)
                {
                    int v = cell * 4;
                    float weight;
                    if (contactPhases != null)
                    {
                        float ct = (progress - contactPhases[cell]) * invArrivalSpan;
                        if (ct <= 0f) { ClearCell(colours, v); continue; }
                        float wBase = SmoothStep01((coverage - fromArr[cell]) * invFeather);
                        float wLocal = SmoothStep01((coverage - localFromArr[cell]) * invFeather);
                        weight = SmoothStep01(ct) * (wBase * invContactReveal + wLocal * contactReveal);
                    }
                    else
                    {
                        weight = SmoothStep01((coverage - fromArr[cell]) * invFeather);
                    }
                    if (weight <= 0f) { ClearCell(colours, v); continue; }

                    float shade = shadeArr[cell];
                    float glint = glintArr[cell];
                    if (seamEdgeBase != null && !ApplySeam(seamEdgeBase[cell] - peel, seamShadeMul[cell], seamGlintAdd[cell],
                        ref weight, ref shade, ref glint))
                    {
                        ClearCell(colours, v);
                        continue;
                    }
                    float a = bloodA * weight * alphas[cell];
                    if (a <= 0f) { ClearCell(colours, v); continue; }
                    var c32 = new Color32(
                        PackUnit(bloodR * shade + glint),
                        PackUnit(bloodG * shade + glint * .15f),
                        PackUnit(bloodB * shade + glint * .10f),
                        PackUnit(a));
                    colours[v] = colours[v + 1] = colours[v + 2] = colours[v + 3] = c32;
                    if (a > .02f) visible++;
                }
                return visible;
            }
            private void ShowCells(Geometry geometry)
            {
                VisibleCells = geometry.VisibleCells;
                view.enabled = VisibleCells > 0;
            }
            public void Dispose()
            {
                if (disposed) return; disposed = true;
                lastMesh = null;
                lastSourceMaterial = null;
                if (host) host.SetActive(false);
                foreach (var geometry in geometries.Values) DestroyOwned(geometry.Mesh);
                geometries.Clear(); DestroyOwned(material); DestroyOwned(host);
            }
        }
    }
}
