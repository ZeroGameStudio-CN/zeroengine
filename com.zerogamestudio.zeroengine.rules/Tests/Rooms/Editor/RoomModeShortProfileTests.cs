using System;
using System.Collections.Generic;
using NUnit.Framework;
namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomModeShortProfileTests
    {
        private static GenerationProfileId Profile(int n) => new GenerationProfileId(n.ToString("x32"));
        private static RoomModeDefinition Mode(GenerationProfileId? full, params GenerationProfileId[] shorter) =>
            new RoomModeDefinition(new GameModeId(1.ToString("x32")), "route", "1", full, "", "", "", "",
                new Dictionary<string,RoomId>(), RoomTagQuery.Unrestricted, Array.Empty<RoomPhase>(), shortProfiles: shorter);
        [Test] public void AlternateIsExplicitAndDoesNotInvalidateRunsOnTheUnchangedDefault()
        {
            var existing=Mode(Profile(2)); var expanded=Mode(Profile(2),Profile(3));
            Assert.That(existing.OwnsProfile(Profile(3)),Is.False); Assert.That(expanded.OwnsProfile(Profile(3)),Is.True);
            Assert.That(expanded.OwnsProfile(Profile(4)),Is.False); Assert.That(expanded.GameplayFingerprint,Is.EqualTo(existing.GameplayFingerprint));
        }
        [Test] public void DuplicateOrUnownedShortProfilesAreRejected()
        {
            Assert.Throws<ArgumentException>(()=>Mode(null,Profile(3)));
            Assert.Throws<ArgumentException>(()=>Mode(Profile(2),Profile(2)));
            Assert.Throws<ArgumentException>(()=>Mode(Profile(2),Profile(3),Profile(3)));
        }
    }
}
