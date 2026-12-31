using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace ZeroEngine.Render
{
    // Room-owned settled cosmetic meshes. No particle lease, physics body, collider,
    // per-piece Update or saved state survives the short-lived death emitter.
    [DisallowMultipleComponent]
    public sealed class BloodResidueStore : MonoBehaviour
    {
        public const int Limit = 60;
        private const float RetirementSeconds = 1.6f;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int BloodArtStyleId = Shader.PropertyToID("_BloodArtStyle");
        private static readonly ProfilerMarker Marker = new(ProfilerCategory.Scripts, "ZeroEngine.DeathBlood.Residue");
        private BloodVisualContext context;
        private readonly Queue<Entry> retained = new();
        private readonly List<Entry> retiring = new();
        private readonly Stack<Pair> pool = new();
        private MaterialPropertyBlock properties;
        private int ownerTransition;
        private int recycled;
        private float elapsed;
        public static int RetainedCount(BloodVisualContext value) => value.Residue ? value.Residue.retained.Count : 0;
        public static int RetiringCount(BloodVisualContext value) => value.Residue ? value.Residue.retiring.Count : 0;
        public static int PooledCount(BloodVisualContext value) => value.Residue ? value.Residue.pool.Count : 0;
        public static int RecycledCount(BloodVisualContext value) => value.Residue ? value.Residue.recycled : 0;

        private struct Pair
        {
            public Transform Body, Rim;
            public MeshRenderer BodyRenderer, RimRenderer;
            public MeshFilter BodyFilter, RimFilter;
        }
        private struct Entry
        {
            public Pair Visual;
            public Color RawTint, Shadow;
            public Vector3 Position, BaseScale;
            public bool Bone;
            public float RetainedAt, Age, Sink;
        }

        public static bool TryTake(BloodVisualContext context, out Transform body, out MeshRenderer renderer, out Transform rim, out MeshRenderer rimRenderer) =>
            TryTake(context, out body, out renderer, out _, out rim, out rimRenderer, out _);

        public static bool TryTake(BloodVisualContext context, out Transform body, out MeshRenderer renderer, out MeshFilter filter,
            out Transform rim, out MeshRenderer rimRenderer, out MeshFilter rimFilter)
        {
            body = rim = null; renderer = rimRenderer = null; filter = rimFilter = null;
            var current=context.Residue;
            if (!current) return false;
            while (current.pool.Count > 0)
            {
                var pair = current.pool.Pop();
                if (!pair.Body || !pair.Rim) continue;
                body = pair.Body; renderer = pair.BodyRenderer; filter = pair.BodyFilter ? pair.BodyFilter : pair.Body.GetComponent<MeshFilter>();
                rim = pair.Rim; rimRenderer = pair.RimRenderer; rimFilter = pair.RimFilter ? pair.RimFilter : pair.Rim.GetComponent<MeshFilter>();
                return true;
            }
            return false;
        }

        public static bool Retain(BloodVisualContext context, Transform body, MeshRenderer renderer, Transform rim, MeshRenderer rimRenderer, Color rawTint, bool bone) =>
            Retain(context, body, renderer, null, rim, rimRenderer, null, rawTint, bone);

        public static bool Retain(BloodVisualContext context, Transform body, MeshRenderer renderer, MeshFilter filter,
            Transform rim, MeshRenderer rimRenderer, MeshFilter rimFilter, Color rawTint, bool bone)
        {
            if (!body || !rim || context == null || context.IsDisposed || !context.WorldEnabled || !context.DebrisEnabled || !context.RetainResidue) return false;
            if (context.ResidueParent && !context.ResidueParent.gameObject.activeInHierarchy) return false;
            var current=context.Residue;
            if (current && (!current.gameObject.activeInHierarchy || current.transform.parent != context.ResidueParent || current.ownerTransition != context.ScopeVersion))
            {
                Clear(context);
                current = null;
            }
            if (!current)
            {
                var root = new GameObject("Settled death flesh and bone") { hideFlags = HideFlags.DontSave };
                current = root.AddComponent<BloodResidueStore>();
                current.properties??=new MaterialPropertyBlock();
                current.context=context;context.Residue=current;
                current.ownerTransition=context.ScopeVersion;
                context.PaletteChanged+=current.PaletteChanged;
                context.ArtDirectionChanged+=current.PaletteChanged;
                if(context.ResidueParent)root.transform.SetParent(context.ResidueParent,true);
            }
            body.SetParent(current.transform, true); rim.SetParent(current.transform, true);
            rimRenderer.GetPropertyBlock(current.properties);
            var entry = new Entry { Visual = new Pair { Body = body, BodyRenderer = renderer, BodyFilter = filter, Rim = rim, RimRenderer = rimRenderer, RimFilter = rimFilter },
                RawTint = rawTint, Bone = bone, Position = body.position, BaseScale = body.localScale, RetainedAt = current.elapsed,
                Sink = Mathf.Max(.06f, renderer.bounds.size.y * 1.15f), Shadow = current.properties.GetColor(BaseColorId) };
            current.retained.Enqueue(entry);
            while (current.retained.Count > Limit)
            {
                current.retiring.Add(current.retained.Dequeue());
                // Normal admission allows at most sixty arriving pieces in one burst window.
                // Keep even externally forced preview churn bounded.
                if (current.retiring.Count > Limit)
                { current.Recycle(current.retiring[0]); current.retiring.RemoveAt(0); }
            }
            return true;
        }

        public static void Clear(BloodVisualContext context)
        {
            var current=context.Residue;
            if (!current) { context.Residue = null; return; }
            var root = current.gameObject;
            context.Residue = null;
            root.SetActive(false);
            if (Application.isPlaying) Destroy(root); else DestroyImmediate(root);
        }

        private void Awake() => properties = new MaterialPropertyBlock();
        private void OnEnable()
        {
            if (context == null || context.IsDisposed) return;
            context.PaletteChanged -= PaletteChanged;
            context.PaletteChanged += PaletteChanged;
            context.ArtDirectionChanged -= PaletteChanged;
            context.ArtDirectionChanged += PaletteChanged;
            PaletteChanged();
        }
        private void OnDisable()
        {
            if (context == null) return;
            context.PaletteChanged -= PaletteChanged;
            context.ArtDirectionChanged -= PaletteChanged;
        }
        private void OnDestroy(){if(context!=null && context.Residue==this)context.Residue=null;}

        private void Update()
        {
            using var scope = Marker.Auto();
            if(context==null)return;
            if (!context.WorldEnabled || ownerTransition != context.ScopeVersion) { Clear(context); return; }
            Advance(context.DeltaTime());
        }

        public void Advance(float delta)
        {
            if (context == null || !float.IsFinite(delta) || delta <= 0f) return;
            elapsed += delta;
            for (int i = retiring.Count - 1; i >= 0; i--)
            {
                var entry = retiring[i]; entry.Age += delta;
                if (entry.Age >= RetirementSeconds || !entry.Visual.Body)
                { Recycle(in entry); retiring.RemoveAt(i); continue; }
                retiring[i] = entry;
                Apply(in entry);
            }
            float hold = context.ResidueHoldSeconds;
            if (float.IsFinite(hold) && hold > 0f)
            {
                while (retained.Count > 0 && elapsed - retained.Peek().RetainedAt >= hold)
                {
                    var entry = retained.Dequeue();
                    entry.Age = Mathf.Max(0f, (elapsed - entry.RetainedAt) - hold);
                    if (entry.Age >= RetirementSeconds || !entry.Visual.Body) { Recycle(in entry); continue; }
                    Apply(in entry);
                    retiring.Add(entry);
                }
            }
        }

        private void PaletteChanged()
        {
            foreach (var entry in retained) Apply(in entry);
            for (int i = 0; i < retiring.Count; i++) Apply(retiring[i]);
        }

        private void Apply(in Entry entry)
        {
            if (!entry.Visual.Body) return;
            float t = Mathf.Clamp01(entry.Age / RetirementSeconds);
            float sinkT = Mathf.SmoothStep(0f, 1f, t);
            float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.15f, 1f, t));
            entry.Visual.Body.position = entry.Position + Vector3.down * (entry.Sink * sinkT);
            entry.Visual.Body.localScale = entry.BaseScale * Mathf.Lerp(1f, .72f, t * t);
            var color = entry.Bone ? entry.RawTint : context.RemapBlood(entry.RawTint);
            color.a = fade;
            float artStyle = (int)context.ArtDirection;
            entry.Visual.BodyRenderer.GetPropertyBlock(properties);
            properties.SetColor(BaseColorId, color);
            properties.SetFloat(BloodArtStyleId, artStyle);
            entry.Visual.BodyRenderer.SetPropertyBlock(properties);
            var shadow = entry.Shadow; shadow.a *= fade;
            entry.Visual.RimRenderer.GetPropertyBlock(properties);
            properties.SetColor(BaseColorId, shadow);
            properties.SetFloat(BloodArtStyleId, artStyle);
            entry.Visual.RimRenderer.SetPropertyBlock(properties);
        }

        private void Recycle(in Entry entry)
        {
            recycled++;
            var pair = entry.Visual;
            if (!pair.Body || !pair.Rim) return;
            pair.Body.localScale = entry.BaseScale;
            pair.Body.gameObject.SetActive(false); pair.Rim.gameObject.SetActive(false);
            if (pool.Count < Limit) pool.Push(pair);
            else { Destroy(pair.Body.gameObject); Destroy(pair.Rim.gameObject); }
        }
    }
}
