using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>One serializable, bounded contact stream for one stable pair, on a fixed logic clock.</summary>
    [Serializable]
    public struct ContactSnapshot
    {
        public long Now;
        public long Sequence;
        public long LastTouch;
        public bool Touching;
        public bool Reported;
    }

    public sealed class ContactEpisode
    {
        private readonly int _separationTicks;
        private readonly int _afterTicks;
        private ContactSnapshot _state;
        public ContactSnapshot Capture() => _state;

        public ContactEpisode(int separationTicks, int afterTicks, ContactSnapshot saved = default)
        {
            if (separationTicks <= 0 || afterTicks < separationTicks)
                throw new ArgumentException("Invalid contact windows.");
            if (saved.Now < 0 || saved.Sequence < 0 || saved.LastTouch < 0 || saved.LastTouch > saved.Now
                || (saved.Sequence == 0 && (saved.Touching || saved.Reported || saved.LastTouch != 0)))
                throw new ArgumentException("Invalid contact history.", nameof(saved));
            _separationTicks = separationTicks;
            _afterTicks = afterTicks;
            _state = saved;
        }

        /// <summary>Returns true once per new episode. A brief gap does not start another one.</summary>
        public bool Observe(long now, bool contact)
        {
            if (now < _state.Now) throw new ArgumentOutOfRangeException(nameof(now));
            bool started = contact && (_state.Sequence == 0 ||
                (!_state.Touching && now - _state.LastTouch >= _separationTicks));
            if (started)
            {
                _state.Sequence = checked(_state.Sequence + 1);
                _state.Reported = false;
            }
            _state.Now = now;
            _state.Touching = contact;
            if (contact) _state.LastTouch = now;
            return started;
        }

        /// <summary>Use only for confirmed damage of the associated cargo. Store the acknowledgement
        /// with the business receipt. A projection or proximity event is never proof of a loss.</summary>
        public bool CanAttribute(long sequence, long now) =>
            sequence > 0 && sequence == _state.Sequence && !_state.Reported &&
            now >= _state.Now && now - _state.LastTouch <= _afterTicks;

        public bool Acknowledge(long sequence, long now)
        {
            if (!CanAttribute(sequence, now)) return false;
            _state.Now = now;
            _state.Reported = true;
            return true;
        }
    }
}
