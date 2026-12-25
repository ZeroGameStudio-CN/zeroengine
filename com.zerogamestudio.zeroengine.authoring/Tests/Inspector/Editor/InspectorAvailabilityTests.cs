using NUnit.Framework;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class InspectorAvailabilityTests
    {
        [TestCase("Float:float", "0.72", "0.85", "+0.13")]
        [TestCase("Integer:int", "8", "3", "-5")]
        [TestCase("Float:double", "1e308", "1", null)]
        [TestCase("Float:float", "0", "1", "+1")]
        [TestCase("Float:float", "0", "0.000000000000000000000000000001", null)]
        [TestCase("String:string", "007", "008", null)]
        [TestCase("Enum:Enum", "1", "2", null)]
        public void DeltaOnlyDescribesComparableNumbers(string signature, string before, string after, string expected)
        {
            Assert.That(InspectorValueComparison.Delta(signature, before, after), Is.EqualTo(expected));
        }

        [TestCase(null, false, "absent")]
        [TestCase("1.0.0", false, "unsupported")]
        [TestCase("1.0.1", false, "adapter-missing")]
        [TestCase("1.0.1", true, "adapter-loaded")]
        [TestCase("1.2.3", true, "adapter-loaded")]
        [TestCase("2.0.0", true, "unsupported")]
        [TestCase("1.2.3-beta.4", false, "unsupported")]
        [TestCase("broken", false, "unsupported")]
        public void DoNotInferCommandsFromInstallation(string version, bool loaded, string connector)
        {
            var info = InspectorAvailability.Evaluate("trial", "LocalTarball", version, loaded, false);
            Assert.AreEqual(connector, info.connector);
            Assert.IsFalse(info.commandsVerified);
            Assert.AreEqual(version != null, info.pipelinePresent);
        }
    }
}
