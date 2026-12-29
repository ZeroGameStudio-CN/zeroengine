using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>An eligible witness, with comparable approach time and relevant skill supplied by the host.</summary>
    public readonly struct ReactionBid
    {
        public readonly ReactionIntent Intent;
        public readonly int TravelTicks, Skill;
        public ReactionBid(in ReactionIntent intent, int travelTicks, int skill)
        {
            if (!intent.RequestsAuthority || travelTicks < 0 || (uint)skill > 100)
                throw new ArgumentException("A reachable, qualified proposal is required.");
            Intent = intent;
            TravelTicks = travelTicks;
            Skill = skill;
        }

        internal bool BetterThan(in ReactionBid other) =>
            TravelTicks != other.TravelTicks ? TravelTicks < other.TravelTicks :
            Skill != other.Skill ? Skill > other.Skill : Intent.Witness < other.Intent.Witness;
    }

    public enum SelectionStatus { Proposed, Pending, Fulfilled, NoCandidate, Full, InvalidIncident }

    /// <summary>One proposal for one service slot. A pending proposal is NOT an approved action.</summary>
    public readonly struct ResponseAssignment
    {
        public readonly long Sequence;
        public readonly ReactionIntent Intent;
        public readonly int Slot;

        internal readonly IncidentAssignments Owner;
        internal ResponseAssignment(IncidentAssignments owner, long sequence, in ReactionIntent intent, int slot)
        {
            Owner = owner;
            Sequence = sequence;
            Intent = intent;
            Slot = slot;
        }
    }

    /// <summary>Optional bounded coordination for scarce roles. Only the service owner may accept,
    /// decline or complete a request. Do not count approval as completion. Retain completed slots
    /// until all consumers acknowledge the incident frontier. This is not an authority or event bus.</summary>
    public sealed partial class IncidentAssignments
    {
        private struct Entry
        {
            internal ResponseAssignment Assignment;
            internal bool Completed;
        }

        private readonly Entry[] _entries;
        private readonly IncidentInbox _inbox;
        private long _sequence, _time;

        public IncidentAssignments(IncidentInbox inbox, int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
            _entries = new Entry[capacity];
        }

        /// <summary>Call once per configured slot at an action boundary. A rescuer is selected per
        /// identified patient. Unrecognised casualties can have a shared search slot with patient zero.</summary>
        public SelectionStatus Select(long now, long incident, WitnessAction action, long patient, int slot,
            IReadOnlyList<ReactionBid> offers, out ResponseAssignment assignment)
        {
            if (now < _time || now < _inbox.Time || patient < 0 || slot < 0 || incident <= 0 ||
                action != WitnessAction.Rescue && patient != 0 ||
                action != WitnessAction.Rescue && action != WitnessAction.Report && action != WitnessAction.Intervene)
                throw new ArgumentException("Invalid selection.");
            if (offers == null) throw new ArgumentNullException(nameof(offers));
            _time = now;
            assignment = default;
            WorldIncident item = null;
            for (int i = 0; i < _inbox.Count; i++)
                if (_inbox[i].Id == incident) { item = _inbox[i]; break; }
            if (item == null || item.Phase == IncidentPhase.Withdrawn || item.ExpiresAt <= now ||
                item.Closed && action != WitnessAction.Rescue)
                return SelectionStatus.InvalidIncident;

            int available = -1;
            for (int i = 0; i < _entries.Length; ++i)
            {
                ref var entry = ref _entries[i];
                var old = entry.Assignment;
                if (old.Sequence == 0 || entry.Completed && old.Intent.Incident <= _inbox.RetiredThrough)
                {
                    available = i;
                    continue;
                }
                if (old.Intent.Incident != incident || old.Intent.Action != action || old.Intent.Patient != patient ||
                    old.Slot != slot) continue;
                assignment = old;
                return entry.Completed ? SelectionStatus.Fulfilled : SelectionStatus.Pending;
            }
            if (available < 0) return SelectionStatus.Full;
            ReactionBid candidate = default;
            for (int i = 0; i < offers.Count; ++i)
            {
                var bid = offers[i];
                var offer = bid.Intent;
                if (offer.Session != _inbox.Session || offer.Incident != incident || offer.Revision != item.Revision ||
                    offer.Action != action || offer.Patient != patient || offer.Witness <= 0 || offer.Since > now ||
                    offer.NextReview <= now || item.Involves(offer.Witness) || Assigned(offer.Witness)) continue;
                if (candidate.Intent.Witness == 0 || bid.BetterThan(candidate)) candidate = bid;
            }
            if (candidate.Intent.Witness == 0) return SelectionStatus.NoCandidate;
            _sequence = checked(_sequence + 1);
            assignment = new ResponseAssignment(this, _sequence, candidate.Intent, slot);
            _entries[available] = new Entry { Assignment = assignment };
            return SelectionStatus.Proposed;
        }

        private bool Assigned(long person)
        {
            for (int i = 0; i < _entries.Length; ++i)
                if (!_entries[i].Completed && _entries[i].Assignment.Intent.Witness == person) return true;
            for (int i = 0; i < _inbox.Count; ++i)
                if (!_inbox[i].Closed && _inbox[i].ExpiresAt > _time && _inbox[i].Involves(person)) return true;
            return false;
        }

        /// <summary>Only call after confirmation from the service owner, including cancellation.
        /// A refused candidate must lose eligibility in the next input, or they may be nominated again.</summary>
        public bool Resolve(in ResponseAssignment request, bool fulfilled)
        {
            if (!ReferenceEquals(request.Owner, this) || request.Sequence <= 0 || request.Intent.Session != _inbox.Session)
                return false;
            for (int i = 0; i < _entries.Length; ++i)
            {
                ref var entry = ref _entries[i];
                var item = entry.Assignment;
                if (item.Sequence != request.Sequence || item.Slot != request.Slot ||
                    item.Intent.Witness != request.Intent.Witness || item.Intent.Sequence != request.Intent.Sequence ||
                    item.Intent.Incident != request.Intent.Incident || item.Intent.Patient != request.Intent.Patient ||
                    item.Intent.Action != request.Intent.Action || entry.Completed) continue;
                if (fulfilled) entry.Completed = true;
                else entry = default;
                return true;
            }
            return false;
        }
    }
}
