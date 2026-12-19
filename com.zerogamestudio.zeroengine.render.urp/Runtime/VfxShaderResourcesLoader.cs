using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Resources loader for portable URP 2D beam, intersection flare, pixel spark, and sprite afterimage shaders.
    /// </summary>
    public static class VfxShaderResourcesLoader
    {
        public const string EnergyBeamPath = "ZeroEngine/VFX/ZeroEngineEnergyBeam";
        public const string BeamContactFlarePath = "ZeroEngine/VFX/ZeroEngineBeamContactFlare";
        public const string CrossCoreFlarePath = "ZeroEngine/VFX/ZeroEngineCrossCoreFlare";
        public const string PixelSparkPath = "ZeroEngine/VFX/ZeroEnginePixelSpark";
        public const string SpriteAfterimagePath = "ZeroEngine/VFX/ZeroEngineSpriteAfterimage";
        public const string SpriteEntryGatherPath = "ZeroEngine/VFX/ZeroEngineSpriteEntryGather";

        public static Shader LoadEnergyBeam() => Resources.Load<Shader>(EnergyBeamPath);
        public static Shader LoadBeamContactFlare() => Resources.Load<Shader>(BeamContactFlarePath);
        public static Shader LoadCrossCoreFlare() => Resources.Load<Shader>(CrossCoreFlarePath);
        public static Shader LoadPixelSpark() => Resources.Load<Shader>(PixelSparkPath);
        public static Shader LoadSpriteAfterimage() => Resources.Load<Shader>(SpriteAfterimagePath);
        public static Shader LoadSpriteEntryGather() => Resources.Load<Shader>(SpriteEntryGatherPath);
    }
}
