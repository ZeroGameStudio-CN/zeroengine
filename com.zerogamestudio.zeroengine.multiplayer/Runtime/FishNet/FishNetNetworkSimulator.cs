#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using FishNet.Managing.Transporting;
using UnityEngine;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>Applies repeatable developer network conditions to a FishNet latency simulator.</summary>
    public sealed class FishNetNetworkSimulator
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public const bool IsSupported = true;

        private readonly Func<float> _realtime;
        private int _rttMilliseconds;
        private int _jitterMilliseconds;
        private float _packetLossPercent;
        private float _outOfOrderPercent;
        private bool _configured;
        private float _blackoutUntil;
        private float _nextUpdateAt;
#else
        public const bool IsSupported = false;
#endif

        public FishNetNetworkSimulator(Func<float> realtime = null)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            _realtime = realtime ?? (() => Time.realtimeSinceStartup);
#endif
        }

        public float OutOfOrderPercent
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return _outOfOrderPercent;
#else
                return 0f;
#endif
            }
        }

        public bool TryConfigure(LatencySimulator simulator, int rttMilliseconds, int jitterMilliseconds,
            float packetLossPercent, float outOfOrderPercent, out string error)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            error = ValidateConfiguration(rttMilliseconds, jitterMilliseconds, packetLossPercent, outOfOrderPercent);
            if (error.Length != 0) return false;

            _rttMilliseconds = rttMilliseconds;
            _jitterMilliseconds = jitterMilliseconds;
            _packetLossPercent = packetLossPercent;
            _outOfOrderPercent = outOfOrderPercent;
            _blackoutUntil = 0f;
            _configured = true;
            Apply(simulator);
            return true;
#else
            error = "Network simulation is unavailable in this build.";
            return false;
#endif
        }

        public bool TryInjectBlackout(LatencySimulator simulator, float seconds, out string error)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (!(seconds >= 0.1f && seconds <= 30f))
            {
                error = "Blackout duration must be between 0.1 and 30 seconds.";
                return false;
            }

            _configured = true;
            float now = _realtime();
            _blackoutUntil = Mathf.Max(_blackoutUntil, now + seconds);
            ApplySample(simulator, now);
            error = string.Empty;
            return true;
#else
            error = "Network simulation is unavailable in this build.";
            return false;
#endif
        }

        public void Tick(LatencySimulator simulator)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            float now = _realtime();
            if (now < _nextUpdateAt) return;
            _nextUpdateAt = now + 0.25f;
            ApplySample(simulator, now);
#endif
        }

        public void Apply(LatencySimulator simulator)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            ApplySample(simulator, _realtime());
#endif
        }

        public string Describe()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_configured)
            {
                float blackoutRemaining = Mathf.Max(0f, _blackoutUntil - _realtime());
                return FormattableString.Invariant(
                    $"NetSim=RTT{_rttMilliseconds}ms/Jitter{_jitterMilliseconds}ms/Loss{_packetLossPercent:F1}%/Reorder{_outOfOrderPercent:F1}%/Blackout{blackoutRemaining:F1}s");
            }
#endif
            return "NetSim=unchanged";
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private void ApplySample(LatencySimulator simulator, float now)
        {
            if (!_configured || simulator == null) return;

            float jitter = _jitterMilliseconds <= 0
                ? 0f
                : Mathf.Sin(now * Mathf.PI) * _jitterMilliseconds * 0.5f;
            long latency = Math.Max(0L, (long)Math.Round((_rttMilliseconds + jitter) * 0.5f));
            double loss = now < _blackoutUntil ? 1d : _packetLossPercent / 100d;
            double outOfOrder = _outOfOrderPercent / 100d;
            simulator.SetLatency(latency);
            simulator.SetPacketLoss(loss);
            simulator.SetOutOfOrder(outOfOrder);
            simulator.SetEnabled(latency > 0L || loss > 0d || outOfOrder > 0d);
        }

        private static string ValidateConfiguration(int rtt, int jitter, float loss, float outOfOrder)
        {
            if (rtt < 0 || rtt > 2000) return "RTT must be between 0 and 2000 milliseconds.";
            if (jitter < 0 || jitter > 1000) return "Jitter must be between 0 and 1000 milliseconds.";
            if (!(loss >= 0f && loss <= 30f)) return "Packet loss must be between 0 and 30 percent.";
            if (!(outOfOrder >= 0f && outOfOrder <= 30f))
                return "Out-of-order chance must be between 0 and 30 percent.";
            return string.Empty;
        }
#endif
    }
}
#endif
