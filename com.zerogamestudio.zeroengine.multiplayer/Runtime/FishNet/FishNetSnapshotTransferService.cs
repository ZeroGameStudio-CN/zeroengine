#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using ZeroEngine.Multiplayer.Recovery;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>Sends recovery stages in order over the authenticated reliable channel.</summary>
    public static class FishNetSnapshotTransferService
    {
        public static bool TrySendSnapshot<TManifest, TSource, TChunk, TComplete>(
            NetworkManager manager, NetworkConnection connection, TManifest manifest,
            IReadOnlyList<TSource> chunks, Func<TSource, TChunk> createChunk, TComplete complete)
            where TManifest : struct, IBroadcast
            where TChunk : struct, IBroadcast
            where TComplete : struct, IBroadcast
        {
            if (!CanSend(manager, connection))
                return false;
            if (chunks == null || chunks.Count < 1 || chunks.Count > RecoverySnapshotManifest.MaximumChunkCount)
                throw new ArgumentException("The snapshot chunk list is invalid.", nameof(chunks));
            if (createChunk == null)
                throw new ArgumentNullException(nameof(createChunk));

            var broadcasts = new TChunk[chunks.Count];
            for (int i = 0; i < broadcasts.Length; i++)
                broadcasts[i] = createChunk(chunks[i]);

            manager.ServerManager.Broadcast(connection, manifest, requireAuthenticated: true, channel: Channel.Reliable);
            foreach (TChunk chunk in broadcasts)
                manager.ServerManager.Broadcast(connection, chunk, requireAuthenticated: true, channel: Channel.Reliable);
            manager.ServerManager.Broadcast(connection, complete, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        public static bool TrySendCatchup<TFrame, TComplete>(
            NetworkManager manager, NetworkConnection connection, TFrame frame, TComplete complete)
            where TFrame : struct, IBroadcast
            where TComplete : struct, IBroadcast
        {
            if (!CanSend(manager, connection))
                return false;

            manager.ServerManager.Broadcast(connection, frame, requireAuthenticated: true, channel: Channel.Reliable);
            manager.ServerManager.Broadcast(connection, complete, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        private static bool CanSend(NetworkManager manager, NetworkConnection connection) =>
            manager != null && connection != null && connection.IsValid && connection.IsAuthenticated;
    }
}
#endif
