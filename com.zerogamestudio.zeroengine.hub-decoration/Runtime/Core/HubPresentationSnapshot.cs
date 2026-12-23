using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ZeroEngine.HubDecoration
{
    /// <summary>
    /// Minimal pure-C# read-only snapshot entry replicated from Host to Guest.
    /// </summary>
    public readonly struct HubSnapshotEntry
    {
        public string InstanceKey { get; }
        public HubPlacementKind Kind { get; }
        public string TargetId { get; }
        public string ParentInstanceKey { get; }
        public HubAssetRefKind AssetRefKind { get; }
        public string DecorationId { get; }
        public string VariantId { get; }
        public HubLocalPose LocalPose { get; }
        public HubEntrySourceLayer SourceLayer { get; }

        public HubSnapshotEntry(
            string instanceKey,
            HubPlacementKind kind,
            string targetId,
            string parentInstanceKey,
            string decorationId,
            string variantId,
            HubLocalPose localPose,
            HubEntrySourceLayer sourceLayer,
            HubAssetRefKind assetRefKind = HubAssetRefKind.Catalog)
        {
            InstanceKey = (instanceKey ?? string.Empty).Trim();
            Kind = kind;
            TargetId = (targetId ?? string.Empty).Trim();
            ParentInstanceKey = (parentInstanceKey ?? string.Empty).Trim();
            AssetRefKind = assetRefKind;
            DecorationId = (decorationId ?? string.Empty).Trim();
            VariantId = (variantId ?? string.Empty).Trim();
            LocalPose = localPose;
            SourceLayer = sourceLayer;
        }

        public ResolvedDecorationEntry ToResolvedEntry() =>
            new ResolvedDecorationEntry(InstanceKey, SourceLayer, Kind, TargetId, ParentInstanceKey, DecorationId, VariantId, LocalPose, AssetRefKind);
    }

    public sealed class HubRoomSnapshot
    {
        public string RoomBindingId { get; }
        public string BaseThemeId { get; }
        public HubFestivalOverlayMode OverlayMode { get; }
        public IReadOnlyList<string> SuppressedLegacyLayerIds { get; }
        public IReadOnlyList<HubSnapshotEntry> Entries { get; }

        public HubRoomSnapshot(
            string roomBindingId,
            string baseThemeId,
            IReadOnlyList<HubSnapshotEntry> entries,
            HubFestivalOverlayMode overlayMode = HubFestivalOverlayMode.BlendWithPolicy,
            IReadOnlyList<string> suppressedLegacyLayerIds = null)
        {
            RoomBindingId = (roomBindingId ?? string.Empty).Trim();
            BaseThemeId = (baseThemeId ?? string.Empty).Trim();
            OverlayMode = overlayMode;

            // Deep-copy incoming collections so caller mutations after construction can never invalidate ContentHash.
            if (suppressedLegacyLayerIds != null && suppressedLegacyLayerIds.Count > 0)
            {
                var copySuppressed = new List<string>(suppressedLegacyLayerIds.Count);
                for (int i = 0; i < suppressedLegacyLayerIds.Count; i++)
                {
                    string s = (suppressedLegacyLayerIds[i] ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(s))
                        copySuppressed.Add(s);
                }
                SuppressedLegacyLayerIds = copySuppressed.AsReadOnly();
            }
            else
            {
                SuppressedLegacyLayerIds = Array.Empty<string>();
            }

            if (entries != null && entries.Count > 0)
            {
                var copyEntries = new HubSnapshotEntry[entries.Count];
                for (int i = 0; i < entries.Count; i++)
                    copyEntries[i] = entries[i];
                Entries = Array.AsReadOnly(copyEntries);
            }
            else
            {
                Entries = Array.Empty<HubSnapshotEntry>();
            }
        }
    }

    /// <summary>
    /// Immutable, transport-agnostic, pure-C# read-only presentation snapshot describing a host's
    /// active base festival state, overlay mode, suppressed legacy layers, and resolved room decorations.
    /// </summary>
    public sealed class HubPresentationSnapshot
    {
        public const ushort CurrentSchemaVersion = 2;

        public ushort SchemaVersion { get; }
        public uint Revision { get; }
        public string OwnerId { get; }
        public string ActiveFestivalId { get; }
        public bool IsFestivalPeakDay { get; }
        public IReadOnlyList<HubRoomSnapshot> Rooms { get; }
        public ulong ContentHash { get; }

        public HubPresentationSnapshot(
            uint revision,
            string ownerId,
            string activeFestivalId,
            bool isFestivalPeakDay,
            IReadOnlyList<HubRoomSnapshot> rooms,
            ushort schemaVersion = CurrentSchemaVersion)
        {
            SchemaVersion = schemaVersion == 0 ? CurrentSchemaVersion : schemaVersion;
            Revision = revision == 0u ? 1u : revision;
            OwnerId = (ownerId ?? string.Empty).Trim();
            ActiveFestivalId = (activeFestivalId ?? string.Empty).Trim();
            IsFestivalPeakDay = isFestivalPeakDay;

            var sortedRooms = new List<HubRoomSnapshot>();
            if (rooms != null)
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    if (rooms[i] != null && !string.IsNullOrEmpty(rooms[i].RoomBindingId))
                        sortedRooms.Add(rooms[i]);
                }
            }
            sortedRooms.Sort((a, b) => string.Compare(a.RoomBindingId, b.RoomBindingId, StringComparison.OrdinalIgnoreCase));
            Rooms = sortedRooms.AsReadOnly();
            ContentHash = ComputeContentHash();
        }

        public static HubPresentationSnapshot FromCompositions(
            uint revision,
            string ownerId,
            string activeFestivalId,
            bool isFestivalPeakDay,
            IEnumerable<ResolvedHubComposition> compositions)
        {
            var rooms = new List<HubRoomSnapshot>();
            if (compositions != null)
            {
                foreach (var comp in compositions)
                {
                    if (comp == null) continue;
                    var entries = new List<HubSnapshotEntry>(comp.Entries.Count);
                    for (int i = 0; i < comp.Entries.Count; i++)
                    {
                        var e = comp.Entries[i];
                        entries.Add(new HubSnapshotEntry(
                            e.InstanceKey,
                            e.Kind,
                            e.TargetId,
                            e.ParentInstanceKey,
                            e.DecorationId,
                            e.VariantId,
                            e.LocalPose,
                            e.SourceLayer,
                            e.AssetRefKind));
                    }
                    rooms.Add(new HubRoomSnapshot(
                        comp.RoomBindingId,
                        comp.EffectiveBaseThemeId,
                        entries,
                        comp.OverlayMode,
                        comp.SuppressedLegacyLayerIds));
                }
            }

            return new HubPresentationSnapshot(revision, ownerId, activeFestivalId, isFestivalPeakDay, rooms);
        }

        public bool TryGetRoom(string roomBindingId, out HubRoomSnapshot room)
        {
            room = null;
            if (string.IsNullOrWhiteSpace(roomBindingId))
                return false;

            for (int i = 0; i < Rooms.Count; i++)
            {
                if (string.Equals(Rooms[i].RoomBindingId, roomBindingId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    room = Rooms[i];
                    return true;
                }
            }
            return false;
        }

        public ResolvedHubComposition ToResolvedComposition(string roomBindingId)
        {
            if (!TryGetRoom(roomBindingId, out HubRoomSnapshot room))
            {
                return new ResolvedHubComposition(
                    roomBindingId,
                    string.Empty,
                    ActiveFestivalId,
                    IsFestivalPeakDay,
                    string.IsNullOrEmpty(ActiveFestivalId) ? HubFestivalOverlayMode.Off : HubFestivalOverlayMode.BlendWithPolicy,
                    Array.Empty<ResolvedDecorationEntry>(),
                    Array.Empty<SuspendedPersonalEntry>());
            }

            bool suppressFestival = room.OverlayMode == HubFestivalOverlayMode.Off;
            var resolved = new List<ResolvedDecorationEntry>(room.Entries.Count);
            for (int i = 0; i < room.Entries.Count; i++)
            {
                var entry = room.Entries[i];
                if (suppressFestival && (entry.SourceLayer == HubEntrySourceLayer.Festival || entry.AssetRefKind == HubAssetRefKind.FestivalPrefab))
                    continue;
                resolved.Add(entry.ToResolvedEntry());
            }

            // Per-room OverlayMode.Off strictly suppresses active festival presentation even when another room is festive.
            return new ResolvedHubComposition(
                room.RoomBindingId,
                room.BaseThemeId,
                suppressFestival ? string.Empty : ActiveFestivalId,
                suppressFestival ? false : IsFestivalPeakDay,
                room.OverlayMode,
                resolved,
                Array.Empty<SuspendedPersonalEntry>(),
                room.SuppressedLegacyLayerIds);
        }

        private ulong ComputeContentHash()
        {
            ulong h = HubHashUtility.FnvOffsetBasis;
            h = HubHashUtility.CombineInt32(h, SchemaVersion);
            h = HubHashUtility.CombineString(h, OwnerId);
            h = HubHashUtility.CombineString(h, ActiveFestivalId);
            h = HubHashUtility.CombineByte(h, IsFestivalPeakDay ? (byte)1 : (byte)0);
            h = HubHashUtility.CombineInt32(h, Rooms.Count);
            for (int r = 0; r < Rooms.Count; r++)
            {
                var room = Rooms[r];
                h = HubHashUtility.CombineString(h, room.RoomBindingId);
                h = HubHashUtility.CombineString(h, room.BaseThemeId);
                h = HubHashUtility.CombineByte(h, (byte)room.OverlayMode);
                h = HubHashUtility.CombineInt32(h, room.SuppressedLegacyLayerIds.Count);
                for (int s = 0; s < room.SuppressedLegacyLayerIds.Count; s++)
                    h = HubHashUtility.CombineString(h, room.SuppressedLegacyLayerIds[s]);
                h = HubHashUtility.CombineInt32(h, room.Entries.Count);
                for (int e = 0; e < room.Entries.Count; e++)
                {
                    var item = room.Entries[e];
                    h = HubHashUtility.CombineString(h, item.InstanceKey);
                    h = HubHashUtility.CombineByte(h, (byte)item.Kind);
                    h = HubHashUtility.CombineString(h, item.TargetId);
                    h = HubHashUtility.CombineString(h, item.ParentInstanceKey);
                    h = HubHashUtility.CombineByte(h, (byte)item.AssetRefKind);
                    h = HubHashUtility.CombineString(h, item.DecorationId);
                    h = HubHashUtility.CombineString(h, item.VariantId);
                    h = HubHashUtility.CombinePose(h, item.LocalPose);
                    h = HubHashUtility.CombineByte(h, (byte)item.SourceLayer);
                }
            }
            return h;
        }
    }

    /// <summary>
    /// Bounded, zero-dependency binary wire codec for <see cref="HubPresentationSnapshot"/>
    /// and persisted <see cref="HubLayoutDocument"/> blobs. Enforces hard size, count, and
    /// finite-float guards against malformed or malicious payloads.
    /// </summary>
    public static class HubPresentationSnapshotCodec
    {
        public const int MaxPayloadBytes = 32 * 1024;
        public const int MaxDocumentBytes = MaxPayloadBytes * 8;
        public const int MaxRooms = 16;
        public const int MaxPresets = 32;
        public const int MaxEntriesPerRoom = 128;
        public const int MaxSuppressedLayersPerRoom = 32;
        public const int MaxStringUtf8Bytes = 128;
        /// <summary>
        /// Maximum UTF-8 byte length for a raw <see cref="DecorationPlacement.PlacementId"/> so derived wire keys
        /// (e.g. <c>personal:&lt;id&gt;</c>) are guaranteed to remain within <see cref="MaxStringUtf8Bytes"/>.
        /// </summary>
        public const int MaxPlacementIdUtf8Bytes = 96;

        private static readonly byte[] MagicSnapshot = { (byte)'Z', (byte)'H', (byte)'D', (byte)'S' };
        private static readonly byte[] MagicDocument = { (byte)'Z', (byte)'H', (byte)'D', (byte)'D' };

        public static bool IsValidOverlayMode(HubFestivalOverlayMode mode) =>
            (byte)mode <= (byte)HubFestivalOverlayMode.Off;

        public static bool IsValidPlacementKind(HubPlacementKind kind) =>
            (byte)kind <= (byte)HubPlacementKind.AttachedSurface;

        public static bool IsValidSourceLayer(HubEntrySourceLayer layer) =>
            (byte)layer <= (byte)HubEntrySourceLayer.Festival;

        public static bool IsValidAssetRefKind(HubAssetRefKind kind) =>
            (byte)kind <= (byte)HubAssetRefKind.FestivalPrefab;

        public static bool ValidateSnapshotSemantics(HubPresentationSnapshot snapshot, out string error)
        {
            error = null;
            if (snapshot == null)
            {
                error = "Snapshot is null.";
                return false;
            }
            if (snapshot.Revision == 0u)
            {
                error = "Snapshot revision must be non-zero.";
                return false;
            }
            if (snapshot.Rooms.Count > MaxRooms)
            {
                error = $"Room count {snapshot.Rooms.Count} exceeds limit {MaxRooms}.";
                return false;
            }

            var seenRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int r = 0; r < snapshot.Rooms.Count; r++)
            {
                var room = snapshot.Rooms[r];
                if (room == null || string.IsNullOrWhiteSpace(room.RoomBindingId))
                {
                    error = "RoomBindingId cannot be empty.";
                    return false;
                }
                if (!seenRooms.Add(room.RoomBindingId))
                {
                    error = $"Duplicate RoomBindingId '{room.RoomBindingId}' in snapshot.";
                    return false;
                }
                if (!IsValidOverlayMode(room.OverlayMode))
                {
                    error = $"Invalid overlay mode {(byte)room.OverlayMode} in room '{room.RoomBindingId}'.";
                    return false;
                }
                if (room.SuppressedLegacyLayerIds.Count > MaxSuppressedLayersPerRoom)
                {
                    error = $"Room '{room.RoomBindingId}' suppressed layer count exceeds limit {MaxSuppressedLayersPerRoom}.";
                    return false;
                }
                if (room.OverlayMode == HubFestivalOverlayMode.Off && room.SuppressedLegacyLayerIds.Count > 0)
                {
                    error = $"Room '{room.RoomBindingId}' has OverlayMode.Off but declares suppressed festival layers.";
                    return false;
                }
                if (room.Entries.Count > MaxEntriesPerRoom)
                {
                    error = $"Room '{room.RoomBindingId}' entry count exceeds limit {MaxEntriesPerRoom}.";
                    return false;
                }

                var entryByKey = new Dictionary<string, HubSnapshotEntry>(room.Entries.Count, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < room.Entries.Count; i++)
                {
                    var e = room.Entries[i];
                    if (string.IsNullOrWhiteSpace(e.InstanceKey))
                    {
                        error = $"Empty InstanceKey in room '{room.RoomBindingId}'.";
                        return false;
                    }
                    if (!IsValidPlacementKind(e.Kind))
                    {
                        error = $"Invalid PlacementKind {(byte)e.Kind} for entry '{e.InstanceKey}'.";
                        return false;
                    }
                    if (!IsValidSourceLayer(e.SourceLayer))
                    {
                        error = $"Invalid SourceLayer {(byte)e.SourceLayer} for entry '{e.InstanceKey}'.";
                        return false;
                    }
                    if (!IsValidAssetRefKind(e.AssetRefKind))
                    {
                        error = $"Invalid AssetRefKind {(byte)e.AssetRefKind} for entry '{e.InstanceKey}'.";
                        return false;
                    }
                    if (string.IsNullOrWhiteSpace(e.DecorationId))
                    {
                        error = $"Empty DecorationId for entry '{e.InstanceKey}' in room '{room.RoomBindingId}'.";
                        return false;
                    }
                    if (!e.LocalPose.IsFinite)
                    {
                        error = $"Non-finite LocalPose for entry '{e.InstanceKey}' in room '{room.RoomBindingId}'.";
                        return false;
                    }
                    if (e.Kind != HubPlacementKind.AttachedSurface && string.IsNullOrWhiteSpace(e.TargetId))
                    {
                        error = $"Non-AttachedSurface entry '{e.InstanceKey}' ({e.Kind}) requires a non-empty TargetId.";
                        return false;
                    }
                    if (e.Kind != HubPlacementKind.AttachedSurface && !string.IsNullOrWhiteSpace(e.ParentInstanceKey))
                    {
                        error = $"Non-AttachedSurface entry '{e.InstanceKey}' ({e.Kind}) must not specify ParentInstanceKey '{e.ParentInstanceKey}'.";
                        return false;
                    }
                    if (e.AssetRefKind == HubAssetRefKind.FestivalPrefab && !IsValidFestivalAssetKey(e.DecorationId))
                    {
                        error = $"Invalid FestivalPrefab key '{e.DecorationId}' for entry '{e.InstanceKey}'.";
                        return false;
                    }
                    if ((room.OverlayMode == HubFestivalOverlayMode.Off || room.OverlayMode == HubFestivalOverlayMode.AtmosphereOnly) &&
                        (e.SourceLayer == HubEntrySourceLayer.Festival || e.AssetRefKind == HubAssetRefKind.FestivalPrefab))
                    {
                        error = $"Room '{room.RoomBindingId}' has OverlayMode={room.OverlayMode} which forbids festival spatial entry '{e.InstanceKey}'.";
                        return false;
                    }
                    if (entryByKey.ContainsKey(e.InstanceKey))
                    {
                        error = $"Duplicate InstanceKey '{e.InstanceKey}' in room '{room.RoomBindingId}'.";
                        return false;
                    }
                    entryByKey[e.InstanceKey] = e;
                }

                // Validate AttachedSurface parent links & acyclicity
                for (int i = 0; i < room.Entries.Count; i++)
                {
                    var e = room.Entries[i];
                    if (e.Kind == HubPlacementKind.AttachedSurface)
                    {
                        if (string.IsNullOrWhiteSpace(e.ParentInstanceKey))
                        {
                            error = $"AttachedSurface entry '{e.InstanceKey}' is missing ParentInstanceKey.";
                            return false;
                        }
                        if (!entryByKey.ContainsKey(e.ParentInstanceKey))
                        {
                            error = $"AttachedSurface entry '{e.InstanceKey}' references missing parent '{e.ParentInstanceKey}'.";
                            return false;
                        }
                        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { e.InstanceKey };
                        string cursor = e.ParentInstanceKey;
                        while (!string.IsNullOrEmpty(cursor))
                        {
                            if (!visited.Add(cursor))
                            {
                                error = $"Parent cycle detected involving entry '{e.InstanceKey}'.";
                                return false;
                            }
                            cursor = entryByKey.TryGetValue(cursor, out var parentEntry) ? parentEntry.ParentInstanceKey : string.Empty;
                        }
                    }
                }
            }

            return true;
        }

        public static bool IsValidFestivalAssetKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return false;
            string trimmed = key.Trim();
            const string prefix = "festival:";
            if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            int second = trimmed.IndexOf(':', prefix.Length);
            if (second <= prefix.Length || second >= trimmed.Length - 1)
                return false;
            string festId = trimmed.Substring(prefix.Length, second - prefix.Length).Trim();
            string entryId = trimmed.Substring(second + 1).Trim();
            return !string.IsNullOrEmpty(festId) && !string.IsNullOrEmpty(entryId);
        }

        public static bool TryEncode(HubPresentationSnapshot snapshot, out byte[] payload, out string error)
        {
            payload = null;
            if (!ValidateSnapshotSemantics(snapshot, out error))
                return false;

            try
            {
                using var ms = new MemoryStream(512);
                using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
                {
                    w.Write(MagicSnapshot);
                    w.Write(HubPresentationSnapshot.CurrentSchemaVersion);
                    w.Write(snapshot.Revision);
                    WriteBoundedString(w, snapshot.OwnerId);
                    WriteBoundedString(w, snapshot.ActiveFestivalId);
                    w.Write(snapshot.IsFestivalPeakDay);
                    w.Write((ushort)snapshot.Rooms.Count);

                    for (int r = 0; r < snapshot.Rooms.Count; r++)
                    {
                        var room = snapshot.Rooms[r];
                        WriteBoundedString(w, room.RoomBindingId);
                        WriteBoundedString(w, room.BaseThemeId);
                        w.Write((byte)room.OverlayMode);
                        w.Write((ushort)room.SuppressedLegacyLayerIds.Count);
                        for (int s = 0; s < room.SuppressedLegacyLayerIds.Count; s++)
                            WriteBoundedString(w, room.SuppressedLegacyLayerIds[s]);
                        w.Write((ushort)room.Entries.Count);

                        for (int i = 0; i < room.Entries.Count; i++)
                        {
                            var e = room.Entries[i];
                            WriteBoundedString(w, e.InstanceKey);
                            w.Write((byte)e.Kind);
                            WriteBoundedString(w, e.TargetId);
                            WriteBoundedString(w, e.ParentInstanceKey);
                            w.Write((byte)e.AssetRefKind);
                            WriteBoundedString(w, e.DecorationId);
                            WriteBoundedString(w, e.VariantId);
                            WritePose(w, e.LocalPose);
                            w.Write((byte)e.SourceLayer);
                        }
                    }

                    w.Write(snapshot.ContentHash);
                }

                byte[] result = ms.ToArray();
                if (result.Length > MaxPayloadBytes)
                {
                    error = $"Encoded HubPresentationSnapshot size {result.Length} exceeds limit {MaxPayloadBytes} bytes.";
                    return false;
                }
                payload = result;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static byte[] Encode(HubPresentationSnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            if (!TryEncode(snapshot, out byte[] bytes, out string error))
                throw new InvalidOperationException(error ?? "Failed to encode HubPresentationSnapshot.");
            return bytes;
        }

        public static bool TryDecode(byte[] data, out HubPresentationSnapshot snapshot, out string error)
        {
            snapshot = null;
            error = null;
            if (data == null || data.Length < 16 || data.Length > MaxPayloadBytes)
            {
                error = "Snapshot payload length out of bounds.";
                return false;
            }

            try
            {
                using var ms = new MemoryStream(data, writable: false);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);

                byte[] magic = r.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != MagicSnapshot[0] || magic[1] != MagicSnapshot[1] ||
                    magic[2] != MagicSnapshot[2] || magic[3] != MagicSnapshot[3])
                {
                    error = "Invalid snapshot magic header.";
                    return false;
                }

                ushort schemaVersion = r.ReadUInt16();
                if (schemaVersion != HubPresentationSnapshot.CurrentSchemaVersion)
                {
                    error = $"Unsupported snapshot schema version {schemaVersion}.";
                    return false;
                }

                uint revision = r.ReadUInt32();
                if (revision == 0u)
                {
                    error = "Snapshot revision must be non-zero.";
                    return false;
                }

                if (!TryReadBoundedString(r, out string ownerId, out error) ||
                    !TryReadBoundedString(r, out string activeFestivalId, out error))
                    return false;

                bool isPeakDay = r.ReadBoolean();
                ushort roomCount = r.ReadUInt16();
                if (roomCount > MaxRooms)
                {
                    error = $"Room count {roomCount} exceeds limit {MaxRooms}.";
                    return false;
                }

                var rooms = new List<HubRoomSnapshot>(roomCount);
                for (int ri = 0; ri < roomCount; ri++)
                {
                    if (!TryReadBoundedString(r, out string roomBindingId, out error) ||
                        !TryReadBoundedString(r, out string baseThemeId, out error))
                        return false;
                    if (string.IsNullOrWhiteSpace(roomBindingId))
                    {
                        error = "RoomBindingId cannot be empty.";
                        return false;
                    }

                    byte overlayByte = r.ReadByte();
                    if (overlayByte > (byte)HubFestivalOverlayMode.Off)
                    {
                        error = $"Invalid HubFestivalOverlayMode {overlayByte}.";
                        return false;
                    }
                    ushort suppressedCount = r.ReadUInt16();
                    if (suppressedCount > MaxSuppressedLayersPerRoom)
                    {
                        error = $"Suppressed layer count {suppressedCount} exceeds limit {MaxSuppressedLayersPerRoom}.";
                        return false;
                    }
                    var suppressedLayers = new List<string>(suppressedCount);
                    for (int si = 0; si < suppressedCount; si++)
                    {
                        if (!TryReadBoundedString(r, out string layerId, out error))
                            return false;
                        if (!string.IsNullOrEmpty(layerId))
                            suppressedLayers.Add(layerId);
                    }

                    ushort entryCount = r.ReadUInt16();
                    if (entryCount > MaxEntriesPerRoom)
                    {
                        error = $"Entry count {entryCount} exceeds limit {MaxEntriesPerRoom}.";
                        return false;
                    }

                    var entries = new List<HubSnapshotEntry>(entryCount);
                    for (int ei = 0; ei < entryCount; ei++)
                    {
                        if (!TryReadBoundedString(r, out string instanceKey, out error)) return false;
                        byte kindByte = r.ReadByte();
                        if (kindByte > (byte)HubPlacementKind.AttachedSurface)
                        {
                            error = $"Invalid HubPlacementKind {kindByte}.";
                            return false;
                        }
                        if (!TryReadBoundedString(r, out string targetId, out error) ||
                            !TryReadBoundedString(r, out string parentKey, out error))
                            return false;

                        byte assetRefByte = r.ReadByte();
                        if (assetRefByte > (byte)HubAssetRefKind.FestivalPrefab)
                        {
                            error = $"Invalid HubAssetRefKind {assetRefByte}.";
                            return false;
                        }

                        if (!TryReadBoundedString(r, out string decoId, out error) ||
                            !TryReadBoundedString(r, out string variantId, out error))
                            return false;

                        if (!TryReadPose(r, out HubLocalPose pose, out error))
                            return false;

                        byte sourceByte = r.ReadByte();
                        if (sourceByte > (byte)HubEntrySourceLayer.Festival)
                        {
                            error = $"Invalid HubEntrySourceLayer {sourceByte}.";
                            return false;
                        }

                        entries.Add(new HubSnapshotEntry(
                            instanceKey,
                            (HubPlacementKind)kindByte,
                            targetId,
                            parentKey,
                            decoId,
                            variantId,
                            pose,
                            (HubEntrySourceLayer)sourceByte,
                            (HubAssetRefKind)assetRefByte));
                    }

                    rooms.Add(new HubRoomSnapshot(roomBindingId, baseThemeId, entries, (HubFestivalOverlayMode)overlayByte, suppressedLayers));
                }

                ulong wireHash = r.ReadUInt64();
                if (ms.Position != ms.Length)
                {
                    error = "Trailing unread bytes in snapshot payload.";
                    return false;
                }

                var decoded = new HubPresentationSnapshot(revision, ownerId, activeFestivalId, isPeakDay, rooms, schemaVersion);
                if (decoded.ContentHash != wireHash)
                {
                    error = "Snapshot content hash mismatch.";
                    return false;
                }

                if (!ValidateSnapshotSemantics(decoded, out error))
                    return false;

                snapshot = decoded;
                return true;
            }
            catch (EndOfStreamException)
            {
                error = "Truncated snapshot payload.";
                return false;
            }
            catch (Exception ex)
            {
                error = $"Snapshot decode exception: {ex.Message}";
                return false;
            }
        }

        public static string EncodeDocumentToBase64(HubLayoutDocument document) =>
            Convert.ToBase64String(EncodeDocument(document));

        public static bool TryDecodeDocumentFromBase64(string base64, out HubLayoutDocument document, out string error)
        {
            document = null;
            if (string.IsNullOrWhiteSpace(base64))
            {
                error = "Empty base64 document.";
                return false;
            }

            try
            {
                byte[] bytes = Convert.FromBase64String(base64.Trim());
                return TryDecodeDocument(bytes, out document, out error);
            }
            catch (FormatException)
            {
                error = "Invalid base64 document.";
                return false;
            }
        }

        public static byte[] EncodeDocument(HubLayoutDocument doc)
        {
            if (!TryEncodeDocument(doc, out byte[] bytes, out string error))
                throw new InvalidOperationException(error ?? "Failed to encode HubLayoutDocument.");
            return bytes;
        }

        public static bool TryEncodeDocument(HubLayoutDocument doc, out byte[] bytes, out string error)
        {
            bytes = null;
            error = null;
            if (doc == null)
            {
                error = "Document is null.";
                return false;
            }
            if (doc.SchemaVersion != HubLayoutDocument.CurrentSchemaVersion)
            {
                error = $"Unsupported document schema {doc.SchemaVersion}.";
                return false;
            }
            if (doc.Rooms.Count > MaxRooms)
            {
                error = $"Room count {doc.Rooms.Count} exceeds limit {MaxRooms}.";
                return false;
            }
            if (doc.Presets.Count > MaxPresets)
            {
                error = $"Preset count {doc.Presets.Count} exceeds limit {MaxPresets}.";
                return false;
            }
            if (!IsValidOverlayMode(doc.FestivalOverlayMode))
            {
                error = $"Invalid festival overlay mode {(byte)doc.FestivalOverlayMode}.";
                return false;
            }

            try
            {
                using var ms = new MemoryStream(512);
                using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
                {
                    w.Write(MagicDocument);
                    w.Write(doc.SchemaVersion);
                    w.Write(doc.Revision);
                    WriteBoundedString(w, doc.ActivePresetId);
                    w.Write((byte)doc.FestivalOverlayMode);

                    if (!TryWriteRoomDictionary(w, doc.Rooms, out error))
                        return false;

                    w.Write((ushort)doc.Presets.Count);
                    foreach (var kv in doc.Presets)
                    {
                        var pr = kv.Value;
                        if (pr == null || string.IsNullOrWhiteSpace(pr.PresetId))
                        {
                            error = "Preset entry has empty PresetId.";
                            return false;
                        }
                        WriteBoundedString(w, pr.PresetId);
                        WriteBoundedString(w, pr.DisplayName);
                        if (!TryWriteRoomDictionary(w, pr.Rooms, out error))
                            return false;
                    }
                }

                byte[] result = ms.ToArray();
                if (result.Length > MaxDocumentBytes)
                {
                    error = $"Encoded document size {result.Length} exceeds limit {MaxDocumentBytes} bytes.";
                    return false;
                }

                bytes = result;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryDecodeDocument(byte[] data, out HubLayoutDocument doc, out string error)
        {
            doc = null;
            error = null;
            if (data == null || data.Length < 12 || data.Length > MaxDocumentBytes)
            {
                error = "Document payload length out of bounds.";
                return false;
            }

            try
            {
                using var ms = new MemoryStream(data, writable: false);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);

                byte[] magic = r.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != MagicDocument[0] || magic[1] != MagicDocument[1] ||
                    magic[2] != MagicDocument[2] || magic[3] != MagicDocument[3])
                {
                    error = "Invalid document magic header.";
                    return false;
                }

                ushort schema = r.ReadUInt16();
                if (schema != HubLayoutDocument.CurrentSchemaVersion)
                {
                    error = $"Unsupported document schema {schema}.";
                    return false;
                }

                uint revision = r.ReadUInt32();
                if (!TryReadBoundedString(r, out string activePresetId, out error)) return false;
                byte overlayByte = r.ReadByte();
                if (overlayByte > (byte)HubFestivalOverlayMode.Off)
                {
                    error = "Invalid overlay mode.";
                    return false;
                }

                var loaded = new HubLayoutDocument
                {
                    SchemaVersion = schema,
                    Revision = revision == 0u ? 1u : revision,
                    ActivePresetId = activePresetId,
                    FestivalOverlayMode = (HubFestivalOverlayMode)overlayByte
                };

                if (!TryReadRoomDictionary(r, loaded.Rooms, out error))
                    return false;

                ushort presetCount = r.ReadUInt16();
                if (presetCount > MaxPresets)
                {
                    error = "Preset count exceeds limit.";
                    return false;
                }

                for (int i = 0; i < presetCount; i++)
                {
                    if (!TryReadBoundedString(r, out string presetId, out error) ||
                        !TryReadBoundedString(r, out string displayName, out error))
                        return false;
                    var preset = new HubLayoutPreset(string.IsNullOrWhiteSpace(presetId) ? $"preset_{i}" : presetId, displayName);
                    if (!TryReadRoomDictionary(r, preset.Rooms, out error))
                        return false;
                    loaded.Presets[preset.PresetId] = preset;
                }

                if (ms.Position != ms.Length)
                {
                    error = "Trailing unread bytes in document payload.";
                    return false;
                }

                doc = loaded;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Document decode exception: {ex.Message}";
                return false;
            }
        }

        private static bool TryWriteRoomDictionary(BinaryWriter w, Dictionary<string, HubRoomLayout> rooms, out string error)
        {
            error = null;
            if (rooms.Count > MaxRooms)
            {
                error = $"Room count {rooms.Count} exceeds limit {MaxRooms}.";
                return false;
            }

            w.Write((ushort)rooms.Count);
            foreach (var kv in rooms)
            {
                var room = kv.Value;
                if (room == null || string.IsNullOrWhiteSpace(room.RoomBindingId))
                {
                    error = "Empty RoomBindingId in document.";
                    return false;
                }
                WriteBoundedString(w, room.RoomBindingId);
                WriteBoundedString(w, room.BaseThemeId);
                if (!TryWritePlacementList(w, room.Placements, out error) ||
                    !TryWritePlacementList(w, room.PreservedUnknownPlacements, out error))
                    return false;
            }
            return true;
        }

        private static bool TryReadRoomDictionary(BinaryReader r, Dictionary<string, HubRoomLayout> target, out string error)
        {
            error = null;
            ushort count = r.ReadUInt16();
            if (count > MaxRooms)
            {
                error = "Room count exceeds limit.";
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (!TryReadBoundedString(r, out string roomId, out error) ||
                    !TryReadBoundedString(r, out string baseThemeId, out error))
                    return false;
                if (string.IsNullOrWhiteSpace(roomId))
                {
                    error = "Empty room ID in document.";
                    return false;
                }

                var room = new HubRoomLayout(roomId, baseThemeId);
                if (!TryReadPlacementList(r, room.Placements, out error) ||
                    !TryReadPlacementList(r, room.PreservedUnknownPlacements, out error))
                    return false;
                target[room.RoomBindingId] = room;
            }
            return true;
        }

        private static bool TryWritePlacementList(BinaryWriter w, List<DecorationPlacement> list, out string error)
        {
            error = null;
            if (list.Count > MaxEntriesPerRoom)
            {
                error = $"Placement list count {list.Count} exceeds limit {MaxEntriesPerRoom}.";
                return false;
            }

            w.Write((ushort)list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p == null || string.IsNullOrWhiteSpace(p.PlacementId) || string.IsNullOrWhiteSpace(p.DecorationId))
                {
                    error = "Empty placement or decoration ID in document.";
                    return false;
                }
                if (!IsValidPlacementKind(p.Kind))
                {
                    error = $"Invalid placement kind {(byte)p.Kind} on placement '{p.PlacementId}'.";
                    return false;
                }
                if (Encoding.UTF8.GetByteCount(p.PlacementId) > MaxPlacementIdUtf8Bytes)
                {
                    error = $"PlacementId '{p.PlacementId}' exceeds MaxPlacementIdUtf8Bytes ({MaxPlacementIdUtf8Bytes}).";
                    return false;
                }
                if (!p.LocalPose.IsFinite)
                {
                    error = $"Non-finite pose on placement '{p.PlacementId}'.";
                    return false;
                }
                WriteBoundedString(w, p.PlacementId);
                w.Write((byte)p.Kind);
                WriteBoundedString(w, p.TargetId);
                WriteBoundedString(w, p.ParentPlacementId);
                WriteBoundedString(w, p.DecorationId);
                WriteBoundedString(w, p.VariantId);
                WritePose(w, p.LocalPose);
            }
            return true;
        }

        private static bool TryReadPlacementList(BinaryReader r, List<DecorationPlacement> list, out string error)
        {
            error = null;
            ushort count = r.ReadUInt16();
            if (count > MaxEntriesPerRoom)
            {
                error = "Placement list exceeds limit.";
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (!TryReadBoundedString(r, out string placementId, out error)) return false;
                byte kind = r.ReadByte();
                if (kind > (byte)HubPlacementKind.AttachedSurface)
                {
                    error = "Invalid placement kind.";
                    return false;
                }
                if (!TryReadBoundedString(r, out string targetId, out error) ||
                    !TryReadBoundedString(r, out string parentId, out error) ||
                    !TryReadBoundedString(r, out string decoId, out error) ||
                    !TryReadBoundedString(r, out string variantId, out error))
                    return false;
                if (!TryReadPose(r, out HubLocalPose pose, out error)) return false;
                if (string.IsNullOrWhiteSpace(placementId) || string.IsNullOrWhiteSpace(decoId))
                {
                    error = "Empty placement or decoration ID.";
                    return false;
                }

                list.Add(new DecorationPlacement(placementId, (HubPlacementKind)kind, targetId, decoId, pose, variantId, parentId));
            }
            return true;
        }

        private static void WriteBoundedString(BinaryWriter w, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                w.Write((ushort)0);
                return;
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            if (utf8.Length > MaxStringUtf8Bytes)
                throw new InvalidOperationException($"String exceeds MaxStringUtf8Bytes ({MaxStringUtf8Bytes}).");
            w.Write((ushort)utf8.Length);
            w.Write(utf8);
        }

        private static bool TryReadBoundedString(BinaryReader r, out string value, out string error)
        {
            value = string.Empty;
            error = null;
            ushort len = r.ReadUInt16();
            if (len > MaxStringUtf8Bytes)
            {
                error = $"String length {len} exceeds limit {MaxStringUtf8Bytes}.";
                return false;
            }
            if (len == 0)
                return true;

            byte[] bytes = r.ReadBytes(len);
            if (bytes.Length != len)
            {
                error = "Unexpected EOF while reading string.";
                return false;
            }
            value = Encoding.UTF8.GetString(bytes);
            return true;
        }

        private static void WritePose(BinaryWriter w, HubLocalPose pose)
        {
            w.Write(pose.Position.X);
            w.Write(pose.Position.Y);
            w.Write(pose.Position.Z);
            w.Write(pose.EulerAngles.X);
            w.Write(pose.EulerAngles.Y);
            w.Write(pose.EulerAngles.Z);
            w.Write(pose.Scale.X);
            w.Write(pose.Scale.Y);
            w.Write(pose.Scale.Z);
            w.Write(pose.FlipX);
        }

        private static bool TryReadPose(BinaryReader r, out HubLocalPose pose, out string error)
        {
            error = null;
            var pos = new HubVec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var rot = new HubVec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var scale = new HubVec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            bool flipX = r.ReadBoolean();
            if (!pos.IsFinite || !rot.IsFinite || !scale.IsFinite)
            {
                pose = default;
                error = "Decoded pose contains NaN or Infinity.";
                return false;
            }
            pose = new HubLocalPose(pos, rot, scale, flipX);
            return true;
        }
    }
}
