using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public readonly struct DedicatedServerConnectionOptions
    {
        public DedicatedServerConnectionOptions(
            RoomId roomId,
            SessionId sessionId,
            long sessionGeneration,
            string bindAddress = "0.0.0.0",
            ushort port = 0,
            int maxPlayers = 0)
        {
            RoomId = roomId;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration;
            BindAddress = string.IsNullOrWhiteSpace(bindAddress) ? "0.0.0.0" : bindAddress.Trim();
            Port = port;
            MaxPlayers = maxPlayers < 0 ? 0 : maxPlayers;
        }

        public RoomId RoomId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
        public string BindAddress { get; }
        public ushort Port { get; }
        public int MaxPlayers { get; }
    }

    /// <summary>
    /// Optional server-only connection driver capability for DedicatedServer deployments with no
    /// local host player. Keeps existing <see cref="INetworkConnectionDriver"/> untouched.
    /// </summary>
    public interface IDedicatedServerConnectionDriver
    {
        Task<OperationResult> StartDedicatedServerAsync(
            DedicatedServerConnectionOptions options,
            CancellationToken cancellationToken);
    }
}
