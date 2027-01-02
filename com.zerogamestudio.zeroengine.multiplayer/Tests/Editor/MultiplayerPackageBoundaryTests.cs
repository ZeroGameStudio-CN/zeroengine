using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor.Compilation;
using UnityEditor.PackageManager;
using UnityEngine;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class MultiplayerPackageBoundaryTests
    {
        private static string PackageRoot
        {
            get
            {
                PackageInfo packageInfo = PackageInfo.FindForAssembly(
                    typeof(MultiplayerPackageBoundaryTests).Assembly);
                Assert.That(packageInfo, Is.Not.Null);
                Assert.That(
                    packageInfo.name,
                    Is.EqualTo("com.zerogamestudio.zeroengine.multiplayer"));
                return packageInfo.assetPath;
            }
        }

        [Test]
        public void CoreSource_HasNoUnitySdkOrConsumerDependency()
        {
            string coreRoot = Path.Combine(PackageRoot, "Runtime", "Core");
            string[] runtimeFiles = Directory.GetFiles(
                coreRoot,
                "*.cs",
                SearchOption.AllDirectories);
            Assert.That(runtimeFiles, Is.Not.Empty);

            string source = string.Join("\n", runtimeFiles.Select(File.ReadAllText));
            Assert.That(source, Does.Not.Contain("UnityEngine"));
            Assert.That(source, Does.Not.Contain("FishNet"));
            Assert.That(source, Does.Not.Contain("Steamworks"));
            Assert.That(source, Does.Not.Contain("Unity.Netcode"));
            Assert.That(source, Does.Not.Contain("Unity.Services"));
            Assert.That(source, Does.Not.Contain("POB"));
            Assert.That(source, Does.Not.Contain("GalleryKeeper"));

            string asmdef = File.ReadAllText(Path.Combine(
                coreRoot,
                "ZeroEngine.Multiplayer.Core.asmdef"));
            Assert.That(asmdef, Does.Contain("\"references\": []"));
            Assert.That(asmdef, Does.Contain("\"noEngineReferences\": true"));
        }

        [Test]
        public void RecoverySource_HasNoUnitySdkOrConsumerDependency()
        {
            string recoveryRoot = Path.Combine(PackageRoot, "Runtime", "Recovery");
            string[] runtimeFiles = Directory.GetFiles(
                recoveryRoot,
                "*.cs",
                SearchOption.AllDirectories);
            Assert.That(runtimeFiles, Is.Not.Empty);

            string source = string.Join("\n", runtimeFiles.Select(File.ReadAllText));
            Assert.That(source, Does.Not.Contain("UnityEngine"));
            Assert.That(source, Does.Not.Contain("FishNet"));
            Assert.That(source, Does.Not.Contain("Steamworks"));
            Assert.That(source, Does.Not.Contain("Unity.Netcode"));
            Assert.That(source, Does.Not.Contain("Unity.Services"));
            Assert.That(source, Does.Not.Contain("POB"));
            Assert.That(source, Does.Not.Contain("GalleryKeeper"));

            string asmdef = File.ReadAllText(Path.Combine(
                recoveryRoot,
                "ZeroEngine.Multiplayer.Recovery.asmdef"));
            Assert.That(asmdef, Does.Contain("ZeroEngine.Multiplayer.Core"));
            Assert.That(asmdef, Does.Contain("ZeroEngine.Multiplayer.Replication"));
            Assert.That(asmdef, Does.Not.Contain("FishNet"));
            Assert.That(asmdef, Does.Not.Contain("Steam"));
            Assert.That(asmdef, Does.Contain("\"noEngineReferences\": true"));
        }

        [Test]
        public void UnityConfiguration_IsInDedicatedAssembly()
        {
            string configurationRoot = Path.Combine(PackageRoot, "Runtime", "Configuration");
            Assert.That(
                File.Exists(Path.Combine(configurationRoot, "MultiplayerSessionConfig.cs")),
                Is.True);

            string asmdef = File.ReadAllText(Path.Combine(
                configurationRoot,
                "ZeroEngine.Multiplayer.Configuration.asmdef"));
            Assert.That(asmdef, Does.Contain("ZeroEngine.Multiplayer.Core"));
            Assert.That(asmdef, Does.Contain("\"noEngineReferences\": false"));
        }

        [Test]
        public void PresentationSource_HasNoUnitySdkOrConsumerDependency()
        {
            string presentationRoot = Path.Combine(PackageRoot, "Runtime", "Presentation");
            string[] runtimeFiles = Directory.GetFiles(
                presentationRoot,
                "*.cs",
                SearchOption.AllDirectories);
            Assert.That(runtimeFiles, Is.Not.Empty);

            string source = string.Join("\n", runtimeFiles.Select(File.ReadAllText));
            Assert.That(source, Does.Not.Contain("UnityEngine"));
            Assert.That(source, Does.Not.Contain("FishNet"));
            Assert.That(source, Does.Not.Contain("Steamworks"));
            Assert.That(source, Does.Not.Contain("POB"));

            string asmdef = File.ReadAllText(Path.Combine(
                presentationRoot,
                "ZeroEngine.Multiplayer.Presentation.asmdef"));
            Assert.That(asmdef, Does.Contain("ZeroEngine.Multiplayer.Core"));
            Assert.That(asmdef, Does.Contain("\"noEngineReferences\": true"));
        }

        [Test]
        public void ProtocolAndSessionSource_HaveNoUnitySdkOrConsumerDependency()
        {
            foreach (string folder in new[] { "Protocol", "Session" })
            {
                string dir = Path.Combine(PackageRoot, "Runtime", folder);
                string[] runtimeFiles = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories);
                Assert.That(runtimeFiles, Is.Not.Empty);

                string source = string.Join("\n", runtimeFiles.Select(File.ReadAllText));
                Assert.That(source, Does.Not.Contain("UnityEngine"));
                Assert.That(source, Does.Not.Contain("FishNet"));
                Assert.That(source, Does.Not.Contain("Steamworks"));
                Assert.That(source, Does.Not.Contain("Unity.Netcode"));
                Assert.That(source, Does.Not.Contain("Unity.Services"));
                Assert.That(source, Does.Not.Contain("POB"));
                Assert.That(source, Does.Not.Contain("GalleryKeeper"));

                string asmdef = File.ReadAllText(Path.Combine(dir, $"ZeroEngine.Multiplayer.{folder}.asmdef"));
                Assert.That(asmdef, Does.Contain("\"noEngineReferences\": true"));
            }
        }

        [Test]
        public void OptionalSdkAssemblies_AreVersionGated()
        {
            AssertVersionGate(
                Path.Combine("Runtime", "FishNet", "ZeroEngine.Multiplayer.FishNet.asmdef"),
                "com.firstgeargames.fishnet",
                "ZEROENGINE_MULTIPLAYER_FISHNET");
            AssertVersionGate(
                Path.Combine("Runtime", "Steam", "ZeroEngine.Multiplayer.Steam.asmdef"),
                "com.rlabrecque.steamworks.net",
                "ZEROENGINE_MULTIPLAYER_STEAMWORKS");
            AssertVersionGate(
                Path.Combine("Runtime", "UI", "ZeroEngine.Multiplayer.UI.asmdef"),
                "com.zerogamestudio.zeroengine.ui",
                "ZE_MULTIPLAYER_HAS_UI");
            AssertVersionGate(
                Path.Combine("Runtime", "Localization", "ZeroEngine.Multiplayer.Localization.asmdef"),
                "com.zerogamestudio.zeroengine.localization",
                "ZE_MULTIPLAYER_HAS_LOCALIZATION");
            AssertVersionGate(
                Path.Combine("Runtime", "TcePresentation", "ZeroEngine.Multiplayer.TcePresentation.asmdef"),
                "com.zerogamestudio.zeroengine.tce.presentation",
                "ZE_MULTIPLAYER_HAS_TCE_PRESENTATION");
            AssertVersionGate(
                Path.Combine("Runtime", "GameFeel", "ZeroEngine.Multiplayer.GameFeel.asmdef"),
                "com.zerogamestudio.zeroengine.render",
                "ZE_MULTIPLAYER_HAS_GAMEFEEL");
            AssertVersionGate(
                Path.Combine("Runtime", "Preview", "ZeroEngine.Multiplayer.Preview.asmdef"),
                "com.zerogamestudio.zeroengine.authoring",
                "ZE_MULTIPLAYER_HAS_PREVIEW");
            AssertVersionGate(
                Path.Combine("Runtime", "Persistence", "ZeroEngine.Multiplayer.Persistence.asmdef"),
                "com.zerogamestudio.zeroengine.persistence",
                "ZE_MULTIPLAYER_HAS_PERSISTENCE");
            AssertVersionGate(
                Path.Combine("Runtime", "ModSystem", "ZeroEngine.Multiplayer.ModSystem.asmdef"),
                "com.zerogamestudio.zeroengine.modsystem",
                "ZE_MULTIPLAYER_HAS_MODSYSTEM");
            AssertVersionGate(
                Path.Combine("Runtime", "Dlc", "ZeroEngine.Multiplayer.Dlc.asmdef"),
                "com.zerogamestudio.zeroengine.game-modes",
                "ZE_MULTIPLAYER_HAS_DLC");
            AssertVersionGate(
                Path.Combine("Runtime", "Audio", "ZeroEngine.Multiplayer.Audio.asmdef"),
                "com.zerogamestudio.zeroengine.audio",
                "ZE_MULTIPLAYER_HAS_AUDIO");
            AssertVersionGate(
                Path.Combine("Runtime", "FogOfWar", "ZeroEngine.Multiplayer.FogOfWar.asmdef"),
                "com.zerogamestudio.zeroengine.spatial",
                "ZE_MULTIPLAYER_HAS_FOGOFWAR");
            AssertVersionGate(
                Path.Combine("Runtime", "Achievement", "ZeroEngine.Multiplayer.Achievement.asmdef"),
                "com.zerogamestudio.zeroengine.progression",
                "ZE_MULTIPLAYER_HAS_ACHIEVEMENT");
            AssertVersionGate(
                Path.Combine("Runtime", "Narrative", "ZeroEngine.Multiplayer.Narrative.asmdef"),
                "com.zerogamestudio.zeroengine.narrative",
                "ZE_MULTIPLAYER_HAS_NARRATIVE");
        }

        [Test]
        public void PackageManifest_KeepsNetworkingSdksOptional()
        {
            string manifest = File.ReadAllText(Path.Combine(PackageRoot, "package.json"));
            Match dependencies = Regex.Match(manifest, "\\\"dependencies\\\"\\s*:\\s*\\{(?<body>[^}]*)\\}");
            Assert.That(dependencies.Success, Is.True);
            string body = dependencies.Groups["body"].Value;
            Assert.That(body, Does.Contain("com.zerogamestudio.zeroengine.editor-ui"));
            Assert.That(body, Does.Not.Contain("com.firstgeargames.fishnet"));
            Assert.That(body, Does.Not.Contain("com.rlabrecque.steamworks.net"));
            Assert.That(body, Does.Not.Contain("com.unity.netcode.gameobjects"));
        }

        [TestCase("Runtime/Steam/ZeroEngine.Multiplayer.Steam.asmdef")]
        [TestCase("Tests/Editor/Steam/ZeroEngine.Multiplayer.Tests.Steam.Editor.asmdef")]
        public void SteamLegacyOptIn_CannotOverrideAnUnsupportedUpmSdk(string relativePath)
        {
            string source = File.ReadAllText(Path.Combine(PackageRoot, relativePath));
            var gate = JsonUtility.FromJson<AssemblyGate>(source);
            const string standalone = "UNITY_STANDALONE";
            const string tests = "UNITY_INCLUDE_TESTS";
            const string supported = "ZEROENGINE_MULTIPLAYER_STEAMWORKS";
            const string upmPresent = "ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT";
            const string legacy = "STEAMWORKS_NET";

            bool Enabled(params string[] symbols) =>
                CompilationPipeline.IsDefineConstraintsCompatible(symbols, gate.defineConstraints);

            Assert.That(Enabled(standalone, tests), Is.False);
            Assert.That(Enabled(standalone, tests, legacy), Is.True,
                "The verified Assets installation remains available.");
            Assert.That(Enabled(standalone, tests, supported, upmPresent), Is.True);
            Assert.That(Enabled(standalone, tests, upmPresent), Is.False);
            Assert.That(Enabled(standalone, tests, upmPresent, legacy), Is.False,
                "An out-of-range UPM package takes precedence over the legacy opt-in.");
            Assert.That(Enabled(tests, supported, upmPresent, legacy), Is.False);
        }

        [Serializable]
        private sealed class AssemblyGate
        {
            public string[] defineConstraints;
        }

        private static void AssertVersionGate(
            string relativeAsmdefPath,
            string packageName,
            string define)
        {
            string asmdef = File.ReadAllText(Path.Combine(PackageRoot, relativeAsmdefPath));
            Assert.That(asmdef, Does.Contain(packageName));
            Assert.That(asmdef, Does.Contain(define));
            Assert.That(asmdef, Does.Contain("\"defineConstraints\""));
            Assert.That(asmdef, Does.Contain("\"versionDefines\""));
        }
    }
}
