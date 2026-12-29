#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    public interface ISteamLobbyApi : IDisposable
    {
        event Action<LobbyChatUpdate_t> LobbyChatUpdated;
        event Action<LobbyDataUpdate_t> LobbyDataUpdated;

        void CreateLobby(ELobbyType lobbyType, int maxMembers, Action<LobbyCreated_t, bool> completion);
        void JoinLobby(CSteamID lobby, Action<LobbyEnter_t, bool> completion);
        IDisposable RequestPublicLobbyList(
            IReadOnlyDictionary<string, string> filters, int maxResults, Action<LobbyMatchList_t, bool> completion);
        bool RequestLobbyData(CSteamID lobby);
        bool SetLobbyData(CSteamID lobby, string key, string value);
        bool SetLobbyJoinable(CSteamID lobby, bool joinable);
        void LeaveLobby(CSteamID lobby);
        CSteamID GetLobbyOwner(CSteamID lobby);
        CSteamID GetLobbyByIndex(int index);
        int GetNumLobbyMembers(CSteamID lobby);
        int GetLobbyMemberLimit(CSteamID lobby);
        CSteamID GetLobbyMemberByIndex(CSteamID lobby, int memberIndex);
        string GetLobbyData(CSteamID lobby, string key);
        string GetLobbyMemberData(CSteamID lobby, CSteamID member, string key);
        void SetLobbyMemberData(CSteamID lobby, string key, string value);
        string GetPersonaName(CSteamID user);
        void ActivateInviteOverlay(CSteamID lobby);
    }

    /// <summary>
    /// Optional companion search interface allowing callers to query Steam lobbies by exact
    /// server-side metadata filters without forcing <c>SlotsAvailable(1)</c> (used by room-code lookup).
    /// Kept separate from <see cref="ISteamLobbyApi"/> so existing implementations remain binary-compatible.
    /// </summary>
    public interface ISteamRoomCodeLobbySearchApi
    {
        IDisposable RequestLobbyListByFilters(
            IReadOnlyDictionary<string, string> filters,
            int maxResults,
            bool requireAvailableSlot,
            Action<LobbyMatchList_t, bool> completion);
    }

    public interface IOperationTimer
    {
        Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken);
    }

    internal sealed class SteamOperationTimer : IOperationTimer
    {
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            return Task.Delay(duration, cancellationToken);
        }
    }

    internal sealed class SteamworksLobbyApi : ISteamLobbyApi, ISteamRoomCodeLobbySearchApi
    {
        private readonly List<IDisposable> _pending = new List<IDisposable>();
        private readonly Callback<LobbyChatUpdate_t> _chatUpdated;
        private readonly Callback<LobbyDataUpdate_t> _dataUpdated;

        internal SteamworksLobbyApi()
        {
            _chatUpdated = Callback<LobbyChatUpdate_t>.Create(value => LobbyChatUpdated?.Invoke(value));
            _dataUpdated = Callback<LobbyDataUpdate_t>.Create(value => LobbyDataUpdated?.Invoke(value));
        }

        public event Action<LobbyChatUpdate_t> LobbyChatUpdated;
        public event Action<LobbyDataUpdate_t> LobbyDataUpdated;

        public void CreateLobby(ELobbyType lobbyType, int maxMembers, Action<LobbyCreated_t, bool> completion)
        {
            BeginCall(SteamMatchmaking.CreateLobby(lobbyType, maxMembers), completion);
        }

        public void JoinLobby(CSteamID lobby, Action<LobbyEnter_t, bool> completion)
        {
            BeginCall(SteamMatchmaking.JoinLobby(lobby), completion);
        }

        public IDisposable RequestPublicLobbyList(
            IReadOnlyDictionary<string, string> filters, int maxResults, Action<LobbyMatchList_t, bool> completion)
        {
            return RequestLobbyListByFilters(filters, maxResults, true, completion);
        }

        public IDisposable RequestLobbyListByFilters(
            IReadOnlyDictionary<string, string> filters,
            int maxResults,
            bool requireAvailableSlot,
            Action<LobbyMatchList_t, bool> completion)
        {
            foreach (KeyValuePair<string, string> filter in filters)
            {
                SteamMatchmaking.AddRequestLobbyListStringFilter(
                    filter.Key, filter.Value, ELobbyComparison.k_ELobbyComparisonEqual);
            }

            if (requireAvailableSlot)
            {
                SteamMatchmaking.AddRequestLobbyListFilterSlotsAvailable(1);
            }

            SteamMatchmaking.AddRequestLobbyListDistanceFilter(
                ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            SteamMatchmaking.AddRequestLobbyListResultCountFilter(maxResults);
            return BeginCall(SteamMatchmaking.RequestLobbyList(), completion);
        }

        public bool RequestLobbyData(CSteamID lobby) => SteamMatchmaking.RequestLobbyData(lobby);
        public bool SetLobbyData(CSteamID lobby, string key, string value) => SteamMatchmaking.SetLobbyData(lobby, key, value);
        public bool SetLobbyJoinable(CSteamID lobby, bool joinable) => SteamMatchmaking.SetLobbyJoinable(lobby, joinable);
        public void LeaveLobby(CSteamID lobby) => SteamMatchmaking.LeaveLobby(lobby);
        public CSteamID GetLobbyOwner(CSteamID lobby) => SteamMatchmaking.GetLobbyOwner(lobby);
        public CSteamID GetLobbyByIndex(int index) => SteamMatchmaking.GetLobbyByIndex(index);
        public int GetNumLobbyMembers(CSteamID lobby) => SteamMatchmaking.GetNumLobbyMembers(lobby);
        public int GetLobbyMemberLimit(CSteamID lobby) => SteamMatchmaking.GetLobbyMemberLimit(lobby);
        public CSteamID GetLobbyMemberByIndex(CSteamID lobby, int index) => SteamMatchmaking.GetLobbyMemberByIndex(lobby, index);
        public string GetLobbyData(CSteamID lobby, string key) => SteamMatchmaking.GetLobbyData(lobby, key);
        public string GetLobbyMemberData(CSteamID lobby, CSteamID member, string key) =>
            SteamMatchmaking.GetLobbyMemberData(lobby, member, key);
        public void SetLobbyMemberData(CSteamID lobby, string key, string value) =>
            SteamMatchmaking.SetLobbyMemberData(lobby, key, value);
        public string GetPersonaName(CSteamID user) => SteamFriends.GetFriendPersonaName(user);
        public void ActivateInviteOverlay(CSteamID lobby) => SteamFriends.ActivateGameOverlayInviteDialog(lobby);

        public void Dispose()
        {
            while (_pending.Count > 0)
            {
                _pending[_pending.Count - 1].Dispose();
            }

            _chatUpdated.Dispose();
            _dataUpdated.Dispose();
        }

        private IDisposable BeginCall<T>(SteamAPICall_t call, Action<T, bool> completion)
        {
            if (call == SteamAPICall_t.Invalid)
            {
                completion(default, true);
                return null;
            }

            return new PendingCall<T>(_pending, call, completion);
        }

        private sealed class PendingCall<T> : IDisposable
        {
            private readonly List<IDisposable> _owner;
            private CallResult<T> _result;

            public PendingCall(List<IDisposable> owner, SteamAPICall_t call, Action<T, bool> completion)
            {
                _owner = owner;
                _result = CallResult<T>.Create((value, ioFailure) =>
                {
                    try
                    {
                        completion(value, ioFailure);
                    }
                    finally
                    {
                        Dispose();
                    }
                });
                _owner.Add(this);
                try
                {
                    _result.Set(call);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                CallResult<T> result = _result;
                if (result == null)
                {
                    return;
                }

                _result = null;
                _owner.Remove(this);
                result.Dispose();
            }
        }
    }
}
#endif
