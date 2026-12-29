using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    public enum SocialAct { Conversation, Cooperation, Help, KeptPromise, BrokenPromise, Fright, Reconcile, Rumour, Disagreement, Correction }
    public enum EvidenceSource { Experienced, Witnessed, Told }
    public enum SocialResult { Recorded, Replayed, Stale, Conflict, Invalid, AtCapacity }

    [Serializable]
    public struct SocialExchange
    {
        public long Number, Day, Owner, Other, Reference;
        public SocialAct Act;
        public EvidenceSource Source;
        public int Strength;

        public SocialExchange(long number, long day, long owner, long other, SocialAct act, int strength,
            EvidenceSource source = EvidenceSource.Experienced, long reference = 0)
        {
            Number = number;
            Day = day;
            Owner = owner;
            Other = other;
            Act = act;
            Strength = strength;
            Source = source;
            Reference = reference;
        }

        internal bool Valid =>
            Number > 0 && Number < long.MaxValue && Day >= 0 && Owner > 0 && Other > 0 && Owner != Other &&
            (uint)Act <= (uint)SocialAct.Correction && (uint)Source <= (uint)EvidenceSource.Told &&
            Strength > 0 && Strength <= 100 && (Act == SocialAct.Rumour) == (Source == EvidenceSource.Told) &&
            (Act == SocialAct.Correction ? Reference > 0 && Reference < Number : Reference == 0);
    }

    [Serializable]
    public struct SocialBond
    {
        public long Owner, Other, LastDay, LastNumber, RumourNumber, LastDirectHelp;
        public int Repetitions;
        public double Familiarity, Warmth, Trust, Fear, Grievance, Suspicion;
        public bool Friend, Significant;
        public SocialAct LastAct;

        public double Affinity => .40 * Warmth + .40 * Trust + .20 * Familiarity
            - .42 * Grievance - .32 * Fear;
        public bool Avoids => Fear >= .52 || Grievance >= .56;
        public bool HasReasonToCheck => Suspicion >= .08;

        internal bool Valid(long through, long latest) =>
            Owner > 0 && Other > 0 && Owner != Other && LastDay >= 0 && LastDay <= through &&
            LastNumber > 0 && LastNumber <= latest && LastDirectHelp>=0 && LastDirectHelp<=LastNumber &&
            (LastDirectHelp==0 || Significant && (LastDirectHelp<LastNumber || LastAct==SocialAct.Help)) &&
            RumourNumber >= 0 && RumourNumber <= LastNumber &&
            (uint)LastAct <= (uint)SocialAct.Correction && Repetitions > 0 && Repetitions <= 32 &&
            Familiarity >= 0 && Familiarity <= 1 && Warmth >= -1 && Warmth <= 1 &&
            Trust >= -1 && Trust <= 1 && Fear >= 0 && Fear <= 1 && Grievance >= 0 && Grievance <= 1 &&
            Suspicion >= 0 && Suspicion <= 1 && (RumourNumber > 0 || Suspicion == 0) &&
            (Friend ? Affinity >= .32 && !Avoids : Affinity < .58 || Avoids);
    }

    [Serializable]
    public sealed class SocialSnapshot
    {
        public int Format, Capacity;
        public long Time, RetiredWeak;
        public bool RetainEvidence;
        public SocialExchange Last;
        public SocialBond[] Bonds;
    }

    /// <summary>Each directed edge records only the owner's own evidence. A time query does not write
    /// a new memory. Employment rights, debts, custody and family links live with their actual owners.</summary>
    public sealed class SocialHistory
    {
        private readonly Dictionary<(long, long), SocialBond> _bonds;
        private SocialExchange _last;
        private SortedSet<(long Number, long Owner, long Other)> _weak;
        public long RetiredWeak { get; private set; }

        // The ordering key is the canonical receipt, not dictionary order. Existing consumers
        // keep their explicit backpressure policy until the new mode is selected.
        public void EnableEvidenceRetention()
        {
            if (_weak != null) return;
            _weak=new SortedSet<(long,long,long)>();
            foreach(var b in _bonds.Values) IndexWeak(b);
        }

        private void IndexWeak(in SocialBond b)
        {
            if(_weak!=null && !b.Friend && !b.Significant && b.RumourNumber==0 &&
                (b.LastAct==SocialAct.Conversation || b.LastAct==SocialAct.Cooperation) &&
                b.Fear<.15 && b.Grievance<.15 && b.Affinity<.45)
                _weak.Add((b.LastNumber,b.Owner,b.Other));
        }

        private bool MakeSpace(bool important)
        {
            if(_weak==null || _weak.Count==0)return false;
            var oldest=_weak.Min;
            var pair=(oldest.Owner,oldest.Other);
            if(!important && Time-_bonds[pair].LastDay<14)return false;
            _weak.Remove(oldest);
            _bonds.Remove(pair);
            RetiredWeak++;
            return true;
        }
        public int Capacity { get; }
        public int Count => _bonds.Count;
        public long LastNumber => _last.Number;
        public long Time { get; private set; }

        public SocialHistory(int capacity)
        {
            if (capacity < 1 || capacity > 1000000) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            _bonds = new Dictionary<(long, long), SocialBond>();
        }

        public void AdvanceTo(long day)
        {
            if (day < Time || day == long.MaxValue) throw new ArgumentOutOfRangeException(nameof(day));
            Time = day;
        }

        private static double Decay(long days, double halfLife) => Math.Exp(-.6931471805599453 * days / halfLife);
        private static double Add(double value, double force) =>
            force < 0 ? value + (1 + value) * force : value + (1 - value) * force;

        internal static SocialBond At(SocialBond bond, long now)
        {
            long dt = now - bond.LastDay;
            if (dt == 0) return bond;
            bond.Familiarity *= Decay(dt, 240);
            bond.Warmth *= Decay(dt, 90);
            bond.Trust *= Decay(dt, 360);
            bond.Fear *= Decay(dt, 9);
            bond.Grievance *= Decay(dt, 30);
            bond.Suspicion *= Decay(dt, 3);
            if (bond.Friend && (bond.Affinity < .32 || bond.Avoids)) bond.Friend = false;
            if (bond.Suspicion < .001) { bond.Suspicion = 0; bond.RumourNumber = 0; }
            return bond;
        }

        public SocialBond Read(long owner, long other)
        {
            if (owner <= 0 || other <= 0 || owner == other) throw new ArgumentException("Invalid directed pair.");
            return _bonds.TryGetValue((owner, other), out var bond)
                ? At(bond, Time) : new SocialBond { Owner = owner, Other = other };
        }

        public SocialResult Record(in SocialExchange fact)
        {
            if (!fact.Valid || fact.Day > Time) return SocialResult.Invalid;
            if (fact.Number == LastNumber) return _last.Equals(fact) ? SocialResult.Replayed : SocialResult.Conflict;
            if (fact.Number < LastNumber) return SocialResult.Stale;
            if (fact.Number != LastNumber + 1 || fact.Day != Time) return SocialResult.Invalid;
            var key = (fact.Owner, fact.Other);
            bool known = _bonds.TryGetValue(key, out var previous);
            bool important=fact.Source==EvidenceSource.Experienced &&
                (fact.Act==SocialAct.Help || fact.Act==SocialAct.Fright ||
                 fact.Act==SocialAct.KeptPromise || fact.Act==SocialAct.BrokenPromise);
            if (!known && fact.Act==SocialAct.Correction)return SocialResult.Conflict;
            if (!known && _bonds.Count >= Capacity && !MakeSpace(important)) return SocialResult.AtCapacity;
            var b = known ? At(previous, Time) : new SocialBond { Owner = fact.Owner, Other = fact.Other };
            if (fact.Act == SocialAct.Correction && fact.Reference != b.RumourNumber) return SocialResult.Conflict;
            int repeat = known && previous.LastDay == fact.Day ? Math.Min(32, previous.Repetitions + 1) : 1;
            double strength = fact.Strength * .01 * (fact.Source == EvidenceSource.Witnessed ? .6 : 1) / repeat;
            if (fact.Act == SocialAct.Conversation || fact.Act == SocialAct.Cooperation)
                strength *= repeat > 8 ? 0 : 1.0 / repeat;
            if (fact.Source == EvidenceSource.Told)
            {
                // Suspicion is an invitation to verify, never direct evidence of guilt or affiliation.
                b.Suspicion = .35 * strength;
                b.RumourNumber = fact.Number;
            }
            else if (fact.Act == SocialAct.Correction)
            {
                b.Suspicion = 0;
                b.RumourNumber = 0;
            }
            else
            {
                b.Familiarity = Add(b.Familiarity, .18 * strength);
                switch (fact.Act)
                {
                    case SocialAct.Conversation:
                        b.Warmth = Add(b.Warmth, .08 * strength);
                        break;
                    case SocialAct.Cooperation:
                        b.Trust = Add(b.Trust, .14 * strength);
                        b.Warmth = Add(b.Warmth, .09 * strength);
                        break;
                    case SocialAct.Help:
                        b.Warmth = Add(b.Warmth, .36 * strength);
                        b.Trust = Add(b.Trust, .26 * strength);
                        break;
                    case SocialAct.KeptPromise:
                        b.Trust = Add(b.Trust, .40 * strength);
                        b.Grievance *= 1 - .25 * strength;
                        break;
                    case SocialAct.Disagreement:
                        b.Warmth = Add(b.Warmth, -.18 * strength);
                        b.Grievance = Add(b.Grievance, .32 * strength);
                        break;
                    case SocialAct.BrokenPromise:
                        b.Trust = Add(b.Trust, -.54 * strength);
                        b.Grievance = Add(b.Grievance, .61 * strength);
                        break;
                    case SocialAct.Fright:
                        b.Fear = Add(b.Fear, .72 * strength);
                        b.Warmth = Add(b.Warmth, -.23 * strength);
                        break;
                    case SocialAct.Reconcile:
                        b.Grievance *= 1 - .58 * strength;
                        b.Fear *= 1 - .41 * strength;
                        b.Warmth = Add(b.Warmth, .16 * strength);
                        break;
                }
            }
            if(known)_weak?.Remove((previous.LastNumber,previous.Owner,previous.Other));
            if(important && _weak!=null)
            {
                b.Significant=true;
                if(fact.Act==SocialAct.Help)b.LastDirectHelp=fact.Number;
            }
            b.LastDay = Time;
            b.LastNumber = fact.Number;
            b.LastAct = fact.Act;
            b.Repetitions = repeat;
            b.Friend = !b.Avoids && b.Affinity >= (b.Friend ? .32 : .58);
            _bonds[key] = b;
            IndexWeak(b);
            _last = fact;
            return SocialResult.Recorded;
        }

        /// <summary>Discard only old, weak recollections. The owner is responsible for retaining any
        /// unresolved promises in an independent ledger. A trimmed edge cannot replay an old fact.</summary>
        public int Prune(long inactiveDays, double below)
        {
            if (inactiveDays < 1 || !(below >= 0 && below <= .2)) throw new ArgumentOutOfRangeException(nameof(below));
            var removed = new List<(long, long)>();
            foreach (var pair in _bonds)
            {
                if (Time - pair.Value.LastDay < inactiveDays) continue;
                var b = At(pair.Value, Time);
                if (!b.Friend && !b.Significant && b.RumourNumber == 0 && b.Familiarity + Math.Abs(b.Trust) +
                    Math.Abs(b.Warmth) + b.Grievance + b.Fear < below) removed.Add(pair.Key);
            }
            foreach (var id in removed)
            {
                var b=_bonds[id];
                _weak?.Remove((b.LastNumber,b.Owner,b.Other));
                _bonds.Remove(id);
            }
            return removed.Count;
        }

        public SocialSnapshot Capture()
        {
            var copy = new SocialBond[Count];
            _bonds.Values.CopyTo(copy, 0);
            Array.Sort(copy, (a, b) => a.Owner != b.Owner ? a.Owner.CompareTo(b.Owner) : a.Other.CompareTo(b.Other));
            return new SocialSnapshot { Format = 1, Capacity = Capacity, Time = Time, Last = _last, Bonds = copy,
                RetiredWeak=RetiredWeak, RetainEvidence=_weak!=null };
        }

        public static SocialHistory Restore(SocialSnapshot save)
        {
            if (save == null || save.Format != 1 || save.Time < 0 || save.Time == long.MaxValue ||
                save.RetiredWeak<0 || save.RetiredWeak>save.Last.Number || (!save.RetainEvidence && save.RetiredWeak!=0) ||
                save.Bonds == null || save.Bonds.Length > save.Capacity ||
                (save.Last.Number == 0 ? save.Bonds.Length != 0 || !save.Last.Equals(default(SocialExchange)) :
                    !save.Last.Valid || save.Last.Day > save.Time))
                throw new ArgumentException("Invalid relationship header.");
            var restored = new SocialHistory(save.Capacity) { _last = save.Last, Time = save.Time };
            var sequence = new HashSet<long>();
            foreach (var b in save.Bonds)
            {
                if (!b.Valid(save.Time, save.Last.Number) || !sequence.Add(b.LastNumber) ||
                    !restored._bonds.TryAdd((b.Owner, b.Other), b) ||
                    b.LastNumber == save.Last.Number && (b.Owner != save.Last.Owner || b.Other != save.Last.Other ||
                        b.LastDay != save.Last.Day || b.LastAct != save.Last.Act))
                    throw new ArgumentException("Invalid relationship record.");
            }
            if (save.RetainEvidence)restored.EnableEvidenceRetention();
            restored.RetiredWeak=save.RetiredWeak;
            return restored;
        }
    }
}
