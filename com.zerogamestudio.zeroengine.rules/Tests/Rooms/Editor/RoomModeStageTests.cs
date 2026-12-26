using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomModeStageTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static readonly StageId Stage = new StageId(Id(10));
        private static RoomModeDefinition Mode(string label, string gameplay, bool bind = true) => new RoomModeDefinition(
            new GameModeId(Id(1)), "scripted", "1", null, "", "", "", "",
            new Dictionary<string, RoomId> { ["start"] = new RoomId(Id(2)) }, RoomTagQuery.Unrestricted, Array.Empty<RoomPhase>(),
            new[] { new RoomModeContextStage(Stage, label, gameplay) }, bind ? new Dictionary<string, StageId> { ["start"] = Stage } : null);
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }
        private static void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; }
            throw new InvalidOperationException("Invalid mode stage binding was accepted.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ContextStageLabelsAreCosmeticButGameplayAndEntryBindingsAreNot()
        {
            var first = Mode("first", "chapter.1");
            Equal(first.GameplayFingerprint, Mode("renamed", "chapter.1").GameplayFingerprint);
            Equal(false, first.GameplayFingerprint == Mode("first", "chapter.2").GameplayFingerprint);
            Equal(false, first.GameplayFingerprint == Mode("first", "chapter.1", false).GameplayFingerprint);
            Equal((StageId?)Stage, first.GetEntryStage("start"));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void AStageBindingCannotCreateAnUndeclaredEntryRole()
        {
            Reject(() => new RoomModeDefinition(new GameModeId(Id(1)), "scripted", "1", null, "", "", "", "",
                new Dictionary<string, RoomId>(), RoomTagQuery.Unrestricted, Array.Empty<RoomPhase>(),
                entryStages: new Dictionary<string, StageId> { ["missing"] = Stage }));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void DuplicateContextStageIdentitiesCannotReachAModeSnapshot()
        {
            Reject(() => new RoomModeDefinition(new GameModeId(Id(1)), "scripted", "1", null, "", "", "", "",
                new Dictionary<string, RoomId>(), RoomTagQuery.Unrestricted, Array.Empty<RoomPhase>(), new[]
                { new RoomModeContextStage(Stage, "first", "chapter.1"), new RoomModeContextStage(Stage, "other", "chapter.2") }));
        }
    }
}
