using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>
    /// Optional wire form for serializers that lose double precision. Continuous state has a single
    /// authority, its 64-bit payload. The corresponding fields in Body must be zero. Keep the artifact
    /// in the same transaction as the real accounts, event source and external controller state.
    /// </summary>
    [Serializable]
    public sealed class PopulationArchive
    {
        public int Format;
        public PopulationSnapshot Body;
        public long[] Numbers;

        public static PopulationArchive Capture(PopulationDirector world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            var s = world.Capture();
            var result = new PopulationArchive { Format = s.Format, Body = s, Numbers = new long[Length(s)] };
            result.Transform(s, true);
            return result;
        }

        public PopulationDirector Restore(long session)
        {
            var b = Body;
            if ((Format != 1 && Format != 2) || b == null || b.Session != session || b.Format != Format || Numbers == null ||
                b.People == null || b.Census == null || b.Social?.Bonds == null ||
                b.People.Length > 1000000 || b.Census.Length > 256 || b.Social.Bonds.Length > 1000000 ||
                Numbers.Length != Length(b))
                throw new ArgumentException("Invalid population archive.");
            // Restore into isolated arrays, even when validation eventually rejects the input.
            var s = b.CopyForReading();
            Array.Sort(s.People, (a, other) => a.Id.CompareTo(other.Id));
            Array.Sort(s.Census, (a, other) => a.Id.CompareTo(other.Id));
            Array.Sort(s.Social.Bonds, (a, other) =>
                a.Owner != other.Owner ? a.Owner.CompareTo(other.Owner) : a.Other.CompareTo(other.Other));
            Transform(s, false);
            return PopulationDirector.Restore(session, s);
        }

        public PopulationDirector RestoreCommunity(long session, string world, string catalogEdition)
        {
            if (Format != 2 || Body?.Community?.World != world || Body?.Community?.Rules?.Edition != catalogEdition)
                throw new ArgumentException("Expected a matching identity archive.");
            return Restore(session);
        }

        /// <summary>Validate against the host's trusted initial cast, including protected values not
        /// available from a self-described archive. Use an isolated candidate until accounts also match.</summary>
        public PopulationDirector RestoreChecked(long session, string world, long seed, CivicRules policy,
            System.Collections.Generic.IReadOnlyList<LifeRecord> opening)
        {
            if (policy==null || opening==null || Body==null || seed!=Body.Seed || opening.Count!=Body.InitialResidents)
                throw new ArgumentException("Incorrect world provenance.");
            var candidate=RestoreCommunity(session,world,policy.Edition);
            candidate.CheckOpening(policy,opening);
            return candidate;
        }

        private static int Length(PopulationSnapshot s) =>
            4 + 14 + 3 * s.People.Length + 4 * s.Census.Length + 8 * s.Social.Bonds.Length;

        private void Transform(PopulationSnapshot s, bool writing)
        {
            int index = 0;
            void Bind(long id)
            {
                if (writing) Numbers[index] = id;
                else if (Numbers[index] != id) throw new ArgumentException("Mismatched numerical record.");
                index++;
            }

            void Move(ref double number)
            {
                if (writing)
                {
                    Numbers[index] = BitConverter.DoubleToInt64Bits(number);
                    number = 0;
                }
                else
                {
                    if (number != 0) throw new ArgumentException("Duplicate numerical record.");
                    number = BitConverter.Int64BitsToDouble(Numbers[index]);
                    if (double.IsNaN(number) || double.IsInfinity(number)) throw new ArgumentException("Nonfinite value.");
                }
                index++;
            }

            Bind(s.Session);
            Bind(s.Day);
            Bind(s.Through);
            Bind(s.Social.Last.Number);
            ref var r = ref s.Rules;
            Move(ref r.BackgroundMortality);
            Move(ref r.ElderMortalityAt65);
            Move(ref r.DoublingYears);
            Move(ref r.IllnessPerYear);
            Move(ref r.RecoveryDays);
            Move(ref r.GrowthPerYear);
            Move(ref r.LeavingPerYear);
            Move(ref r.TargetOccupancy);
            Move(ref r.WorkingShare);
            Move(ref r.Margin);
            Move(ref r.SmoothingDays);
            Move(ref r.ResponseDays);
            Move(ref r.ScarcityStress);
            Move(ref r.FormationPerYear);
            for (int i = 0; i < s.People.Length; i++)
            {
                ref var p = ref s.People[i];
                Bind(p.Id);
                Move(ref p.Strain);
                Move(ref p.Unemployment);
            }
            for (int i = 0; i < s.Census.Length; i++)
            {
                ref var c = ref s.Census[i];
                Bind(c.Id);
                Move(ref c.SmoothedGap);
                Move(ref c.OfferCredit);
                Move(ref c.Strain);
            }
            for (int i = 0; i < s.Social.Bonds.Length; i++)
            {
                ref var b = ref s.Social.Bonds[i];
                Bind(b.Owner);
                Bind(b.Other);
                Move(ref b.Familiarity);
                Move(ref b.Warmth);
                Move(ref b.Trust);
                Move(ref b.Fear);
                Move(ref b.Grievance);
                Move(ref b.Suspicion);
            }
            if (index != Numbers.Length) throw new InvalidOperationException("Update archive layout.");
        }
    }
}
