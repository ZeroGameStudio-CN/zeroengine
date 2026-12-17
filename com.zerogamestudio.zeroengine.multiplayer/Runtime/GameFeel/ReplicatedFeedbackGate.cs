#if ZE_MULTIPLAYER_HAS_GAMEFEEL
using System;
using ZeroEngine.GameFeel;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.GameFeel
{
    public enum ReplicatedFeedbackAudience : byte
    {
        LocalActor = 0,
        RemotePeer = 1,
        WorldEnvironment = 2
    }

    public readonly struct RemoteFeedbackPolicy
    {
        public static readonly RemoteFeedbackPolicy Default = new RemoteFeedbackPolicy(
            remoteStrengthScale: 0.45,
            environmentStrengthScale: 0.75,
            allowRemoteFeedback: true,
            minEffectiveStrength: 0.05);

        public static readonly RemoteFeedbackPolicy LocalOnly = new RemoteFeedbackPolicy(
            remoteStrengthScale: 0.0,
            environmentStrengthScale: 0.75,
            allowRemoteFeedback: false,
            minEffectiveStrength: 0.05);

        public RemoteFeedbackPolicy(
            double remoteStrengthScale,
            double environmentStrengthScale,
            bool allowRemoteFeedback,
            double minEffectiveStrength = 0.0)
        {
            RemoteStrengthScale = Clamp01(remoteStrengthScale);
            EnvironmentStrengthScale = Clamp01(environmentStrengthScale);
            AllowRemoteFeedback = allowRemoteFeedback;
            MinEffectiveStrength = minEffectiveStrength < 0.0 ? 0.0 : minEffectiveStrength;
        }

        public double RemoteStrengthScale { get; }
        public double EnvironmentStrengthScale { get; }
        public bool AllowRemoteFeedback { get; }
        public double MinEffectiveStrength { get; }

        public bool TryScaleStrength(
            ReplicatedFeedbackAudience audience,
            double rawStrength,
            out double scaledStrength)
        {
            scaledStrength = 0.0;
            if (double.IsNaN(rawStrength) || double.IsInfinity(rawStrength) || rawStrength <= 0.0)
            {
                return false;
            }

            if (audience == ReplicatedFeedbackAudience.RemotePeer && !AllowRemoteFeedback)
            {
                return false;
            }

            double scale = audience switch
            {
                ReplicatedFeedbackAudience.LocalActor => 1.0,
                ReplicatedFeedbackAudience.RemotePeer => RemoteStrengthScale,
                ReplicatedFeedbackAudience.WorldEnvironment => EnvironmentStrengthScale,
                _ => 0.0
            };

            double candidate = rawStrength * scale;
            if (candidate <= 0.0 || candidate < MinEffectiveStrength)
            {
                return false;
            }

            scaledStrength = candidate;
            return true;
        }

        private static double Clamp01(double value) =>
            double.IsNaN(value) ? 0.0 : (value < 0.0 ? 0.0 : (value > 1.0 ? 1.0 : value));
    }

    /// <summary>
    /// Epoch- and entity-scoped bridge between replicated multiplayer events and
    /// <see cref="FeedbackCoordinator"/>. Deduplicates retried/reordered network events
    /// and attenuates non-local peer impacts according to <see cref="RemoteFeedbackPolicy"/>.
    /// </summary>
    public sealed class ReplicatedFeedbackGate
    {
        private readonly FeedbackCoordinator _coordinator;
        private readonly SlidingWindowEventLedger _events = new SlidingWindowEventLedger();
        private readonly RemoteFeedbackPolicy _policy;
        private uint _epoch;

        public ReplicatedFeedbackGate(
            int capacity = 64,
            RemoteFeedbackPolicy? policy = null)
        {
            _coordinator = new FeedbackCoordinator(capacity);
            _policy = policy ?? RemoteFeedbackPolicy.Default;
        }

        public uint StateEpoch => _epoch;
        public int ActiveEntries => _coordinator.Count;

        public static FeedbackKey CreateKey(NetworkEntityKey sourceEntity, uint eventId, uint pulseIndex = 0u)
        {
            if (!sourceEntity.IsValid || eventId == 0u)
            {
                return default;
            }

            ulong scopeId = sourceEntity.EntityId.Value ^ ((ulong)sourceEntity.Generation << 40);
            return new FeedbackKey(eventId, pulseIndex, scopeId);
        }

        public bool TryAccept(
            uint epoch,
            uint eventId,
            NetworkEntityKey sourceEntity,
            ReplicatedFeedbackAudience audience,
            double rawStrength,
            double nowSeconds,
            double retentionSeconds,
            out double effectiveStrength,
            out FeedbackHandle handle)
        {
            effectiveStrength = 0.0;
            handle = default;

            if (epoch == 0u || eventId == 0u || !sourceEntity.IsValid || retentionSeconds <= 0.0)
            {
                return false;
            }

            if (epoch != _epoch)
            {
                if (_epoch != 0u && !MessageSequenceGate.IsNewer(epoch, _epoch))
                {
                    return false;
                }

                ResetForEpoch(epoch);
            }

            if (!_events.CanAccept(eventId, out _))
            {
                return false;
            }

            if (!_policy.TryScaleStrength(audience, rawStrength, out double scaled))
            {
                _events.TryAccept(eventId, out _);
                return false;
            }

            FeedbackKey key = CreateKey(sourceEntity, eventId);
            FeedbackEvaluation evaluation = _coordinator.Evaluate(key, scaled, nowSeconds);
            if (!evaluation.CanPlay)
            {
                _events.TryAccept(eventId, out _);
                return false;
            }

            FeedbackCommitResult commit = _coordinator.Commit(evaluation, nowSeconds + retentionSeconds, out handle);
            if (commit != FeedbackCommitResult.Committed)
            {
                return false;
            }

            _events.TryAccept(eventId, out _);
            effectiveStrength = scaled;
            return true;
        }

        public void Reset() => ResetForEpoch(0u);

        private void ResetForEpoch(uint epoch)
        {
            _epoch = epoch;
            _events.Reset();
            _coordinator.Reset();
        }
    }
}
#endif
