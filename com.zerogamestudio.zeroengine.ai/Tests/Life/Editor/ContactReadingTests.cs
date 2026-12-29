using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class ContactReadingTests
    {
        private static StreetBody Body(float x, float speed, int layer = 0) =>
            new StreetBody(x, 0, speed, 0, .48f, .65f, layer);

        [TestCase(4, 0, ApproachSource.Observer)]
        [TestCase(0, -4, ApproachSource.Other)]
        [TestCase(1, -1, ApproachSource.Both)]
        [TestCase(2, 2, ApproachSource.Unknown)]
        [TestCase(.15f, -.15f, ApproachSource.Unknown)]
        [TestCase(-3, 3, ApproachSource.Unknown)]
        public void RelativeMotionDoesNotImplyIntent(float observer, float other, ApproachSource expected)
        {
            var a = Body(0, observer);
            var b = Body(.92f, other);
            var contact = ContactReading.Read(a, b, true, true);
            Assert.True(contact.ConfirmedTouch);
            Assert.AreEqual(expected, contact.Approach);
            Assert.AreEqual(ApproachSource.Unknown, contact.Testimony(IncidentEvidence.Sound));
            Assert.AreEqual(ApproachSource.Unknown, contact.Testimony(IncidentEvidence.Sight));
            Assert.AreEqual(expected, contact.Testimony(IncidentEvidence.Sight | IncidentEvidence.Identified));
            var reverse = ContactReading.Read(b, a, true);
            Assert.AreEqual(contact.ClosingSpeed, reverse.ClosingSpeed);
            Assert.AreEqual(expected == ApproachSource.Observer ? ApproachSource.Other :
                expected == ApproachSource.Other ? ApproachSource.Observer : expected, reverse.Approach);
        }

        [Test]
        public void ABundleIsProtectedOnRealHeavyContactOnly()
        {
            var a = Body(0, 0);
            var b = Body(.91f, -3);
            Assert.AreEqual(ContactResponse.ProtectCargo, ContactReading.Read(a, b, true, true).Response);
            Assert.AreEqual(ContactResponse.Brace, ContactReading.Read(a, b, true, false).Response);
            Assert.AreEqual(ContactResponse.Glance, ContactReading.Read(a, Body(.91f, -.7f), true, true).Response);
            Assert.False(ContactReading.Read(a, b, false, true).ConfirmedTouch);
            Assert.False(ContactReading.Read(a, Body(.91f, -3, 1), true, true).ConfirmedTouch);
            Assert.False(ContactReading.Read(a, Body(1.13f, -3), true, true).ConfirmedTouch);
            Assert.Throws<ArgumentOutOfRangeException>(() => ContactReading.Read(a, b, true, false, float.NaN));
        }
    }
}
