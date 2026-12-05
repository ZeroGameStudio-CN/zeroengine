#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;

namespace ZeroEngine.Multiplayer.Steam
{
    public interface ISteamInviteRouter : IDisposable
    {
        event Action<JoinRequest> JoinRequested;
    }
}
#endif
