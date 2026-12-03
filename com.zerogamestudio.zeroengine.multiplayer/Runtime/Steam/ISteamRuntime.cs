#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
namespace ZeroEngine.Multiplayer.Steam
{
    public interface ISteamRuntime
    {
        bool IsAvailable { get; }
        string UnavailableReasonKey { get; }
        PlatformUser LocalUser { get; }
        OperationResult EnsureInitialized();
    }
}
#endif
