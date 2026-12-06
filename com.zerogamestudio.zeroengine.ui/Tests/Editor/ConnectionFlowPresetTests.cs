
using NUnit.Framework;

namespace ZeroEngine.UI.Tests
{
    public sealed class ConnectionFlowPresetTests
    {
        [TestCase(ConnectionState.Locked, false, ConnectionInteraction.Idle, ConnectionEnd.None, false, ConnectionFlow.None)]
        [TestCase(ConnectionState.Locked, true, ConnectionInteraction.Focus, ConnectionEnd.Destination, false, ConnectionFlow.None)]
        [TestCase(ConnectionState.Locked, true, ConnectionInteraction.Confirmed, ConnectionEnd.Source, true, ConnectionFlow.None)]
        [TestCase(ConnectionState.Reachable, true, ConnectionInteraction.Idle, ConnectionEnd.None, false, ConnectionFlow.SourcePreview)]
        [TestCase(ConnectionState.Learned, false, ConnectionInteraction.Idle, ConnectionEnd.None, false, ConnectionFlow.Forward)]
        [TestCase(ConnectionState.Learned, true, ConnectionInteraction.Idle, ConnectionEnd.None, false, ConnectionFlow.None)]
        [TestCase(ConnectionState.Learned, false, ConnectionInteraction.Focus, ConnectionEnd.Source, false, ConnectionFlow.Forward)]
        [TestCase(ConnectionState.Learned, false, ConnectionInteraction.Focus, ConnectionEnd.Destination, false, ConnectionFlow.Forward)]
        [TestCase(ConnectionState.Learned, true, ConnectionInteraction.Focus, ConnectionEnd.Source, false, ConnectionFlow.Forward)]
        [TestCase(ConnectionState.Learned, true, ConnectionInteraction.Focus, ConnectionEnd.Destination, false, ConnectionFlow.Reverse)]
        [TestCase(ConnectionState.Reachable, true, ConnectionInteraction.Focus, ConnectionEnd.Destination, false, ConnectionFlow.SourcePreview)]
        [TestCase(ConnectionState.Learned, true, ConnectionInteraction.Focus, ConnectionEnd.None, false, ConnectionFlow.None)]
        [TestCase(ConnectionState.Reachable, true, ConnectionInteraction.Confirmed, ConnectionEnd.Destination, true, ConnectionFlow.Forward)]
        [TestCase(ConnectionState.Reachable, false, ConnectionInteraction.Confirmed, ConnectionEnd.Source, false, ConnectionFlow.None)]
        [TestCase(ConnectionState.Learned, true, ConnectionInteraction.Confirmed, ConnectionEnd.Destination, true, ConnectionFlow.None)]
        public void ProgressionSelectsOneCue(ConnectionState state, bool reciprocal, ConnectionInteraction interaction,
            ConnectionEnd end, bool becameReachable, ConnectionFlow expected)
        {
            Assert.That(ConnectionFlowPreset.Progression.Resolve(state, reciprocal, interaction, end, becameReachable), Is.EqualTo(expected));
        }

        [Test]
        public void OnFocusSuppressesIdleWithoutLosingFocusOrConfirmation()
        {
            var preset = ConnectionFlowPreset.OnFocus;
            Assert.That(preset.Resolve(ConnectionState.Learned, false, ConnectionInteraction.Idle), Is.EqualTo(ConnectionFlow.None));
            Assert.That(preset.Resolve(ConnectionState.Learned, false, ConnectionInteraction.Focus, ConnectionEnd.Destination),
                Is.EqualTo(ConnectionFlow.Forward));
            Assert.That(preset.Resolve(ConnectionState.Reachable, false, ConnectionInteraction.Confirmed, becameReachable: true),
                Is.EqualTo(ConnectionFlow.Forward));
        }

        [Test]
        public void OnConfirmationSuppressesIdleAndFocus()
        {
            var preset = ConnectionFlowPreset.OnConfirmation;
            Assert.That(preset.Resolve(ConnectionState.Reachable, false, ConnectionInteraction.Idle), Is.EqualTo(ConnectionFlow.None));
            Assert.That(preset.Resolve(ConnectionState.Learned, true, ConnectionInteraction.Focus, ConnectionEnd.Destination),
                Is.EqualTo(ConnectionFlow.None));
            Assert.That(preset.Resolve(ConnectionState.Reachable, false, ConnectionInteraction.Confirmed, becameReachable: true),
                Is.EqualTo(ConnectionFlow.Forward));
        }
    }
}
