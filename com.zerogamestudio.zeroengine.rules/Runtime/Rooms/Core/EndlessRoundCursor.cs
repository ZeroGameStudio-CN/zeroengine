using System;
using System.Globalization;

namespace ZeroEngine.Rooms
{
    // Saved with the finite round's frozen choices. The same physical room can have
    // a different player depth after a content conversion.
    [Serializable]
    public sealed class EndlessRoundCursor
    {
        public const int CurrentVersion = 1;
        public const string FlowKey = "endless-shared-route";
        public const string FlowRevision = "2";

        public int Version;
        public uint OriginalSeed;
        public string ContinuationId;
        public int Depth;
        public int EarnedRounds;
        public int Generation;
        public int LocalStep;
        public int DeliveredRounds;
        public bool CreditOnLegacyExit;

        public static EndlessRoundCursor Fresh(uint seed, string runId) =>
            new EndlessRoundCursor { Version = CurrentVersion, OriginalSeed = seed, ContinuationId = runId };

        public EndlessRoundCursor Copy() => (EndlessRoundCursor)MemberwiseClone();

        public bool Matches(EndlessRoundCursor other) => other != null &&
            Version == other.Version && OriginalSeed == other.OriginalSeed && ContinuationId == other.ContinuationId &&
            Depth == other.Depth && EarnedRounds == other.EarnedRounds && Generation == other.Generation &&
            LocalStep == other.LocalStep && DeliveredRounds == other.DeliveredRounds && CreditOnLegacyExit == other.CreditOnLegacyExit;

        public static uint SeedFor(uint originalSeed, GenerationProfileId source, int generation)
        {
            if (generation < 0) throw new ArgumentOutOfRangeException(nameof(generation));
            if (generation == 0) return originalSeed;
            var random = RoomPlanRandom.For(originalSeed, "endless-round-v1",
                source.Value + "/" + generation.ToString(CultureInfo.InvariantCulture));
            return (uint)random.Below(1UL << 32);
        }

        public bool IsValid(int length, int committedStep)
        {
            return Version == CurrentVersion && !string.IsNullOrWhiteSpace(ContinuationId) &&
                   Depth >= 0 && EarnedRounds >= 0 && Generation >= 0 && length > 0 &&
                   LocalStep == committedStep && LocalStep >= 0 && LocalStep <= length &&
                   (Depth != 0 || (LocalStep == 0 && Generation == 0 && EarnedRounds == 0)) &&
                   DeliveredRounds >= 0 && DeliveredRounds <= EarnedRounds &&
                   EarnedRounds - DeliveredRounds <= 2 &&
                   (!CreditOnLegacyExit || ((LocalStep == 1 || LocalStep == length) && Generation > EarnedRounds));
        }

        public EndlessRoundCursor Advance(int length)
        {
            if (!IsValid(length, LocalStep) || DeliveredRounds != EarnedRounds)
                throw new InvalidOperationException("Cannot advance an invalid or unacknowledged Endless checkpoint.");
            var next = Copy();
            next.Depth = checked(Depth + 1);
            next.LocalStep = LocalStep + 1;
            if (CreditOnLegacyExit)
            {
                next.EarnedRounds = checked(next.EarnedRounds + 1);
                next.CreditOnLegacyExit = false;
            }
            if (LocalStep == length)
            {
                next.LocalStep = 1;
                next.Generation = checked(Generation + 1);
                next.EarnedRounds = checked(next.EarnedRounds + 1);
            }
            return next;
        }

        public static int MapLocalStep(int oldStep, int oldLength, int newLength)
        {
            if (oldStep < 1 || oldStep > oldLength || newLength < 1)
                throw new ArgumentOutOfRangeException(nameof(oldStep));
            if (oldLength == 1) return newLength;
            return checked(1 + (int)((long)(oldStep - 1) * (newLength - 1) / (oldLength - 1)));
        }

        public static EndlessRoundCursor FromLegacy(uint seed, string continuationId, int depth,
            int physicalStep, int oldLength, int oldCycleCount, bool atOldBoundary, int newLength)
        {
            if (depth <= 0 || physicalStep <= 0 || oldLength < 1 || oldCycleCount < -1)
                throw new ArgumentException("Incomplete legacy Endless progress.");
            int generation = (physicalStep - 1) / oldLength;
            int oldLocal = 1 + (physicalStep - 1) % oldLength;
            int recorded = checked(oldCycleCount + 1);
            bool atBoundary = atOldBoundary && oldLocal == 1 && generation > 0;
            int floor = atBoundary ? generation - 1 : generation;
            int earned = Math.Max(recorded, floor);
            bool pending = atBoundary && earned < generation;
            var cursor = Fresh(seed, continuationId);
            cursor.Depth = depth;
            cursor.EarnedRounds = cursor.DeliveredRounds = earned;
            cursor.Generation = generation;
            cursor.LocalStep = MapLocalStep(oldLocal, oldLength, newLength);
            cursor.CreditOnLegacyExit = pending;
            if (!cursor.IsValid(newLength, cursor.LocalStep))
                throw new ArgumentException("Inconsistent legacy Endless boundary.");
            return cursor;
        }
    }
}
