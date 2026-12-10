using UnityEngine;
namespace ZeroEngine.Render
{
    /// <summary>Borrowed backend shaders. No engine pipeline, project path or loader is selected here.</summary>
    public readonly struct BodyVisualResources
    {
        public Shader Body { get; }
        public Shader Surface { get; }
        public Shader Specks { get; }
        public Shader VisibleStatus { get; }
        public Shader MaskReduction { get; }
        public Shader BleedSurface { get; }
        public Shader BleedWorldDrops { get; }

        public BodyVisualResources(Shader body, Shader surface, Shader specks)
            : this(body, surface, specks, null, null, null, null) { }

        public BodyVisualResources(Shader body, Shader surface, Shader specks,
            Shader visibleStatus, Shader maskReduction, Shader bleedSurface, Shader bleedWorldDrops)
        {
            Body = body;
            Surface = surface;
            Specks = specks;
            VisibleStatus = visibleStatus;
            MaskReduction = maskReduction;
            BleedSurface = bleedSurface;
            BleedWorldDrops = bleedWorldDrops;
        }
    }
    public interface IRenderPoseSource
    {
        bool TryCapture(RenderPoseSnapshot snapshot, Transform origin);
    }
}
