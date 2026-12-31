using System.Linq;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.Editor;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class MultiplayerSetupValidatorTests
    {
        [Test]
        public void ValidateConfig_NullConfigReturnsActionableError()
        {
            var issues = MultiplayerSetupValidator.ValidateConfig(null);

            Assert.That(issues.Count, Is.EqualTo(1));
            Assert.That(issues[0].Code, Is.EqualTo("multiplayer.setup.config_missing"));
            Assert.That(issues[0].Severity, Is.EqualTo(MultiplayerSetupIssueSeverity.Error));
        }

        [Test]
        public void Validate_RelayModeRequiresFishNetTransportRatherThanTugboatOrSteam()
        {
            MultiplayerSessionConfig config = ScriptableObject.CreateInstance<MultiplayerSessionConfig>();
            try
            {
                var issues = MultiplayerSetupValidator.Validate(
                    config,
                    TransportMode.Relay,
                    scanSteamLifecycleSources: false);

                Assert.That(issues.Any(i => i.Message.Contains("FishNet relay transport")), Is.True);
                Assert.That(issues.Any(i => i.Message.Contains("Tugboat local transport")), Is.False);
                Assert.That(issues.Any(i => i.Message.Contains("SteamRuntimeOwner")), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(config);
            }
        }
    }
}
