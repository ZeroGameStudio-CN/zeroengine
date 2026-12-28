using System;

namespace ZeroEngine.World
{
    /// <summary>
    /// Single-vehicle two-stop transit. A request on the far side calls an empty vehicle.
    /// A passenger trip includes boarding and alighting. The host owns route, clearance and input.
    /// </summary>
    public sealed class WorldShuttle
    {
        public enum Phase { Berthed, Boarding, AwaitingClearance, Travelling, Alighting }

        private readonly float _boarding;
        private readonly float _duration;
        private float _elapsed;
        public Phase State { get; private set; }
        public bool AtSecondStop { get; private set; }
        public bool Carrying { get; private set; }
        public int Arrivals { get; private set; }
        public int Trips { get; private set; }
        public float Progress => State == Phase.Travelling ? _elapsed / _duration : 0;
        public float RoutePosition => AtSecondStop ? 1 - Progress : Progress;
        public float BoardingAmount => !Carrying ? 0f : State == Phase.Boarding ? _elapsed / _boarding
            : State == Phase.Alighting ? 1f - _elapsed / _boarding : 1f;

        public WorldShuttle(float boardingSeconds, float travelSeconds, bool startAtSecondStop = false)
        {
            if (!float.IsFinite(boardingSeconds) || boardingSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(boardingSeconds));
            if (!float.IsFinite(travelSeconds) || travelSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(travelSeconds));
            _boarding = boardingSeconds;
            _duration = travelSeconds;
            AtSecondStop = startAtSecondStop;
        }

        public bool Request(bool secondStop)
        {
            if (State != Phase.Berthed) return false;
            Carrying = secondStop == AtSecondStop;
            State = Carrying ? Phase.Boarding : Phase.AwaitingClearance;
            _elapsed = 0;
            return true;
        }

        public void Advance(float seconds, bool clearToDepart)
        {
            if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
            while (State != Phase.Berthed)
            {
                if (State == Phase.AwaitingClearance)
                {
                    if (!clearToDepart) return;
                    State = Phase.Travelling;
                }

                float duration = State == Phase.Travelling ? _duration : _boarding;
                float left = duration - _elapsed;
                if (seconds < left)
                {
                    _elapsed = Math.Min(duration, _elapsed + seconds);
                    return;
                }
                seconds -= left;
                _elapsed = 0;
                if (State == Phase.Boarding)
                {
                    State = Phase.AwaitingClearance;
                }
                else if (State == Phase.Travelling)
                {
                    AtSecondStop = !AtSecondStop;
                    Arrivals++;
                    State = Carrying ? Phase.Alighting : Phase.Berthed;
                }
                else
                {
                    Trips++;
                    State = Phase.Berthed;
                    Carrying = false;
                }
            }
        }
    }
}
