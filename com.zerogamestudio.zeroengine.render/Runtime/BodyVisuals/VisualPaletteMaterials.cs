using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render
{
    /// <summary>Owns ink material variants and swaps them on explicitly selected renderers.</summary>
    public sealed class VisualPaletteMaterials : IDisposable
    {
        private static readonly int SourceBlend = Shader.PropertyToID("_SrcBlend");
        private static readonly int DestinationBlend = Shader.PropertyToID("_DstBlend");
        private static readonly int SourceAlphaBlend = Shader.PropertyToID("_SrcBlendAlpha");
        private static readonly int DestinationAlphaBlend = Shader.PropertyToID("_DstBlendAlpha");
        private static readonly int CustomSourceBlend = Shader.PropertyToID("_MySrcMode");
        private static readonly int CustomDestinationBlend = Shader.PropertyToID("_MyDstMode");
        private static readonly int Contribution = Shader.PropertyToID("_VisualPaletteSourceBlend");

        private readonly Func<Material, string> adapterName;
        private readonly int? legacyContribution;
        private readonly Dictionary<Material, Material> variants = new();
        private readonly Dictionary<string, Shader> shaders = new();
        private readonly HashSet<Material> unsupported = new();
        private readonly HashSet<Binding> appliedBindings = new();
        private VisualPalette ink = new(true, Color.black);
        private uint generation;

        public int UnsupportedMaterialCount => unsupported.Count;

        public VisualPaletteMaterials(Func<Material, string> adapterName, string legacyContributionProperty = null)
        {
            this.adapterName = adapterName ?? throw new ArgumentNullException(nameof(adapterName));
            if (!string.IsNullOrEmpty(legacyContributionProperty))
                legacyContribution = Shader.PropertyToID(legacyContributionProperty);
        }

        /// <summary>Accepts the ink colour in shader space.</summary>
        public void SetInk(Color color)
        {
            if (ink.Ink.Equals(color)) return;
            ink = new VisualPalette(true, color);
            foreach (var material in variants.Values) ink.Apply(material);
        }

        /// <summary>Captures authored materials from the renderers accepted by the consumer.</summary>
        public Binding Bind(Component root, bool includeChildren, Predicate<Renderer> ownsRenderer = null)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            return new Binding(this, root, includeChildren, ownsRenderer);
        }

        private Material Variant(Material source)
        {
            if (!source || !source.shader) return source;
            if (variants.TryGetValue(source, out var cached) && cached) return cached;
            string name = adapterName(source);
            if (string.IsNullOrEmpty(name)) return Unsupported(source);
            if (!shaders.TryGetValue(name, out var shader) || !shader)
                shaders[name] = shader = Shader.Find(name);
            if (!shader || !shader.isSupported) return Unsupported(source);

            var material = new Material(source)
            {
                shader = shader,
                name = source.name + " (ink)",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = source.renderQueue,
                shaderKeywords = source.shaderKeywords
            };
            if (!PrepareBlend(source, material))
            {
                Destroy(material);
                return Unsupported(source);
            }
            ink.Apply(material);
            unsupported.Remove(source);
            variants[source] = material;
            return material;
        }

        private Material Unsupported(Material source)
        {
            unsupported.Add(source);
            return source;
        }

        private bool PrepareBlend(Material source, Material target)
        {
            int src = source.HasProperty(CustomSourceBlend) ? CustomSourceBlend : SourceBlend;
            int dst = source.HasProperty(CustomDestinationBlend) ? CustomDestinationBlend : DestinationBlend;
            if (!source.HasProperty(src) || !source.HasProperty(dst) || source.GetFloat(dst) != (float)BlendMode.One)
                return true;
            float sourceFactor = source.GetFloat(src);
            if (sourceFactor != (float)BlendMode.One && sourceFactor != (float)BlendMode.SrcAlpha) return true;

            int property = Contribution;
            if (!target.HasProperty(property))
            {
                if (!legacyContribution.HasValue || !target.HasProperty(legacyContribution.Value)) return false;
                property = legacyContribution.Value;
            }
            target.SetFloat(property, sourceFactor == (float)BlendMode.One ? 1f : 2f);
            target.SetFloat(src, (float)BlendMode.SrcAlpha);
            target.SetFloat(dst, (float)BlendMode.OneMinusSrcAlpha);
            if (target.HasProperty(SourceAlphaBlend)) target.SetFloat(SourceAlphaBlend, (float)BlendMode.One);
            if (target.HasProperty(DestinationAlphaBlend)) target.SetFloat(DestinationAlphaBlend, (float)BlendMode.OneMinusSrcAlpha);
            return true;
        }

        private static void Destroy(Material material)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(material);
            else UnityEngine.Object.DestroyImmediate(material);
        }

        /// <summary>Restores active renderers and invalidates the cached bindings.</summary>
        public void Clear()
        {
            foreach (var binding in appliedBindings) binding.Restore();
            appliedBindings.Clear();
            unchecked { generation++; }
            foreach (var material in variants.Values)
                if (material) Destroy(material);
            variants.Clear();
            shaders.Clear();
            unsupported.Clear();
        }

        public void Dispose() => Clear();

        public sealed class Binding
        {
            private sealed class RendererMaterials
            {
                public Renderer Renderer;
                public readonly List<Material> Original = new();
                public readonly List<Material> Ink = new();
                public ParticleSystemRenderer Particle;
                public Material OriginalTrail;
                public Material InkTrail;
            }

            private readonly VisualPaletteMaterials owner;
            private readonly uint generation;
            private readonly List<RendererMaterials> renderers;
            private bool applied;

            public bool IsCurrent => owner.generation == generation;

            internal Binding(VisualPaletteMaterials owner, Component root, bool includeChildren, Predicate<Renderer> ownsRenderer)
            {
                this.owner = owner;
                generation = owner.generation;
                var candidates = includeChildren ? root.GetComponentsInChildren<Renderer>(true) : root.GetComponents<Renderer>();
                renderers = new List<RendererMaterials>(candidates.Length);
                foreach (var renderer in candidates)
                {
                    if (ownsRenderer != null && !ownsRenderer(renderer)) continue;
                    var entry = new RendererMaterials { Renderer = renderer, Particle = renderer as ParticleSystemRenderer };
                    renderer.GetSharedMaterials(entry.Original);
                    foreach (var material in entry.Original) entry.Ink.Add(owner.Variant(material));
                    if (entry.Particle)
                    {
                        entry.OriginalTrail = entry.Particle.trailMaterial;
                        entry.InkTrail = owner.Variant(entry.OriginalTrail);
                    }
                    renderers.Add(entry);
                }
            }

            public void Apply(bool useInk)
            {
                if (!IsCurrent || applied == useInk) return;
                SetMaterials(useInk);
                if (useInk) owner.appliedBindings.Add(this);
                else owner.appliedBindings.Remove(this);
                applied = useInk;
            }

            internal void Restore() => SetMaterials(false);

            private void SetMaterials(bool useInk)
            {
                foreach (var entry in renderers)
                {
                    if (!entry.Renderer) continue;
                    entry.Renderer.SetSharedMaterials(useInk ? entry.Ink : entry.Original);
                    if (entry.Particle && entry.OriginalTrail)
                        entry.Particle.trailMaterial = useInk ? entry.InkTrail : entry.OriginalTrail;
                }
            }
        }
    }
}
