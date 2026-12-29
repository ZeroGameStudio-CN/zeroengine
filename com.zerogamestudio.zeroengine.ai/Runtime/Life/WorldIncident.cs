using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    [Flags]
    public enum IncidentTraits
    {
        None = 0, Exhibition = 1, Violence = 2, Offence = 4, Hazard = 8, Pursuit = 16, Evacuate = 32
    }

    public enum IncidentPhase { Began, Changed, Ended, Withdrawn }
    public enum IncidentInjury { None, Wounded, Dead }

    public readonly struct IncidentPoint
    {
        public readonly float X, Y, Z;
        public IncidentPoint(float x, float y, float z)
        {
            if (!Finite(x) || !Finite(y) || !Finite(z)) throw new ArgumentOutOfRangeException(nameof(x));
            X = x;
            Y = y;
            Z = z;
        }

        internal static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);

        internal double SquareDistance(in IncidentPoint b)
        {
            double x = (double)X - b.X, y = (double)Y - b.Y, z = (double)Z - b.Z;
            return x * x + y * y + z * z;
        }
    }

    /// <summary>Only directly involved people. A witness is never implicitly a participant.</summary>
    public readonly struct IncidentParticipant
    {
        public readonly long Id;
        public readonly int Faction;
        public readonly IncidentInjury Injury;
        public readonly bool Instigator;

        public IncidentParticipant(long id, int faction = 0, IncidentInjury injury = IncidentInjury.None, bool instigator = false)
        {
            if (id <= 0 || faction < 0 || (uint)injury > (uint)IncidentInjury.Dead)
                throw new ArgumentOutOfRangeException(nameof(id));
            Id = id;
            Faction = faction;
            Injury = injury;
            Instigator = instigator;
        }
    }

    /// <summary>Full snapshot for the isolated response model. Not a transport contract.
    /// The publisher keeps ownership of outcome, affiliation, region and expiry.</summary>
    public sealed class WorldIncident
    {
        private readonly IncidentParticipant[] _people;
        public long Session { get; }
        public long Id { get; }
        public long Revision { get; }
        public long OccurredAt { get; }
        public long ExpiresAt { get; }
        public int Region { get; }
        public int Kind { get; }
        public IncidentPhase Phase { get; }
        public IncidentTraits Traits { get; }
        public IncidentPoint Position { get; }
        public float Range { get; }
        public float SoundRange { get; }
        public int Threat { get; }
        public int Wounded { get; }
        public int Deaths { get; }
        public int ParticipantCount => _people.Length;
        public bool Closed => Phase == IncidentPhase.Ended || Phase == IncidentPhase.Withdrawn;

        public WorldIncident(long session, long id, long revision, long occurredAt, long expiresAt,
            int region, int kind, IncidentPhase phase, IncidentTraits traits, IncidentPoint position,
            float range, float soundRange, int threat, IReadOnlyList<IncidentParticipant> participants = null,
            int unnamedWounded = 0, int unnamedDeaths = 0)
        {
            const IncidentTraits supported = IncidentTraits.Exhibition | IncidentTraits.Violence |
                IncidentTraits.Offence | IncidentTraits.Hazard | IncidentTraits.Pursuit | IncidentTraits.Evacuate;
            if (session <= 0 || id <= 0 || revision <= 0 || occurredAt < 0 || expiresAt <= occurredAt ||
                region < 0 || kind <= 0 || (uint)phase > (uint)IncidentPhase.Withdrawn || (traits & ~supported) != 0 ||
                range <= 0 || soundRange < 0 || !IncidentPoint.Finite(range) || !IncidentPoint.Finite(soundRange) ||
                (uint)threat > 100 || unnamedWounded < 0 || unnamedDeaths < 0)
                throw new ArgumentException("Invalid incident facts.");
            Session = session;
            Id = id;
            Revision = revision;
            OccurredAt = occurredAt;
            ExpiresAt = expiresAt;
            Region = region;
            Kind = kind;
            Phase = phase;
            Traits = traits;
            Position = position;
            Range = range;
            SoundRange = soundRange;
            Threat = threat;
            int hurt = unnamedWounded, dead = unnamedDeaths;
            int count = participants?.Count ?? 0;
            _people = count == 0 ? Array.Empty<IncidentParticipant>() : new IncidentParticipant[count];
            for (int i = 0; i < count; ++i)
            {
                var person = participants[i];
                if (person.Id <= 0) throw new ArgumentException("Empty participant.", nameof(participants));
                _people[i] = person;
                if (person.Injury == IncidentInjury.Wounded) hurt = checked(hurt + 1);
                if (person.Injury == IncidentInjury.Dead) dead = checked(dead + 1);
            }
            // Canonical order prevents order-only updates and gives witnesses a stable tie break.
            Array.Sort(_people, (a, b) => a.Id.CompareTo(b.Id));
            for (int i = 1; i < count; ++i)
                if (_people[i - 1].Id == _people[i].Id) throw new ArgumentException("Duplicate participant.");
            Wounded = hurt;
            Deaths = dead;
        }

        public IncidentParticipant ParticipantAt(int index) => _people[index];

        public bool Involves(long id)
        {
            int low = 0, high = _people.Length - 1;
            while (low <= high)
            {
                int mid = low + (high - low) / 2;
                long at = _people[mid].Id;
                if (id == at) return true;
                if (id < at) high = mid - 1;
                else low = mid + 1;
            }
            return false;
        }

        internal bool SameAs(WorldIncident other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (Session != other.Session || Id != other.Id || Revision != other.Revision || OccurredAt != other.OccurredAt ||
                ExpiresAt != other.ExpiresAt || Region != other.Region || Kind != other.Kind || Phase != other.Phase ||
                Traits != other.Traits || Position.SquareDistance(other.Position) != 0 || Range != other.Range ||
                SoundRange != other.SoundRange || Threat != other.Threat || Wounded != other.Wounded ||
                Deaths != other.Deaths || ParticipantCount != other.ParticipantCount) return false;
            for (int i = 0; i < ParticipantCount; ++i)
            {
                var a = _people[i];
                var b = other._people[i];
                if (a.Id != b.Id || a.Faction != b.Faction || a.Injury != b.Injury || a.Instigator != b.Instigator)
                    return false;
            }
            return true;
        }
    }

    public enum IncidentReceipt { Accepted, Duplicate, Stale, Conflict, Closed, WrongSession, Future, Expired, Full }

    /// <summary>One bounded input view per session. No subscriptions, tick source or ownership of the world.
    /// Preserve closed facts until all consumers have processed them and the producer confirms a watermark.</summary>
    public sealed partial class IncidentInbox
    {
        private readonly WorldIncident[] _items;
        public long Session { get; }
        public long RetiredThrough { get; private set; }
        public int Count { get; private set; }
        public int Capacity => _items.Length;
        public long Time { get; private set; }
        public WorldIncident this[int i] => (uint)i < Count ? _items[i] : throw new ArgumentOutOfRangeException(nameof(i));

        public IncidentInbox(long session, int capacity)
        {
            if (session <= 0 || capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            Session = session;
            _items = new WorldIncident[capacity];
        }

        public IncidentReceipt Observe(WorldIncident next, long now)
        {
            if (next == null) throw new ArgumentNullException(nameof(next));
            if (now < Time) throw new ArgumentOutOfRangeException(nameof(now));
            if (next.Session != Session) return IncidentReceipt.WrongSession;
            if (next.OccurredAt > now) return IncidentReceipt.Future;
            if (next.Id <= RetiredThrough) return IncidentReceipt.Stale;
            int slot = Count;
            for (int i = 0; i < Count; ++i)
            {
                var current = _items[i];
                if (current.Id != next.Id) continue;
                if (current.Revision == next.Revision)
                    return current.SameAs(next) ? IncidentReceipt.Duplicate : IncidentReceipt.Conflict;
                if (next.Revision < current.Revision || next.OccurredAt < current.OccurredAt) return IncidentReceipt.Stale;
                if (current.Closed) return IncidentReceipt.Closed;
                if (current.Kind != next.Kind || next.Phase == IncidentPhase.Began) return IncidentReceipt.Conflict;
                slot = i;
                break;
            }
            if (next.ExpiresAt <= now && !next.Closed) return IncidentReceipt.Expired;
            if (slot == Capacity) return IncidentReceipt.Full;
            _items[slot] = next;
            if (slot == Count) Count++;
            Time = now;
            return IncidentReceipt.Accepted;
        }

        /// <summary>The owner certifies that every ID through last is retired. Never evict a still-live incident.</summary>
        public bool TryRetireThrough(long last, long now)
        {
            if (last < RetiredThrough || now < Time) return false;
            for (int i = 0; i < Count; ++i)
            {
                var item = _items[i];
                if (item.Id <= last && !item.Closed && item.ExpiresAt > now) return false;
            }
            int write = 0;
            for (int i = 0; i < Count; ++i)
                if (_items[i].Id > last) _items[write++] = _items[i];
            Array.Clear(_items, write, Count - write);
            Count = write;
            RetiredThrough = last;
            Time = now;
            return true;
        }
    }
}
