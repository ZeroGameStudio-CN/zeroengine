using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class ReconnectTicketCodecTests
    {
        private static readonly SessionId Session = new("test-session");
        private static readonly byte[] TestSecret =
            { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };

        [Test]
        public void TicketPreservesTheBoundSessionEpochAndLogicalSeat()
        {
            var claims = new ReconnectTicketClaims(Session, 5, "player", 8, "nonce", 1000);
            string token = ReconnectTicketCodec.Issue(claims, TestSecret);
            Assert.That(ReconnectTicketCodec.TryValidate(token, TestSecret, Session, 5, "player", 8, 999,
                out var decoded, out var error), Is.True);
            Assert.That(error, Is.EqualTo(ReconnectTicketValidationError.None));
            Assert.That(decoded.Nonce, Is.EqualTo("nonce"));
            Assert.That(decoded.PlayerId, Is.EqualTo("player"));
            Assert.That(decoded.SeatIndex, Is.EqualTo(8));
        }

        [TestCase("other-session", 5u, "player", 8, 999L, ReconnectTicketValidationError.SessionMismatch)]
        [TestCase("test-session", 6u, "player", 8, 999L, ReconnectTicketValidationError.EpochMismatch)]
        [TestCase("test-session", 5u, "other-player", 8, 999L, ReconnectTicketValidationError.PlayerMismatch)]
        [TestCase("test-session", 5u, "player", 7, 999L, ReconnectTicketValidationError.SeatMismatch)]
        [TestCase("test-session", 5u, "player", 8, 1000L, ReconnectTicketValidationError.Expired)]
        public void MismatchedAndExpiredTicketsDoNotYieldClaims(string session, uint epoch, string player, int seat,
            long now, ReconnectTicketValidationError expected)
        {
            string token = ReconnectTicketCodec.Issue(new ReconnectTicketClaims(Session, 5, "player", 8, "nonce",
                1000), TestSecret);

            Assert.That(ReconnectTicketCodec.TryValidate(token, TestSecret, new SessionId(session), epoch, player,
                seat, now, out var claims, out var reason), Is.False);
            Assert.That(claims, Is.Null);
            Assert.That(reason, Is.EqualTo(expected));
        }

        [Test]
        public void AChangedSignatureDoesNotYieldClaims()
        {
            string token = ReconnectTicketCodec.Issue(new ReconnectTicketClaims(Session, 5, "player", 8, "nonce",
                1000), TestSecret);
            int start = token.IndexOf('.') + 1;
            char replacement = token[start] == 'A' ? 'B' : 'A';
            string changed = token.Substring(0, start) + replacement + token.Substring(start + 1);

            Assert.That(ReconnectTicketCodec.TryValidate(changed, TestSecret, Session, 5, "player", 8, 999,
                out var claims, out var error), Is.False);
            Assert.That(claims, Is.Null);
            Assert.That(error, Is.EqualTo(ReconnectTicketValidationError.SignatureMismatch));
        }
    }
}
