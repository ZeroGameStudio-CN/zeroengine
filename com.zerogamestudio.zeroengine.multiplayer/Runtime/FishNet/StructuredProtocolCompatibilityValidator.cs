#if ZEROENGINE_MULTIPLAYER_FISHNET
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>
    /// Bridges <see cref="StructuredHandshakeEvaluator"/> to <see cref="IProtocolCompatibilityValidator{TDescriptor}"/>
    /// while retaining the latest detailed evaluation result for localized UI and diagnostics.
    /// </summary>
    public sealed class StructuredProtocolCompatibilityValidator : IProtocolCompatibilityValidator<StructuredHandshakeDescriptor>
    {
        private readonly HandshakePolicy _policy;

        public StructuredProtocolCompatibilityValidator(HandshakePolicy policy = default)
        {
            _policy = policy.RequireExactBuild || !policy.AllowMinorSkew ? policy : HandshakePolicy.Default;
        }

        public HandshakePolicy Policy => _policy;
        public HandshakeEvaluationResult LastResult { get; private set; }

        public byte Validate(StructuredHandshakeDescriptor client, StructuredHandshakeDescriptor server)
        {
            HandshakeEvaluationResult result = StructuredHandshakeEvaluator.Evaluate(client, server, _policy);
            LastResult = result;
            return (byte)result.RejectionCode;
        }

        /// <summary>
        /// Computes exact negotiated engine PresenceCapabilities from the most recent accepted evaluation,
        /// preserving bits required by both peers via <see cref="PresenceCapabilityNegotiator"/>.
        /// </summary>
        public PresenceCapabilities ResolveEffectivePresenceCapabilities(StructuredHandshakeDescriptor localDescriptor)
        {
            if (localDescriptor == null || !LastResult.Accepted)
            {
                return PresenceCapabilities.None;
            }

            PresenceCapabilities localRequired =
                (PresenceCapabilities)(localDescriptor.RequiredCapabilities & (ulong)PresenceCapabilities.ReservedMask);
            return PresenceCapabilityNegotiator.ResolveEffective(
                localRequired,
                LastResult.NegotiatedOptionalCapabilities);
        }
    }
}
#endif
