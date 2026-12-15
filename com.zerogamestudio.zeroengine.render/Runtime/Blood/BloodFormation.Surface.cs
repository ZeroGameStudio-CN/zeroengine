using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        public sealed class SurfaceCache : IDisposable
        {
            internal sealed class Template
            {
                public Vector3[] Vertices;
                public Vector2[] Uv;
                public int[] Triangles;
                public float[] Thresholds, Alphas, Tones;
            }
            private readonly Dictionary<(Sprite, int), Template> entries = new();
            internal readonly BloodFormation Owner;
            internal SurfaceCache(BloodFormation owner) => Owner = owner;
            internal Template Get(Sprite sprite, BodyVisualSample[] samples, int maximum)
            {
                if (entries.TryGetValue((sprite, maximum), out var cached)) { return cached; }
                int step = Mathf.Max(1, Mathf.CeilToInt(samples.Length / (float)maximum));
                int count = (samples.Length + step - 1) / step;
                var value = new Template { Vertices = new Vector3[count * 4], Uv = new Vector2[count * 4], Triangles = new int[count * 6],
                    Thresholds = new float[count], Alphas = new float[count], Tones = new float[count] };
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
                }
                // Active geometries hold their own data. Only limit the lookup for future poses.
                if (entries.Count >= 24) entries.Clear();
                entries.Add((sprite, maximum), value);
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
            private sealed class Geometry
            {
                public Mesh Mesh;
                public Color32[] Colours;
                public float[] Thresholds, Alphas;
                public float[] Tones;
                public float[] ContactPhases, ContactThresholds, Seam;
                public int Generation;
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
            public bool Intact => !disposed && host && filter && view && material;
            public void Begin()
            {
                generation++;
                // Keep a bounded working set, even when an equipped sprite cycles many poses.
                if (geometries.Count <= 8) return;
                filter.sharedMesh = null;
                foreach (var geometry in geometries.Values) DestroyOwned(geometry.Mesh);
                geometries.Clear();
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
                material.SetFloat("_Mode", 0); view.sharedMaterial = material;
                view.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; view.receiveShadows = false;
                cache.Owner.CreatedSurfaces++;
            }
            private Geometry Build(Sprite sprite, BodyVisualSample[] samples)
            {
                var template = cache.Get(sprite, samples, preset.maxSurfaceCells);
                var value = new Geometry { Colours = new Color32[template.Vertices.Length], Thresholds = template.Thresholds,
                    Alphas = template.Alphas, Tones = template.Tones };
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
                    value.ContactPhases ??= new float[template.Thresholds.Length];
                    value.ContactThresholds ??= new float[template.Thresholds.Length];
                    if (withFilm) value.Seam ??= new float[template.Thresholds.Length];
                    var bounds = sprite.bounds;
                    for (int cell = 0; cell < value.ContactPhases.Length; cell++)
                    {
                        var center = (template.Vertices[cell * 4] + template.Vertices[cell * 4 + 2]) * .5f;
                        float arrival = value.ContactPhases[cell] = field.At(center, bounds);
                        float depth = field.Threshold(arrival);
                        value.ContactThresholds[cell] = Mathf.Lerp(depth, template.Thresholds[cell], .10f);
                        if (withFilm) value.Seam[cell] = FilmOrder(center, bounds, depth);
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
                if (geometry.Generation != generation) SetContacts(geometry, pose.sprite, samples, gather, peel >= 0);
                host.layer = pose.objectLayer;
                host.transform.SetPositionAndRotation(pose.position + Vector3.back * .06f, pose.rotation);
                host.transform.localScale = new Vector3(pose.flipX ? -1f : 1f, pose.flipY ? -1f : 1f, 1f);
                view.sortingLayerID = pose.layer; view.sortingOrder = pose.order + 2; view.renderingLayerMask = pose.renderMask;
                material.renderQueue = Mathf.Max(3020, pose.material ? pose.material.renderQueue : 3020);
                material.SetFloat("_ZTest", pose.material && pose.material.HasProperty("_ZTest") ? pose.material.GetFloat("_ZTest") : 4);
                filter.sharedMesh = geometry.Mesh;
                // Position, sorting and the sprite still follow the actor while the clock is held.
                // Only the vertex colours can be reused when their exact inputs are unchanged.
                if (geometry.PaintedCoverage == coverage && geometry.PaintedProgress == progress &&
                    geometry.PaintedPeel == peel && geometry.PaintedBlood.Equals(blood))
                {
                    ShowCells(geometry);
                    return;
                }
                int visible = 0;
                for (int cell = 0; cell < geometry.Thresholds.Length; cell++)
                {
                    float from = geometry.Thresholds[cell] * (1 - preset.cellFeather);
                    float weight = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(from, from + preset.cellFeather, coverage));
                    if (geometry.ContactPhases != null)
                    {
                        float localFrom = geometry.ContactThresholds[cell] * (1 - preset.cellFeather);
                        float localWeight = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(localFrom, localFrom + preset.cellFeather, coverage));
                        float arrival = geometry.ContactPhases[cell];
                        float contact = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(arrival, arrival + .085f, progress));
                        weight = contact * Mathf.Lerp(weight, localWeight, preset.contactReveal);
                    }
                    float shade = Mathf.Lerp(1 - preset.toneVariation, 1, geometry.Tones[cell]);
                    float glint = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.94f, 1, geometry.Tones[cell])) * preset.wetAccent;
                    if (geometry.Seam != null && peel >= 0)
                    {
                        // Dark meniscus with a restrained wet highlight inside
                        // the red film. Use no additive light or outline pass.
                        float band = geometry.Seam[cell];
                        float edge = (.085f + .78f * band) - peel;
                        float lip = 1 - Mathf.Clamp01(Mathf.Abs(edge - .060f) * 10);
                        float ridge = 1 - Mathf.Clamp01(Mathf.Abs(edge - .122f) * 19);
                        float lobes = 1 - Mathf.Abs(2 * band - 1);
                        shade *= (.78f + .26f * lobes) * (1 - .42f * lip);
                        glint += (.16f * ridge + .032f * lobes) * Mathf.Clamp01(weight * 2);
                        weight *= Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-.053f, .049f, edge));
                    }
                    var colour = blood;
                    colour.r = Mathf.Min(1, colour.r * shade + glint);
                    colour.g = Mathf.Min(1, colour.g * shade + glint * .15f);
                    colour.b = Mathf.Min(1, colour.b * shade + glint * .10f);
                    colour.a *= weight * geometry.Alphas[cell];
                    int v = cell * 4;
                    geometry.Colours[v] = geometry.Colours[v + 1] = geometry.Colours[v + 2] = geometry.Colours[v + 3] = colour;
                    if (colour.a > .02f) visible++;
                }
                geometry.Mesh.colors32 = geometry.Colours;
                geometry.PaintedPeel = peel;
                geometry.PaintedCoverage = coverage; geometry.PaintedProgress = progress; geometry.PaintedBlood = blood;
                geometry.VisibleCells = visible;
                ShowCells(geometry);
            }
            private void ShowCells(Geometry geometry)
            {
                VisibleCells = geometry.VisibleCells;
                view.enabled = VisibleCells > 0;
            }
            public void Dispose()
            {
                if (disposed) return; disposed = true;
                if (host) host.SetActive(false);
                foreach (var geometry in geometries.Values) DestroyOwned(geometry.Mesh);
                geometries.Clear(); DestroyOwned(material); DestroyOwned(host);
            }
        }
    }
}
