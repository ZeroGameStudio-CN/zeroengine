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
            SuppressedLegacyLayerIds = suppressedLegacyLayerIds ?? Array.Empty<string>();
            Entries = entries ?? Array.Empty<HubSnapshotEntry>();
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
            Rooms = sortedRooms;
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

            var resolved = new List<ResolvedDecorationEntry>(room.Entries.Count);
            for (int i = 0; i < room.Entries.Count; i++)
                resolved.Add(room.Entries[i].ToResolvedEntry());

            return new ResolvedHubComposition(
                room.RoomBindingId,
                room.BaseThemeId,
                ActiveFestivalId,
                IsFestivalPeakDay,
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
        public const int MaxRooms = 16;
        public const int MaxEntriesPerRoom = 128;
        public const int MaxSuppressedLayersPerRoom = 32;
        public const int MaxStringUtf8Bytes = 128;

        private static readonly byte[] MagicSnapshot = { (byte)'Z', (byte)'H', (byte)'D', (byte)'S' };
        private static readonly byte[] MagicDocument = { (byte)'Z', (byte)'H', (byte)'D', (byte)'D' };

        public static byte[] Encode(HubPresentationSnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            if (snapshot.Rooms.Count > MaxRooms)
                throw new InvalidOperationException($"Snapshot exceeds MaxRooms ({MaxRooms}).");

            using var ms = new MemoryStream(512);
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(MagicSnapshot);
                w.Write(snapshot.SchemaVersion);
                w.Write(snapshot.Revision);
                WriteBoundedString(w, snapshot.OwnerId);
                WriteBoundedString(w, snapshot.ActiveFestivalId);
                w.Write(snapshot.IsFestivalPeakDay);
                w.Write((ushort)snapshot.Rooms.Count);

                for (int r = 0; r < snapshot.Rooms.Count; r++)
                {
                    var room = snapshot.Rooms[r];
                    if (room.Entries.Count > MaxEntriesPerRoom)
                        throw new InvalidOperationException($"Room '{room.RoomBindingId}' exceeds MaxEntriesPerRoom ({MaxEntriesPerRoom}).");

                    WriteBoundedString(w, room.RoomBindingId);
                    WriteBoundedString(w, room.BaseThemeId);
                    w.Write((byte)room.OverlayMode);
                    if (room.SuppressedLegacyLayerIds.Count > MaxSuppressedLayersPerRoom)
                        throw new InvalidOperationException($"Room '{room.RoomBindingId}' exceeds MaxSuppressedLayersPerRoom ({MaxSuppressedLayersPerRoom}).");
                    w.Write((ushort)room.SuppressedLegacyLayerIds.Count);
                    for (int s = 0; s < room.SuppressedLegacyLayerIds.Count; s++)
                        WriteBoundedString(w, room.SuppressedLegacyLayerIds[s]);
                    w.Write((ushort)room.Entries.Count);

                    for (int i = 0; i < room.Entries.Count; i++)
                    {
                        var e = room.Entries[i];
                        if (!e.LocalPose.IsFinite)
                            throw new InvalidOperationException("Snapshot entry contains non-finite pose.");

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

            byte[] bytes = ms.ToArray();
            if (bytes.Length > MaxPayloadBytes)
                throw new InvalidOperationException($"Encoded snapshot exceeds MaxPayloadBytes ({MaxPayloadBytes}).");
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
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));

            using var ms = new MemoryStream(512);
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(MagicDocument);
                w.Write(doc.SchemaVersion);
                w.Write(doc.Revision);
                WriteBoundedString(w, doc.ActivePresetId);
                w.Write((byte)doc.FestivalOverlayMode);

                WriteRoomDictionary(w, doc.Rooms);

                w.Write((ushort)doc.Presets.Count);
                foreach (var kv in doc.Presets)
                {
                    WriteBoundedString(w, kv.Value.PresetId);
                    WriteBoundedString(w, kv.Value.DisplayName);
                    WriteRoomDictionary(w, kv.Value.Rooms);
                }
            }
            return ms.ToArray();
        }

        public static bool TryDecodeDocument(byte[] data, out HubLayoutDocument doc, out string error)
        {
            doc = null;
            error = null;
            if (data == null || data.Length < 12 || data.Length > MaxPayloadBytes * 8)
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
                if (presetCount > 32)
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

                doc = loaded;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Document decode exception: {ex.Message}";
                return false;
            }
        }

        private static void WriteRoomDictionary(BinaryWriter w, Dictionary<string, HubRoomLayout> rooms)
        {
            w.Write((ushort)rooms.Count);
            foreach (var kv in rooms)
            {
                var room = kv.Value;
                WriteBoundedString(w, room.RoomBindingId);
                WriteBoundedString(w, room.BaseThemeId);
                WritePlacementList(w, room.Placements);
                WritePlacementList(w, room.PreservedUnknownPlacements);
            }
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

        private static void WritePlacementList(BinaryWriter w, List<DecorationPlacement> list)
        {
            w.Write((ushort)list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                WriteBoundedString(w, p.PlacementId);
                w.Write((byte)p.Kind);
                WriteBoundedString(w, p.TargetId);
                WriteBoundedString(w, p.ParentPlacementId);
                WriteBoundedString(w, p.DecorationId);
                WriteBoundedString(w, p.VariantId);
                WritePose(w, p.LocalPose);
            }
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
            pose = new HubLocalPose(pos, rot, scale, flipX);
            if (!pose.IsFinite)
            {
                error = "Decoded pose contains NaN or Infinity.";
                return false;
            }
            return true;
        }
    }
}
