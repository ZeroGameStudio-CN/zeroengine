#if ZE_MULTIPLAYER_HAS_LOCALIZATION
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Localization;
using ZeroEngine.Multiplayer.Localization;
using ZeroEngine.Multiplayer.Presentation;

namespace ZeroEngine.Multiplayer.Tests.Localization
{
    public sealed class MultiplayerLocalizationBridgeTests
    {
        [Test]
        public void Resolver_FallsBackCleanlyWithoutSpawningSingletonWhenManagerAbsent()
        {
            var fallback = new DelegateMultiplayerTextResolver(key => key == "k.hello" ? "Hi {0}" : key);
            var resolver = new ZeroEngineLocalizationTextResolver("Multiplayer", fallback);

            Assert.That(resolver.Resolve("k.hello", new[] { "P1" }), Is.EqualTo("Hi P1"));
            Assert.That(Object.FindFirstObjectByType<LocalizationManager>(), Is.Null);
        }
    }
}
#endif
