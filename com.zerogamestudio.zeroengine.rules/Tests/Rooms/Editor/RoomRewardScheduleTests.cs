using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomRewardScheduleTests
    {
        private static readonly GenerationProfileId Profile = new GenerationProfileId(55.ToString("x32"));
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }

#if UNITY_EDITOR
        [Test]
#endif
        public void TicketBagPreservesCountsAndEachCoordinateDoesNotDependOnCallOrder()
        {
            var weights = new Dictionary<string, int> { ["gold"] = 5, ["card"] = 3 };
            var schedule = new RoomRewardSchedule(8, Profile, weights);
            var values = Enumerable.Range(0, 8).Select(index => schedule.Resolve(0, index / 2 + 1, index % 2, null, "none")).ToArray();
            Equal(5, values.Count(value => value == "gold")); Equal(3, values.Count(value => value == "card"));
            var restored = new RoomRewardSchedule(8, Profile, weights.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value));
            for (int index = 7; index >= 0; index--)
                Equal(values[index], restored.Resolve(0, index / 2 + 1, index % 2, null, "none"));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OneRewardKindDoesNotDuplicateTheOtherDoorReward()
        {
            var schedule = new RoomRewardSchedule(8, Profile, new Dictionary<string, int> { ["gold"] = 10 });
            var used = new HashSet<string>(StringComparer.Ordinal);
            Equal("gold", schedule.Resolve(0, 1, 0, used, "none"));
            Equal("none", schedule.Resolve(0, 1, 1, used, "none"));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void EmptyRewardPoolUsesOnlyItsDeclaredNoRewardValue()
        {
            var schedule = new RoomRewardSchedule(8, Profile, new Dictionary<string, int>());
            Equal("none", schedule.Resolve(0, 1, 0, null, "none"));
        }
    }
}
