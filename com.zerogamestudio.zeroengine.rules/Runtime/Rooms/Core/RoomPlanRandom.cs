using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    internal struct RoomPlanRandom
    {
        private ulong state;
        private readonly ulong increment;
        private RoomPlanRandom(ulong seed, ulong sequence)
        {
            state = 0;
            increment = unchecked((sequence << 1) | 1UL);
            NextUInt();
            state = unchecked(state + seed);
            NextUInt();
        }

        internal static RoomPlanRandom For(uint seed, string domain, string coordinate)
        {
            using var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
            {
                writer.Write(seed);
                writer.Write(RunGenerationIdentity.CurrentAlgorithm);
                writer.Write(RunGenerationIdentity.CurrentAlgorithmVersion);
                writer.Write(domain);
                writer.Write(coordinate);
            }
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(bytes.ToArray());
            return new RoomPlanRandom(ReadUInt64(digest, 0), ReadUInt64(digest, 8));
        }

        private static ulong ReadUInt64(byte[] bytes, int offset)
        {
            ulong value = 0;
            for (int i = 0; i < 8; i++) value |= (ulong)bytes[offset + i] << (i * 8);
            return value;
        }

        private uint NextUInt()
        {
            ulong previous = state;
            state = unchecked(previous * 6364136223846793005UL + increment);
            uint shifted = (uint)(((previous >> 18) ^ previous) >> 27);
            int rotate = (int)(previous >> 59);
            return (shifted >> rotate) | (shifted << ((-rotate) & 31));
        }

        internal ulong Below(ulong upperExclusive)
        {
            if (upperExclusive == 0) throw new ArgumentOutOfRangeException(nameof(upperExclusive));
            ulong threshold = unchecked(0UL - upperExclusive) % upperExclusive;
            ulong value;
            do { value = ((ulong)NextUInt() << 32) | NextUInt(); } while (value < threshold);
            return value % upperExclusive;
        }

        internal static RoomPlacementOption[] Rank(RoomPlacementDemand demand, uint seed, bool rankOnePerPosition = false)
        {
            var options = demand.Options;
            if (options.Count == 1) return new[] { options[0] };
            // Fillers already have one coordinate and are ordered by room identity.
            // When the solver only needs the first equivalent choice, skip grouping
            // and the position stream, which would never draw for a single position.
            if (rankOnePerPosition && demand.FillOnlyIfEmpty)
            {
                var first = options[0];
                if (options.All(option => option.StageId == first.StageId && option.SingleDoor == first.SingleDoor))
                {
                    var random = ForPosition(seed, demand.Id, first.GlobalStep, first.DoorIndex);
                    return new[] { options[WeightedIndex(options, random.Below(TotalWeight(options)))] };
                }
            }
            var positions = demand.Options.GroupBy(value => (value.GlobalStep, value.DoorIndex))
                .OrderBy(group => group.Key.GlobalStep).ThenBy(group => group.Key.DoorIndex).ToList();
            var positionRandom = For(seed, "room-position", demand.Id);
            for (int i = positions.Count - 1; i > 0; i--)
            {
                int other = (int)positionRandom.Below((ulong)(i + 1));
                (positions[i], positions[other]) = (positions[other], positions[i]);
            }
            var output = new List<RoomPlacementOption>(demand.Options.Count);
            foreach (var position in positions)
            {
                var remaining = position.OrderBy(value => value.RoomId).ToList();
                if (remaining.Count == 1)
                {
                    output.Add(remaining[0]);
                    continue;
                }
                var first = remaining[0];
                bool takeFirst = rankOnePerPosition &&
                    remaining.All(option => option.StageId == first.StageId && option.SingleDoor == first.SingleDoor);
                ulong total = TotalWeight(remaining);
                var random = ForPosition(seed, demand.Id, position.Key.GlobalStep, position.Key.DoorIndex);
                while (remaining.Count > 0)
                {
                    int selected = WeightedIndex(remaining, random.Below(total));
                    var choice = remaining[selected];
                    output.Add(choice);
                    if (takeFirst) break;
                    total -= (ulong)choice.Weight;
                    remaining.RemoveAt(selected);
                }
            }
            return output.ToArray();
        }

        private static RoomPlanRandom ForPosition(uint seed, string demand, int step, int door) =>
            For(seed, "room-candidate", demand + "/" +
                step.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                door.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static ulong TotalWeight(IReadOnlyList<RoomPlacementOption> options)
        {
            ulong total = 0;
            foreach (var option in options) total = checked(total + (ulong)option.Weight);
            return total;
        }

        private static int WeightedIndex(IReadOnlyList<RoomPlacementOption> options, ulong ticket)
        {
            int selected = 0;
            for (; selected < options.Count - 1; selected++)
            {
                if (ticket < (ulong)options[selected].Weight) break;
                ticket -= (ulong)options[selected].Weight;
            }
            return selected;
        }
    }
}
