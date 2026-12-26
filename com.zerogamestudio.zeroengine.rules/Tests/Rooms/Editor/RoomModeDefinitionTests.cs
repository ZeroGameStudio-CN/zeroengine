using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomModeDefinitionTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static readonly GameModeId Mode = new GameModeId(Id(1));
        private static RoomModeDefinition Definition(string label, int entry = 2) => new RoomModeDefinition(Mode, "fixture", "1", null,
            label, "name-key", "menu", "analytics", new Dictionary<string, RoomId> { ["entry"] = new RoomId(Id(entry)) },
            new RoomTagQuery(all: new[] { new RoomTagId(Id(10)) }), new[] { RoomPhase.Combat });
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }

#if UNITY_EDITOR
        [Test]
#endif
        public void ModeLabelsAreCosmeticButEntryBindingsChangeGameplayIdentity()
        {
            Equal(Definition("Old").GameplayFingerprint, Definition("Renamed").GameplayFingerprint);
            Equal(false, Definition("Old").GameplayFingerprint == Definition("Old", 3).GameplayFingerprint);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TimerPolicyRequiresItsModeTagAndPhaseTogether()
        {
            var mode = Definition("Mode");
            var tags = new RoomTagSet(new[] { new RoomTagId(Id(10)) });
            Equal(true, mode.CountsGameplayTime(new RoomContext(new RoomId(Id(2)), tags, RoomPhase.Combat, 1, "run", Mode)));
            Equal(false, mode.CountsGameplayTime(new RoomContext(new RoomId(Id(2)), tags, RoomPhase.Trading, 1, "run", Mode)));
            Equal(false, mode.CountsGameplayTime(new RoomContext(new RoomId(Id(2)), tags, RoomPhase.Combat, 1, "run", new GameModeId(Id(3)))));
        }
    }
}
