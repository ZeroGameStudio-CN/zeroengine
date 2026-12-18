using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BeamVfxShadersTests
    {
        [Test]
        public void LoadAllBeamVfxShaders_ResolvesSupportedErrorFreeUrpShaders()
        {
            AssertValidShader(VfxShaderResourcesLoader.LoadEnergyBeam(), "ZeroEngine/VFX/EnergyBeam2D");
            AssertValidShader(VfxShaderResourcesLoader.LoadBeamContactFlare(), "ZeroEngine/VFX/BeamContactFlare2D");
            AssertValidShader(VfxShaderResourcesLoader.LoadCrossCoreFlare(), "ZeroEngine/VFX/CrossCoreFlare2D");
            AssertValidShader(VfxShaderResourcesLoader.LoadPixelSpark(), "ZeroEngine/VFX/PixelSpark2D");
            AssertValidShader(VfxShaderResourcesLoader.LoadSpriteAfterimage(), "ZeroEngine/VFX/SpriteAfterimage2D");
        }

        private static void AssertValidShader(Shader shader, string expectedName)
        {
            Assert.That(shader, Is.Not.Null, $"Expected URP VFX shader '{expectedName}' to load from Resources.");
            Assert.That(shader.name, Is.EqualTo(expectedName));
            Assert.That(shader.isSupported, Is.True, $"Shader '{expectedName}' must be supported.");
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, $"Shader '{expectedName}' must compile without errors.");
        }
    }
}
