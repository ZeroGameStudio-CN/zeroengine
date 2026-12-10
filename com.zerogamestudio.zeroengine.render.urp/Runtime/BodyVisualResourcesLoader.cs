using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    public static class BodyVisualResourcesLoader
    {
        public const string BodyPath = "ZeroEngine/BodyVisuals/EntityBodyVisual";
        public const string SurfacePath = "ZeroEngine/BodyVisuals/EntityBodySurface";
        public const string SpecksPath = "ZeroEngine/BodyVisuals/EntityBodySpecks";
        public const string StatusFinalPath = "ZeroEngine/BodyVisuals/EntityBodyStatusFinal";
        public const string VisibleStatusPath = "ZeroEngine/BodyVisuals/BodyVisibleStatus";
        public const string MaskReductionPath = "ZeroEngine/BodyVisuals/BodyMaskReduction";
        public const string BleedSurfacePath = "ZeroEngine/BodyVisuals/BleedSurface";
        public const string BleedWorldDropsPath = "ZeroEngine/BodyVisuals/BleedWorldDrops";
        public const string IceFragmentsPath = "ZeroEngine/BodyVisuals/EntityIceFragments";
        public const string PixelIceShardPath = "ZeroEngine/BodyVisuals/PixelIceShard";
        public const string PixelIcePuddlePath = "ZeroEngine/BodyVisuals/PixelIcePuddle";
        public const string NanoHexBarrierPath = "ZeroEngine/BodyVisuals/NanoHexBarrier";

        public static BodyVisualResources Load() => new BodyVisualResources(
            Resources.Load<Shader>(BodyPath),
            Resources.Load<Shader>(SurfacePath),
            Resources.Load<Shader>(SpecksPath),
            Resources.Load<Shader>(VisibleStatusPath),
            Resources.Load<Shader>(MaskReductionPath),
            Resources.Load<Shader>(BleedSurfacePath),
            Resources.Load<Shader>(BleedWorldDropsPath));

        public static Shader LoadStatusFinal() => Resources.Load<Shader>(StatusFinalPath);
        public static Shader LoadVisibleStatus() => Resources.Load<Shader>(VisibleStatusPath);
        public static Shader LoadMaskReduction() => Resources.Load<Shader>(MaskReductionPath);
        public static Shader LoadBleedSurface() => Resources.Load<Shader>(BleedSurfacePath);
        public static Shader LoadBleedWorldDrops() => Resources.Load<Shader>(BleedWorldDropsPath);
        public static Shader LoadIceFragments() => Resources.Load<Shader>(IceFragmentsPath);
        public static Shader LoadPixelIceShard() => Resources.Load<Shader>(PixelIceShardPath);
        public static Shader LoadPixelIcePuddle() => Resources.Load<Shader>(PixelIcePuddlePath);
        public static Shader LoadNanoHexBarrier() => Resources.Load<Shader>(NanoHexBarrierPath);
    }
}
