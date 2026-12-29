using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>Game values in integer points per simulation tick. Positive means rising need.</summary>
    [Serializable]
    public struct NeedRates
    {
        public int Hunger, Thirst, Privacy, Hygiene, Fatigue, Company, Leisure;
    }

    /// <summary>One pending digestion reservoir. Intake drains at a bounded rate after its delay.</summary>
    [Serializable]
    public struct ResidentNeedState
    {
        public long Time, NextRelease;
        public int Hunger, Thirst, Privacy, Hygiene, Fatigue, Company, Leisure, Pending;
    }

    public sealed class ResidentNeeds
    {
        public const int Limit = 1000;
        private ResidentNeedState _value;
        public ResidentNeedState Capture() => _value;

        public ResidentNeeds(ResidentNeedState state = default)
        {
            if (state.Time < 0 || state.Time == long.MaxValue || state.NextRelease < 0 || (uint)state.Hunger > Limit ||
                (uint)state.Thirst > Limit || (uint)state.Privacy > Limit || (uint)state.Hygiene > Limit ||
                (uint)state.Fatigue > Limit || (uint)state.Company > Limit || (uint)state.Leisure > Limit ||
                (uint)state.Pending > Limit || (state.Pending == 0 ? state.NextRelease != 0 : state.NextRelease <= state.Time))
                throw new ArgumentException("Invalid needs snapshot.", nameof(state));
            _value = state;
        }

        /// <summary>Call at every action boundary. Rest can lower fatigue. Integral advancement is
        /// independent of rendering cadence. Pressure and pending intake only fall after real use.</summary>
        public void Advance(long time, in NeedRates rates)
        {
            if (time < _value.Time || time == long.MaxValue || rates.Privacy < 0)
                throw new ArgumentOutOfRangeException(nameof(time));
            long dt = time - _value.Time;
            if (dt == 0) return;
            _value.Hunger = Adjust(_value.Hunger, dt, rates.Hunger);
            _value.Thirst = Adjust(_value.Thirst, dt, rates.Thirst);
            _value.Hygiene = Adjust(_value.Hygiene, dt, rates.Hygiene);
            _value.Fatigue = Adjust(_value.Fatigue, dt, rates.Fatigue);
            _value.Company = Adjust(_value.Company, dt, rates.Company);
            _value.Leisure = Adjust(_value.Leisure, dt, rates.Leisure);
            _value.Privacy = Adjust(_value.Privacy, dt, rates.Privacy);
            if (_value.Pending > 0 && time >= _value.NextRelease)
            {
                int released = (int)Math.Min(_value.Pending, time - _value.NextRelease + 1);
                _value.Privacy = Math.Min(Limit, _value.Privacy + released);
                _value.Pending -= released;
                _value.NextRelease = _value.Pending == 0 ? 0 : checked(time + 1);
            }
            _value.Time = time;
        }

        /// <summary>Apply exactly the portion already consumed. The owning transaction deduplicates receipts.</summary>
        public void Consume(int food, int drink, int delayedPressure, int delay)
        {
            if ((uint)food > Limit || (uint)drink > Limit || (uint)delayedPressure > Limit ||
                delay < 1 || _value.Time >= long.MaxValue - delay)
                throw new ArgumentOutOfRangeException(nameof(delay));
            _value.Hunger = Math.Max(0, _value.Hunger - food);
            _value.Thirst = Math.Max(0, _value.Thirst - drink);
            if (delayedPressure == 0) return;
            if (_value.Pending == 0) _value.NextRelease = _value.Time + delay;
            _value.Pending = Math.Min(Limit, _value.Pending + delayedPressure);
        }

        public void Complete(RoutineNeed need, int relief)
        {
            if ((uint)relief > Limit) throw new ArgumentOutOfRangeException(nameof(relief));
            switch (need)
            {
                case RoutineNeed.Privacy: _value.Privacy = Math.Max(0, _value.Privacy - relief); break;
                case RoutineNeed.Hygiene: _value.Hygiene = Math.Max(0, _value.Hygiene - relief); break;
                case RoutineNeed.Rest: _value.Fatigue = Math.Max(0, _value.Fatigue - relief); break;
                case RoutineNeed.Company: _value.Company = Math.Max(0, _value.Company - relief); break;
                case RoutineNeed.Leisure: _value.Leisure = Math.Max(0, _value.Leisure - relief); break;
                default: throw new ArgumentException("Use a consumption or business receipt.", nameof(need));
            }
        }

        private static int Adjust(int current, long dt, int delta)
        {
            // Even a single point per tick will saturate in Limit ticks.
            long sum = current + Math.Min(dt, Limit) * delta;
            return (int)Math.Max(0, Math.Min(Limit, sum));
        }
    }
}
