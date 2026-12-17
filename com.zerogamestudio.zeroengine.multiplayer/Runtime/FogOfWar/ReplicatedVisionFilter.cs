#if ZE_MULTIPLAYER_HAS_FOGOFWAR
using System;
using System.Collections.Generic;
using ZeroEngine.FogOfWar;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.FogOfWar
{
    public enum VisionSharingMode : byte
    {
        PerSeatStrict = 0,
        SharedTeamUnion = 1
    }

    /// <summary>
    /// Server-side interest/visibility filter bridging <see cref="IFogVisibilityQuery"/>
    /// to per-seat or shared-team multiplayer visibility admission so hidden entities never leak.
    /// </summary>
    public sealed class ReplicatedVisionFilter
    {
        private readonly Dictionary<int, IFogVisibilityQuery> _seatQueries = new();
        private readonly Dictionary<int, int> _seatTeams = new();

        public ReplicatedVisionFilter(VisionSharingMode mode = VisionSharingMode.PerSeatStrict)
        {
            Mode = mode;
        }

        public VisionSharingMode Mode { get; set; }
        public int RegisteredSeatCount => _seatQueries.Count;

        public void RegisterSeatVision(int seatIndex, IFogVisibilityQuery query, int teamId = 0)
        {
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));
            if (query == null)
                throw new ArgumentNullException(nameof(query));

            _seatQueries[seatIndex] = query;
            _seatTeams[seatIndex] = teamId;
        }

        public bool UnregisterSeatVision(int seatIndex)
        {
            _seatTeams.Remove(seatIndex);
            return _seatQueries.Remove(seatIndex);
        }

        public void Clear()
        {
            _seatQueries.Clear();
            _seatTeams.Clear();
        }

        public bool CanSeatObserve(int seatIndex, NetworkEntityKey entity, FogPosition position, bool alwaysVisible = false)
        {
            if (!entity.IsValid || !position.IsFinite)
                return false;
            if (alwaysVisible)
                return _seatQueries.ContainsKey(seatIndex);

            if (!_seatQueries.TryGetValue(seatIndex, out IFogVisibilityQuery ownQuery))
                return false;
            if (ownQuery.IsVisible(position))
                return true;

            if (Mode != VisionSharingMode.SharedTeamUnion)
                return false;

            int seatTeam = _seatTeams[seatIndex];
            foreach (var pair in _seatQueries)
            {
                if (pair.Key == seatIndex)
                    continue;
                if (_seatTeams.TryGetValue(pair.Key, out int otherTeam) && otherTeam == seatTeam && pair.Value.IsVisible(position))
                    return true;
            }

            return false;
        }

        public int FilterVisibleEntities(
            int seatIndex,
            IReadOnlyList<(NetworkEntityKey Entity, FogPosition Position, bool AlwaysVisible)> candidates,
            List<NetworkEntityKey> visibleOut)
        {
            if (visibleOut == null)
                throw new ArgumentNullException(nameof(visibleOut));
            visibleOut.Clear();
            if (candidates == null || candidates.Count == 0)
                return 0;

            for (int i = 0; i < candidates.Count; i++)
            {
                var item = candidates[i];
                if (CanSeatObserve(seatIndex, item.Entity, item.Position, item.AlwaysVisible))
                    visibleOut.Add(item.Entity);
            }

            return visibleOut.Count;
        }
    }
}
#endif
