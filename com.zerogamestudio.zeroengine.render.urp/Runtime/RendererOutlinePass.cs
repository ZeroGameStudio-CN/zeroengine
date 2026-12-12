using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Replays a group of visible renderers with their authored color passes into a shared mask,
    /// then composites one screen-space contour. Enqueue explicitly on the desired URP camera.
    /// </summary>
    public sealed class RendererOutlinePass : ScriptableRenderPass
    {
        private static readonly int WidthId = Shader.PropertyToID("_Width");
        private static readonly ShaderTagId lightMode = new("LightMode");
        private readonly List<List<Renderer>> sources = new();
        private readonly List<Material> materials = new();
        private readonly Dictionary<Shader, int> colorPasses = new();
        private readonly Plane[] planes = new Plane[6];
        private readonly Material outline;

        /// <summary>Number of registered renderer groups, including groups whose geometry is temporarily hidden.</summary>
        public int GroupCount => sources.Count;

        /// <summary>The caller owns the material and keeps each registered list live until removal.</summary>
        public RendererOutlinePass(Material outline)
        {
            if (!outline) throw new System.ArgumentNullException(nameof(outline));
            this.outline = outline;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            requiresIntermediateTexture = true;
        }

        /// <summary>Borrow a live renderer list without copying it or modifying any renderer state.</summary>
        public bool AddGroup(List<Renderer> group)
        {
            if (group == null) throw new System.ArgumentNullException(nameof(group));
            if (sources.Contains(group)) return false;
            sources.Add(group);
            return true;
        }

        public bool RemoveGroup(List<Renderer> group) => sources.Remove(group);

        private int ColorPass(Shader shader)
        {
            if (colorPasses.TryGetValue(shader, out int pass)) return pass;
            for (pass = 0; pass < shader.passCount; pass++)
            {
                string tag = shader.FindPassTagValue(pass, lightMode).name;
                if (string.IsNullOrEmpty(tag) || tag is "UniversalForward" or "UniversalForwardOnly" or "Universal2D"
                    or "SRPDefaultUnlit" or "LightweightForward" or "ForwardBase" or "Always") break;
            }
            return colorPasses[shader] = pass < shader.passCount ? pass : -1;
        }

        private sealed class MaskData
        {
            public readonly List<(Renderer renderer, Material material, int slot, int pass)> draws = new();
        }

        private sealed class OutlineData
        {
            public TextureHandle mask, destination;
            public Material material;
            public Rect clip;
            public int height;
        }

        // Project the AABB onto both camera axes. Padding covers the outermost bilinear
        // sample. Perspective, split-screen and dynamic backings retain full coverage.
        private struct CoverageBounds
        {
            private Vector2 min, max;
            private readonly Matrix4x4 projection;
            private readonly Vector3 axisX, axisY;
            private readonly bool crop;

            public CoverageBounds(Camera camera)
            {
                crop = camera.orthographic && camera.rect == new Rect(0f, 0f, 1f, 1f) &&
                    !camera.allowDynamicResolution && !camera.stereoEnabled;
                projection = camera.projectionMatrix * camera.worldToCameraMatrix;
                axisX = new Vector3(Mathf.Abs(projection.m00), Mathf.Abs(projection.m01), Mathf.Abs(projection.m02));
                axisY = new Vector3(Mathf.Abs(projection.m10), Mathf.Abs(projection.m11), Mathf.Abs(projection.m12));
                min = crop ? Vector2.one : Vector2.zero;
                max = crop ? Vector2.zero : Vector2.one;
            }

            public void Include(Bounds bounds)
            {
                if (!crop) return;
                Vector2 center = projection.MultiplyPoint3x4(bounds.center);
                var radius = new Vector2(Vector3.Dot(axisX, bounds.extents), Vector3.Dot(axisY, bounds.extents));
                min = Vector2.Min(min, (Vector2.one + center - radius) * .5f);
                max = Vector2.Max(max, (Vector2.one + center + radius) * .5f);
            }

            public Rect Pixels(Vector2Int size, float width)
            {
                int pad = 2 + Mathf.CeilToInt(width * size.y / 1080f);
                return Rect.MinMaxRect(
                    Mathf.Max(0, Mathf.FloorToInt(min.x * size.x) - pad),
                    Mathf.Max(0, Mathf.FloorToInt(min.y * size.y) - pad),
                    Mathf.Min(size.x, Mathf.CeilToInt(max.x * size.x) + pad),
                    Mathf.Min(size.y, Mathf.CeilToInt(max.y * size.y) + pad));
            }
        }

        private void GatherDraws(Camera camera, MaskData mask, ref CoverageBounds coverage)
        {
            mask.draws.Clear();
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            foreach (var group in sources)
            foreach (var renderer in group)
            {
                if (!renderer || !renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy ||
                    (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0 ||
                    (renderer is SpriteRenderer sprite && !sprite.sprite)) continue;
                var bounds = renderer.bounds;
                if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;
                renderer.GetSharedMaterials(materials);
                int start = mask.draws.Count;
                for (int slot = 0; slot < materials.Count; slot++)
                {
                    var material = materials[slot];
                    if (!material || !material.shader) continue;
                    int pass = ColorPass(material.shader);
                    if (pass >= 0) mask.draws.Add((renderer, material, slot, pass));
                }
                if (mask.draws.Count != start) coverage.Include(bounds);
            }
            materials.Clear();
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var camera = frameData.Get<UniversalCameraData>().camera;
            var resources = frameData.Get<UniversalResourceData>();
            var color = resources.activeColorTexture;
            if (!color.IsValid() || !outline || sources.Count == 0) return;
            var desc = graph.GetTextureDesc(color);
            desc.name = "Renderer outline coverage";
            desc.format = GraphicsFormat.R8G8B8A8_UNorm;
            desc.clearColor = Color.clear;
            desc.clearBuffer = true;
            desc.bindTextureMS = false;
            var mask = graph.CreateTexture(desc);
            var size = desc.CalculateFinalDimensions();
            var coverage = new CoverageBounds(camera);
            using (var builder = graph.AddRasterRenderPass<MaskData>("Renderer outline coverage", out var data))
            {
                GatherDraws(camera, data, ref coverage);
                // Authored particle shaders can sample the camera depth, opaque texture or light atlas.
                builder.UseAllGlobalTextures(true);
                builder.SetRenderAttachment(mask, 0, AccessFlags.Write);
                var depth = resources.activeDepthTexture;
                if (depth.IsValid() && graph.GetTextureDesc(depth).msaaSamples == desc.msaaSamples && graph.GetTextureDesc(depth).CalculateFinalDimensions() == size)
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
                builder.SetRenderFunc(static (MaskData data, RasterGraphContext context) =>
                {
                    foreach (var draw in data.draws)
                        context.cmd.DrawRenderer(draw.renderer, draw.material, draw.slot, draw.pass);
                    data.draws.Clear();
                });
                if (data.draws.Count == 0) return;
            }
            using (var builder = graph.AddRasterRenderPass<OutlineData>("Renderer outline composite", out var data))
            {
                data.mask = mask;
                data.destination = color;
                data.material = outline;
                data.clip = outline.HasProperty(WidthId)
                    ? coverage.Pixels(size, outline.GetFloat(WidthId))
                    : new Rect(0, 0, size.x, size.y);
                data.height = size.y;
                builder.UseTexture(mask, AccessFlags.Read);
                // Fixed-function alpha blending preserves the existing camera color.
                builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (OutlineData data, RasterGraphContext context) =>
                {
                    RTHandle texture = data.mask;
                    Vector2 scale = texture.useScaling ? (Vector2)texture.rtHandleProperties.rtHandleScale : Vector2.one;
                    bool flip = context.GetTextureUVOrigin(in data.mask) != context.GetTextureUVOrigin(in data.destination);
                    var bias = flip ? new Vector4(scale.x, -scale.y, 0f, scale.y) : new Vector4(scale.x, scale.y, 0f, 0f);
                    var clip = data.clip;
                    if (clip.width <= 0f || clip.height <= 0f) return;
                    if (SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in data.destination) == TextureUVOrigin.BottomLeft)
                        clip.y = data.height - clip.yMax;
                    context.cmd.EnableScissorRect(clip);
                    try { Blitter.BlitTexture(context.cmd, texture, bias, data.material, 0); }
                    finally { context.cmd.DisableScissorRect(); }
                });
            }
        }
    }
}
