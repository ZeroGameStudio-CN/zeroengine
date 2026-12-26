using System;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomCatalogSnapshotTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static RoomTagId Tag(int value) => new RoomTagId(Id(value));
        private static RoomMetadata Metadata(string label = "shop", int tag = 1, int asset = 101) =>
            new RoomMetadata(Room(1), new[] { Tag(tag) }, Id(asset), label);
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }
        private static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void DisplayChangesDoNotInvalidateGameplayIdentity()
        {
            var first = new RoomCatalogSnapshot(new[] { Metadata("old") }, new[] { Tag(1) });
            var renamed = new RoomCatalogSnapshot(new[] { Metadata("new") }, new[] { Tag(1), Tag(9) });
            Equal(first.GameplayContentHash, renamed.GameplayContentHash);
            Equal(first.ResourceBindingHash, renamed.ResourceBindingHash);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ClassificationAndBindingChangesHaveSeparateFingerprints()
        {
            var first = new RoomCatalogSnapshot(new[] { Metadata() }, new[] { Tag(1), Tag(2) });
            var retagged = new RoomCatalogSnapshot(new[] { Metadata(tag: 2) }, new[] { Tag(1), Tag(2) });
            var rebound = new RoomCatalogSnapshot(new[] { Metadata(asset: 102) }, new[] { Tag(1), Tag(2) });
            Equal(false, first.GameplayContentHash == retagged.GameplayContentHash);
            Equal(first.ResourceBindingHash, retagged.ResourceBindingHash);
            Equal(first.GameplayContentHash, rebound.GameplayContentHash);
            Equal(false, first.ResourceBindingHash == rebound.ResourceBindingHash);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void MissingSelectorIdentitiesDoNotTurnIntoAllRooms()
        {
            var snapshot = new RoomCatalogSnapshot(new[] { Metadata() }, new[] { Tag(1) });
            Throws<ArgumentException>(() => snapshot.Select(new RoomTagQuery(any: new[] { Tag(99) })));
            Throws<System.Collections.Generic.KeyNotFoundException>(() => snapshot.Select(RoomTagQuery.Unrestricted, new[] { Room(99) }));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OneAssetCannotMasqueradeAsTwoRoomIdentities()
        {
            Throws<ArgumentException>(() => new RoomCatalogSnapshot(new[]
            {
                Metadata(), new RoomMetadata(Room(2), new[] { Tag(1) }, Id(101), "alias")
            }, new[] { Tag(1) }));
        }
    }
}
