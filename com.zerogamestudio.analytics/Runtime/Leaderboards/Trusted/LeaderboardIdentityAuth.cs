using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Leaderboards.Trusted
{
    /// <summary>
    /// Platform-neutral identity authentication ticket bound to a single run start attempt.
    /// Disposing retires or cancels the underlying platform session handle immediately.
    /// </summary>
    public interface ILeaderboardAuthTicket : IDisposable
    {
        /// <summary>
        /// Stable lowercase provider identifier (e.g. "steam", "gamecenter", "googleplay", "taptap", "wegame").
        /// </summary>
        string ProviderType { get; }

        /// <summary>
        /// Opaque platform authentication credential/ticket sent to the trusted leaderboard backend.
        /// Never assume a Steam-only hex encoding at the SDK core layer.
        /// </summary>
        string Ticket { get; }
    }

    /// <summary>
    /// Default single-retire implementation of <see cref="ILeaderboardAuthTicket"/>.
    /// </summary>
    public sealed class LeaderboardAuthTicket : ILeaderboardAuthTicket
    {
        private Action retire;

        public string ProviderType { get; }
        public string Ticket { get; private set; }

        public LeaderboardAuthTicket(string ticket, Action retire = null, string providerType = "steam")
        {
            ProviderType = string.IsNullOrWhiteSpace(providerType) ? "custom" : providerType.Trim().ToLowerInvariant();
            Ticket = ticket;
            this.retire = retire;
        }

        public void Dispose()
        {
            Ticket = null;
            Action action = Interlocked.Exchange(ref retire, null);
            action?.Invoke();
        }
    }

    /// <summary>
    /// Platform-neutral identity auth provider for trusted leaderboard run registration.
    /// Platform adapters (Steam, GameCenter, GooglePlay, TapTap, WeGame) implement this interface.
    /// </summary>
    public interface ILeaderboardIdentityAuthProvider
    {
        string ProviderType { get; }

        Task<ILeaderboardAuthTicket> AcquireTicketAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// Delegate-backed <see cref="ILeaderboardIdentityAuthProvider"/> adapter for game-level or test providers.
    /// </summary>
    public sealed class DelegateLeaderboardIdentityAuthProvider : ILeaderboardIdentityAuthProvider
    {
        private readonly Func<CancellationToken, Task<ILeaderboardAuthTicket>> acquire;

        public string ProviderType { get; }

        public DelegateLeaderboardIdentityAuthProvider(
            string providerType,
            Func<CancellationToken, Task<ILeaderboardAuthTicket>> acquire)
        {
            this.acquire = acquire ?? throw new ArgumentNullException(nameof(acquire));
            ProviderType = string.IsNullOrWhiteSpace(providerType) ? "custom" : providerType.Trim().ToLowerInvariant();
        }

        public Task<ILeaderboardAuthTicket> AcquireTicketAsync(CancellationToken cancellationToken)
        {
            return acquire(cancellationToken);
        }
    }
}
