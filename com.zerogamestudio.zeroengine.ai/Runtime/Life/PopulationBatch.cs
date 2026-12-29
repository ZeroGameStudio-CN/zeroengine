using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>Immutable after publication. Only the currently issued object can confirm the batch.</summary>
    public sealed class PopulationBatch
    {
        private readonly PopulationEvent[] _events;
        public long Day { get; }
        public long First => _events[0].Number;
        public long Through => _events[_events.Length - 1].Number;
        public int Count => _events.Length;
        public PopulationEvent At(int index) => _events[index];
        internal PopulationBatch(long day, PopulationEvent[] events) { Day = day; _events = events; }
        internal PopulationEvent[] Copy() => (PopulationEvent[])_events.Clone();
    }

    public sealed partial class PopulationDirector
    {
        private List<PopulationEvent> _collecting;
        public PopulationBatch Pending { get; private set; }
        public bool RequiresConfirmation => _collecting != null;
        private long _delivered;

        /// <summary>Opt in before the first advance. A slow consumer stops time at a whole-day boundary.
        /// The diagnostic ring remains bounded. A batch is never truncated to fit that ring.</summary>
        public void RequireDelivery()
        {
            if (Day != 0 || _through != 0) throw new InvalidOperationException("Attach the consumer at creation.");
            _collecting ??= new List<PopulationEvent>();
        }

        public bool Acknowledge(PopulationBatch issued)
        {
            if (issued == null || !ReferenceEquals(issued, Pending)) return false;
            _delivered = issued.Through;
            Pending = null;
            return true;
        }

        private void PublishDay()
        {
            if (_collecting == null || _collecting.Count == 0) return;
            Pending = new PopulationBatch(Day, _collecting.ToArray());
            _collecting.Clear();
        }

        private void RestoreDelivery(PopulationSnapshot save)
        {
            var events = save.Undelivered;
            if (!save.DeliveryRequired)
            {
                if (save.Delivered != 0 || events != null && events.Length > 0)
                    throw new ArgumentException("Unexpected population delivery.");
                return;
            }
            if (save.Delivered < 0 || save.Delivered > _through || events == null ||
                _through - save.Delivered != events.Length || events.Length > 16L * _count + 16)
                throw new ArgumentException("Invalid population delivery range.");
            _collecting = new List<PopulationEvent>();
            _delivered = save.Delivered;
            if (events.Length == 0) return;
            for (int i = 0; i < events.Length; ++i)
            {
                var e = events[i];
                if (e.Day != Day || Day == 0 || e.Number != _delivered + 1 + i ||
                    !_index.ContainsKey(e.Person) || !_districts.ContainsKey(e.District) ||
                    (uint)e.Kind > (uint)PopulationEventType.CaregiverChanged ||
                    e.Other != 0 && !_index.ContainsKey(e.Other) ||
                    e.Destination != 0 && !_districts.ContainsKey(e.Destination) ||
                    TryEvent(e.Number, out var retained) && !e.Equals(retained))
                    throw new ArgumentException("Invalid population delivery.");
            }
            Pending = new PopulationBatch(Day,(PopulationEvent[])events.Clone());
        }
    }
}
