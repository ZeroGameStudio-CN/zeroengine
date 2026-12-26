using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    internal sealed class RoomRunCycleCheckpoint
    {
        internal RoomPlanCycleRecord Cycle;
        internal RoomOfferStateRecord[] Offers;
        internal RoomSelectionStateRecord[] Selections;
        internal RoomOpportunityStateRecord[] Opportunities;
    }

    // A checkpoint owns the active cycle. Completed cycles are immutable and can reuse their encoded form.
    // Inline StateSchema=3 carries blocks in the slot; External StateSchema=4 references a dual-copy
    // cold archive authenticated by HistoryRootSha256 so same-cycle door commits stay O(1) cycle-block
    // reads plus compact Θ(count)-byte index verification (~4.8 KB at Floor 9000).
    public static class RoomRunCheckpointArchive
    {
        public const int StateSchema = 3;
        public const int ExternalStateSchema = 4;
        public const int MaxArchivedCycleCount = 100000;
        public const int MaxBlockBytes = 8 * 1024 * 1024;
        private const int LegacyBlockVersion = 1;
        private const int BlockVersion = 2;
        private const int IndexFormatVersion = 1;
        private static readonly byte[] LegacyIndexMagic = Encoding.ASCII.GetBytes("POB_EAI1");
        private static readonly byte[] DefaultIndexMagic = Encoding.ASCII.GetBytes("ZE_EAI1\0");
        private static readonly byte[] IndexMagic = LegacyIndexMagic;
        private static bool MatchesMagic(byte[] actual, byte[] expected)
        {
            if (actual == null || expected == null || actual.Length != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (actual[i] != expected[i]) return false;
            return true;
        }

        private static readonly char[] LowerHexChars = "0123456789abcdef".ToCharArray();
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly ConditionalWeakTable<RoomRunState, ArchiveCache> Caches = new();
        private static readonly ConditionalWeakTable<RoomRunRecord, ExternalArchiveData> ExternalAttachments = new();

        public sealed class ExternalArchiveData
        {
            public readonly string RunId;
            public readonly int Count;
            public readonly IReadOnlyList<byte[]> RawBlocks;
            public readonly IReadOnlyList<byte[]> BlockDigests;
            public readonly byte[] IndexBytes;
            public readonly byte[] HistoryRootBytes;
            public readonly string HistoryRootSha256;

            public ExternalArchiveData(
                string runId,
                int count,
                IReadOnlyList<byte[]> rawBlocks,
                IReadOnlyList<byte[]> blockDigests,
                byte[] indexBytes,
                byte[] historyRootBytes,
                string historyRootSha256)
            {
                RunId = runId;
                Count = count;
                RawBlocks = rawBlocks;
                BlockDigests = blockDigests;
                IndexBytes = indexBytes;
                HistoryRootBytes = historyRootBytes;
                HistoryRootSha256 = historyRootSha256;
            }
        }

        private sealed class ArchiveCache
        {
            internal readonly List<string> Blocks = new();
            internal readonly List<byte[]> RawBlocks = new();
            internal readonly List<byte[]> BlockDigests = new();
            internal ExternalArchiveData CachedExternal;
            internal bool CannotEncode;
        }

        internal static string[] CaptureCompletedCycles(RoomRunState state, int count)
        {
            if (count > MaxArchivedCycleCount) throw new InvalidDataException("Too many archived room cycles.");
            var cache = Caches.GetValue(state, _ => new ArchiveCache());
            lock (cache)
            {
                if (!EnsureEncodedUpToLocked(state, cache, count))
                    return null;
                return cache.Blocks.GetRange(0, count).ToArray();
            }
        }

        internal static bool TryCaptureCompletedCyclesExternal(
            RoomRunState state,
            int count,
            out ExternalArchiveData externalData)
        {
            externalData = null;
            if (state == null || count <= 0 || count > MaxArchivedCycleCount || string.IsNullOrEmpty(state.RunId))
                return false;

            var cache = Caches.GetValue(state, _ => new ArchiveCache());
            lock (cache)
            {
                if (!EnsureEncodedUpToLocked(state, cache, count))
                    return false;

                if (cache.CachedExternal != null &&
                    cache.CachedExternal.Count == count &&
                    StringComparer.Ordinal.Equals(cache.CachedExternal.RunId, state.RunId))
                {
                    externalData = cache.CachedExternal;
                    return true;
                }

                EnsureRawAndDigestsLocked(cache, count);
                var rawSlice = new byte[count][];
                var digestSlice = new byte[count][];
                for (int i = 0; i < count; i++)
                {
                    rawSlice[i] = cache.RawBlocks[i];
                    digestSlice[i] = cache.BlockDigests[i];
                }
                byte[] indexBytes = BuildIndexBytes(state.RunId, digestSlice);
                byte[] rootBytes = ComputeSha256Bytes(indexBytes);
                string rootHex = ToLowerHex(rootBytes);
                externalData = new ExternalArchiveData(
                    state.RunId,
                    count,
                    rawSlice,
                    digestSlice,
                    indexBytes,
                    rootBytes,
                    rootHex);
                if (count == cache.Blocks.Count)
                    cache.CachedExternal = externalData;
                return true;
            }
        }

        public static string ComputeExternalRootHex(string runId, IReadOnlyList<byte[]> blockDigests, int count)
        {
            if (string.IsNullOrEmpty(runId) || blockDigests == null || count <= 0 || count > blockDigests.Count)
                return null;
            var slice = new byte[count][];
            for (int i = 0; i < count; i++)
                slice[i] = blockDigests[i];
            byte[] indexBytes = BuildIndexBytes(runId, slice);
            return ComputeLowerHexSha256(indexBytes);
        }

        private static bool EnsureEncodedUpToLocked(RoomRunState state, ArchiveCache cache, int count)
        {
            if (cache.CannotEncode) return false;
            EnsureRawAndDigestsLocked(cache, cache.Blocks.Count);
            while (cache.Blocks.Count < count)
            {
                var cycle = RoomRunRecordCodec.CaptureCycle(state, cache.Blocks.Count);
                string block = Encode(cycle);
                if (block == null)
                {
                    cache.CannotEncode = true;
                    return false;
                }

                ValidateClosedCycle(Decode(block), cycle.Cycle.Index, cycle.Cycle.Length);
                cache.Blocks.Add(block);
                byte[] raw = Convert.FromBase64String(block);
                cache.RawBlocks.Add(raw);
                cache.BlockDigests.Add(ComputeSha256Bytes(raw));
                cache.CachedExternal = null;
            }
            return true;
        }

        private static void EnsureRawAndDigestsLocked(ArchiveCache cache, int count)
        {
            while (cache.RawBlocks.Count < count)
            {
                byte[] raw = Convert.FromBase64String(cache.Blocks[cache.RawBlocks.Count]);
                cache.RawBlocks.Add(raw);
                cache.BlockDigests.Add(ComputeSha256Bytes(raw));
            }
        }

        internal static void RememberValidatedCycles(RoomRunState state, string[] blocks)
        {
            var cache = new ArchiveCache();
            cache.Blocks.AddRange(blocks);
            Caches.Remove(state);
            Caches.Add(state, cache);
        }

        internal static void RememberValidatedExternalCycles(RoomRunState state, ExternalArchiveData externalData)
        {
            if (state == null || externalData == null) return;
            var cache = new ArchiveCache();
            for (int i = 0; i < externalData.Count; i++)
            {
                byte[] raw = externalData.RawBlocks[i];
                cache.Blocks.Add(Convert.ToBase64String(raw));
                cache.RawBlocks.Add(raw);
                cache.BlockDigests.Add(externalData.BlockDigests[i]);
            }
            cache.CachedExternal = externalData;
            Caches.Remove(state);
            Caches.Add(state, cache);
        }

        public static void AttachExternalData(RoomRunRecord record, ExternalArchiveData data)
        {
            if (record == null || data == null) return;
            ExternalAttachments.Remove(record);
            ExternalAttachments.Add(record, data);
        }

        public static bool TryGetExternalData(RoomRunRecord record, out ExternalArchiveData data)
        {
            data = null;
            if (record == null) return false;
            if (!ExternalAttachments.TryGetValue(record, out ExternalArchiveData attached) || attached == null)
                return false;
            if (!StringComparer.Ordinal.Equals(attached.RunId, record.RunId) ||
                attached.Count != record.ArchivedCycleCount ||
                !StringComparer.OrdinalIgnoreCase.Equals(attached.HistoryRootSha256, record.ArchivedHistoryRootSha256))
                return false;
            data = attached;
            return true;
        }

        public static ExternalArchiveData BuildExternalDataFromInlineBlocks(string runId, string[] blocks)
        {
            if (string.IsNullOrEmpty(runId)) throw new ArgumentException("RunId is required.", nameof(runId));
            if (blocks == null || blocks.Length == 0 || blocks.Length > MaxArchivedCycleCount)
                throw new InvalidDataException("Inline archived cycle blocks are empty or out of range.");
            var rawBlocks = new byte[blocks.Length][];
            var digests = new byte[blocks.Length][];
            for (int i = 0; i < blocks.Length; i++)
            {
                byte[] raw;
                try { raw = Convert.FromBase64String(blocks[i]); }
                catch (Exception error) when (error is FormatException or ArgumentNullException)
                {
                    throw new InvalidDataException($"Archived cycle block {i} is not valid base64.", error);
                }
                rawBlocks[i] = raw;
                digests[i] = ComputeSha256Bytes(raw);
            }
            byte[] indexBytes = BuildIndexBytes(runId, digests);
            byte[] rootBytes = ComputeSha256Bytes(indexBytes);
            return new ExternalArchiveData(
                runId,
                blocks.Length,
                rawBlocks,
                digests,
                indexBytes,
                rootBytes,
                ToLowerHex(rootBytes));
        }

        public static byte[] BuildIndexBytes(string runId, IReadOnlyList<byte[]> blockDigests)
        {
            if (string.IsNullOrEmpty(runId)) throw new ArgumentException("RunId is required.", nameof(runId));
            if (blockDigests == null || blockDigests.Count == 0 || blockDigests.Count > MaxArchivedCycleCount)
                throw new ArgumentOutOfRangeException(nameof(blockDigests));

            using var output = new MemoryStream(32 + runId.Length + blockDigests.Count * 32);
            using (var writer = new BinaryWriter(output, Utf8, leaveOpen: true))
            {
                writer.Write(IndexMagic);
                writer.Write(IndexFormatVersion);
                writer.Write(runId);
                writer.Write(blockDigests.Count);
                for (int i = 0; i < blockDigests.Count; i++)
                {
                    byte[] digest = blockDigests[i];
                    if (digest == null || digest.Length != 32)
                        throw new InvalidDataException($"Block digest {i} must be 32 bytes.");
                    writer.Write(digest);
                }
            }
            return output.ToArray();
        }

        public static bool TryParseIndexBytes(
            byte[] indexBytes,
            string expectedRunId,
            int expectedCount,
            out byte[][] blockDigests)
        {
            blockDigests = null;
            if (indexBytes == null || indexBytes.Length < IndexMagic.Length + 8 ||
                string.IsNullOrEmpty(expectedRunId) || expectedCount <= 0 || expectedCount > MaxArchivedCycleCount)
                return false;
            try
            {
                using var stream = new MemoryStream(indexBytes, writable: false);
                using var reader = new BinaryReader(stream, Utf8);
                byte[] magic = reader.ReadBytes(IndexMagic.Length);
                if (magic.Length != IndexMagic.Length) return false;
                if (!MatchesMagic(magic, LegacyIndexMagic) && !MatchesMagic(magic, DefaultIndexMagic))
                    return false;
                int version = reader.ReadInt32();
                if (version != IndexFormatVersion) return false;
                string runId = reader.ReadString();
                if (!StringComparer.Ordinal.Equals(runId, expectedRunId)) return false;
                int count = reader.ReadInt32();
                if (count != expectedCount) return false;
                long expectedRemaining = (long)count * 32L;
                if (stream.Length - stream.Position != expectedRemaining) return false;

                var digests = new byte[count][];
                for (int i = 0; i < count; i++)
                {
                    byte[] digest = reader.ReadBytes(32);
                    if (digest.Length != 32) return false;
                    digests[i] = digest;
                }
                if (stream.Position != stream.Length) return false;
                blockDigests = digests;
                return true;
            }
            catch (Exception error) when (error is IOException or DecoderFallbackException or ArgumentException)
            {
                return false;
            }
        }

        public static byte[] ComputeSha256Bytes(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(bytes ?? Array.Empty<byte>());
        }

        public static string ComputeLowerHexSha256(byte[] bytes) => ToLowerHex(ComputeSha256Bytes(bytes));

        public static string ToLowerHex(byte[] bytes)
        {
            if (bytes == null) return string.Empty;
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte value = bytes[i];
                chars[i * 2] = LowerHexChars[value >> 4];
                chars[i * 2 + 1] = LowerHexChars[value & 0xF];
            }
            return new string(chars);
        }

        public static bool IsLowerHex64(string value)
        {
            if (value == null || value.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = value[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex) return false;
            }
            return true;
        }

        internal static bool HasValidShape(RoomRunRecord record)
        {
            if (!record.Cyclic || record.ArchivedCycleBlocks == null || record.ArchivedCycleBlocks.Length == 0 ||
                record.ArchivedCycleBlocks.Length > MaxArchivedCycleCount || record.Cycles?.Length != 1 || record.Cycles[0] == null || record.Offers == null ||
                record.Selections == null || record.Opportunities == null)
                return false;

            var tail = record.Cycles[0];
            int archived = record.ArchivedCycleBlocks.Length;
            return tail.Index == archived && tail.Length > 0 && record.Offers.Length <= tail.Length &&
                   record.Selections.Length <= record.Offers.Length &&
                   (long)archived * tail.Length + record.Selections.Length == record.EnteredRoomCount &&
                   record.ArchivedCycleBlocks.All(block => !string.IsNullOrEmpty(block) && block.Length <= MaxBlockBytes * 2);
        }

        internal static bool HasValidExternalShape(RoomRunRecord record)
        {
            if (!record.Cyclic || record.ArchivedCycleBlocks != null ||
                record.ArchivedCycleCount <= 0 || record.ArchivedCycleCount > MaxArchivedCycleCount ||
                !IsLowerHex64(record.ArchivedHistoryRootSha256) ||
                record.Cycles?.Length != 1 || record.Cycles[0] == null || record.Offers == null ||
                record.Selections == null || record.Opportunities == null)
                return false;

            var tail = record.Cycles[0];
            int archived = record.ArchivedCycleCount;
            return tail.Index == archived && tail.Length > 0 && record.Offers.Length <= tail.Length &&
                   record.Selections.Length <= record.Offers.Length &&
                   (long)archived * tail.Length + record.Selections.Length == record.EnteredRoomCount;
        }

        internal static RoomRunRecord Expand(RoomRunRecord record)
        {
            bool isExternal = record.StateSchema == ExternalStateSchema;
            if (isExternal ? !HasValidExternalShape(record) : !HasValidShape(record))
                throw new ArgumentException("The room checkpoint archive is incomplete.");

            var tail = record.Cycles[0];
            var cycles = new List<RoomPlanCycleRecord>();
            var offers = new List<RoomOfferStateRecord>();
            var selections = new List<RoomSelectionStateRecord>();
            var opportunities = new List<RoomOpportunityStateRecord>();
            if (isExternal)
            {
                if (!TryGetExternalData(record, out ExternalArchiveData externalData))
                    throw new ArgumentException("The external room checkpoint archive is not hydrated.");
                for (int i = 0; i < externalData.Count; i++)
                {
                    var cycle = DecodeRaw(externalData.RawBlocks[i]);
                    ValidateClosedCycle(cycle, cycles.Count, tail.Length);
                    cycles.Add(cycle.Cycle);
                    offers.AddRange(cycle.Offers);
                    selections.AddRange(cycle.Selections);
                    opportunities.AddRange(cycle.Opportunities);
                }
            }
            else
            {
                foreach (string block in record.ArchivedCycleBlocks)
                {
                    var cycle = Decode(block);
                    ValidateClosedCycle(cycle, cycles.Count, tail.Length);
                    cycles.Add(cycle.Cycle);
                    offers.AddRange(cycle.Offers);
                    selections.AddRange(cycle.Selections);
                    opportunities.AddRange(cycle.Opportunities);
                }
            }

            cycles.Add(tail);
            offers.AddRange(record.Offers);
            selections.AddRange(record.Selections);
            opportunities.AddRange(record.Opportunities);
            var expanded = record.Copy();
            expanded.StateSchema = RunGenerationIdentity.CurrentStateSchema;
            expanded.ArchivedCycleBlocks = null;
            expanded.ArchivedCycleCount = 0;
            expanded.ArchivedHistoryRootSha256 = null;
            expanded.Cycles = cycles.ToArray();
            expanded.Offers = offers.ToArray();
            expanded.Selections = selections.ToArray();
            expanded.Opportunities = opportunities.ToArray();
            return expanded;
        }

        private static void ValidateClosedCycle(RoomRunCycleCheckpoint checkpoint, int index, int length)
        {
            if (checkpoint.Cycle.Index != index || checkpoint.Cycle.Length != length ||
                checkpoint.Offers.Length != length || checkpoint.Selections.Length != length)
                throw new ArgumentException("An archived cycle does not match the room history.");

            int first = checked(index * length + 1);
            for (int offset = 0; offset < length; offset++)
            {
                int step = first + offset;
                if (checkpoint.Offers[offset].Step != step || checkpoint.Selections[offset].Step != step)
                    throw new ArgumentException("An archived decision does not belong to its cycle.");
            }

            if (checkpoint.Opportunities.Any(row => row.CycleIndex != index || row.Step < first || row.Step - first >= length))
                throw new ArgumentException("An archived opportunity does not belong to its cycle.");
        }

        public static bool TryValidateEncodedBlock(byte[] rawBlock, int expectedIndex, int? expectedLength = null) =>
            TryValidateEncodedBlock(rawBlock, expectedIndex, expectedLength, out _);

        public static bool TryValidateEncodedBlock(
            byte[] rawBlock,
            int expectedIndex,
            int? expectedLength,
            out int cycleLength)
        {
            cycleLength = 0;
            if (rawBlock == null || rawBlock.Length == 0 || rawBlock.Length > MaxBlockBytes)
                return false;
            try
            {
                RoomRunCycleCheckpoint checkpoint = DecodeRaw(rawBlock);
                int length = expectedLength ?? checkpoint.Cycle.Length;
                if (length <= 0)
                    return false;
                ValidateClosedCycle(checkpoint, expectedIndex, length);
                cycleLength = length;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryValidateEncodedBlockBase64(
            string base64Block,
            int expectedIndex,
            int? expectedLength = null)
        {
            if (string.IsNullOrEmpty(base64Block) || base64Block.Length > MaxBlockBytes * 2)
                return false;
            try
            {
                return TryValidateEncodedBlock(
                    Convert.FromBase64String(base64Block),
                    expectedIndex,
                    expectedLength,
                    out _);
            }
            catch
            {
                return false;
            }
        }

        internal static string EncodeWithVersionForTests(RoomRunState state, int cycleIndex, int version)
        {
            var cycle = RoomRunRecordCodec.CaptureCycle(state, cycleIndex);
            return version == LegacyBlockVersion ? EncodeV1(cycle) : EncodeV2(cycle);
        }

        private static string Encode(RoomRunCycleCheckpoint checkpoint) => EncodeV2(checkpoint);

        private static string EncodeV1(RoomRunCycleCheckpoint checkpoint)
        {
            using var bytes = new MemoryStream();
            try
            {
                using var writer = new BinaryWriter(bytes, Utf8, leaveOpen: true);
                writer.Write(LegacyBlockVersion);
                writer.Write(checkpoint.Cycle.Index);
                writer.Write(checkpoint.Cycle.Length);
                writer.Write(checkpoint.Cycle.Fingerprint);
                WriteRows(writer, checkpoint.Cycle.Variants, (w, row) =>
                {
                    w.Write(row.Group);
                    w.Write(row.Variant);
                });
                WriteRows(writer, checkpoint.Cycle.Doors, WriteDoor);
                WriteRows(writer, checkpoint.Offers, WriteOffer);
                WriteRows(writer, checkpoint.Selections, (w, row) =>
                {
                    w.Write(row.Step);
                    w.Write(row.OpportunityId);
                    w.Write(row.RoomEpoch);
                });
                WriteRows(writer, checkpoint.Opportunities, WriteOpportunity);
            }
            catch (EncoderFallbackException)
            {
                return null;
            }

            return CompressBlock(bytes);
        }

        private static string EncodeV2(RoomRunCycleCheckpoint checkpoint)
        {
            var strings = new List<string> { string.Empty };
            var indexMap = new Dictionary<string, uint>(StringComparer.Ordinal) { [string.Empty] = 0 };
            uint Intern(string value)
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                if (indexMap.TryGetValue(value, out uint existing)) return existing;
                uint next = (uint)strings.Count;
                strings.Add(value);
                indexMap.Add(value, next);
                return next;
            }
            void InternNonHexId(string value)
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                if (!IsLowerHex32(value)) Intern(value);
            }

            Intern(checkpoint.Cycle.Fingerprint);
            foreach (var variant in checkpoint.Cycle.Variants)
            {
                Intern(variant.Group);
                Intern(variant.Variant);
            }
            foreach (var door in checkpoint.Cycle.Doors)
            {
                InternNonHexId(door.OpportunityId);
                Intern(door.RuleId);
                Intern(door.GroupId);
                Intern(door.StageId);
                Intern(door.RoomId);
                Intern(door.RewardKey);
                Intern(door.PresentationKey);
                Intern(door.ConditionPolicyKey);
                Intern(door.EntryFeeKey);
            }
            foreach (var offer in checkpoint.Offers)
            {
                foreach (var conditional in offer.AcceptedConditionalIds)
                    InternNonHexId(conditional);
                foreach (var binding in offer.OrdinaryBindings)
                {
                    InternNonHexId(binding.OpportunityId);
                    Intern(binding.RoomId);
                    Intern(binding.PresentationKey);
                }
            }
            foreach (var selection in checkpoint.Selections)
                InternNonHexId(selection.OpportunityId);
            foreach (var opportunity in checkpoint.Opportunities)
            {
                InternNonHexId(opportunity.Id);
                Intern(opportunity.RuleId);
                Intern(opportunity.GroupId);
                Intern(opportunity.RoomId);
            }

            using var bytes = new MemoryStream();
            try
            {
                using var writer = new BinaryWriter(bytes, Utf8, leaveOpen: true);
                writer.Write(BlockVersion);
                WriteVarUInt(writer, (uint)strings.Count);
                for (int i = 0; i < strings.Count; i++)
                {
                    string s = strings[i];
                    if (IsLowerHex32(s))
                    {
                        writer.Write((byte)0);
                        WriteHex16(writer, s);
                    }
                    else
                    {
                        writer.Write((byte)1);
                        writer.Write(s);
                    }
                }

                int cycleIndex = checkpoint.Cycle.Index;
                int cycleLength = checkpoint.Cycle.Length;
                int firstStep = checked(cycleIndex * cycleLength + 1);
                writer.Write(cycleIndex);
                writer.Write(cycleLength);
                WriteVarUInt(writer, indexMap[checkpoint.Cycle.Fingerprint]);

                WriteVarUInt(writer, (uint)checkpoint.Cycle.Variants.Length);
                foreach (var variant in checkpoint.Cycle.Variants)
                {
                    WriteVarUInt(writer, indexMap[variant.Group]);
                    WriteVarUInt(writer, indexMap[variant.Variant]);
                }

                WriteVarUInt(writer, (uint)checkpoint.Cycle.Doors.Length);
                foreach (var door in checkpoint.Cycle.Doors)
                {
                    WriteIdV2(writer, door.OpportunityId, indexMap);
                    WriteVarUInt(writer, indexMap[door.RuleId]);
                    WriteVarUInt(writer, indexMap[door.GroupId]);
                    WriteVarUInt(writer, indexMap[door.StageId]);
                    WriteVarUInt(writer, indexMap[door.RoomId]);
                    WriteVarUInt(writer, indexMap[door.RewardKey]);
                    WriteVarUInt(writer, indexMap[door.PresentationKey]);
                    WriteVarUInt(writer, indexMap[door.ConditionPolicyKey]);
                    WriteVarUInt(writer, indexMap[door.EntryFeeKey]);
                    WriteZigZagInt(writer, checked(door.Step - firstStep));
                    WriteZigZagInt(writer, door.DoorIndex);
                    WriteZigZagInt(writer, door.ConditionalChange);
                    byte flags = (byte)((door.Optional ? 1 : 0) |
                                        (door.SingleDoor ? 2 : 0) |
                                        (door.IsRandomChoice ? 4 : 0));
                    writer.Write(flags);
                }

                WriteVarUInt(writer, (uint)checkpoint.Offers.Length);
                foreach (var offer in checkpoint.Offers)
                {
                    WriteZigZagInt(writer, checked(offer.Step - firstStep));
                    WriteZigZagLong(writer, offer.Sequence);
                    WriteZigZagLong(writer, offer.SourceRoomEpoch);
                    WriteVarUInt(writer, (uint)offer.AcceptedConditionalIds.Length);
                    foreach (var conditional in offer.AcceptedConditionalIds)
                        WriteIdV2(writer, conditional, indexMap);
                    WriteVarUInt(writer, (uint)offer.OrdinaryBindings.Length);
                    foreach (var binding in offer.OrdinaryBindings)
                    {
                        WriteIdV2(writer, binding.OpportunityId, indexMap);
                        WriteVarUInt(writer, indexMap[binding.RoomId]);
                        WriteVarUInt(writer, indexMap[binding.PresentationKey]);
                    }
                }

                WriteVarUInt(writer, (uint)checkpoint.Selections.Length);
                foreach (var selection in checkpoint.Selections)
                {
                    WriteZigZagInt(writer, checked(selection.Step - firstStep));
                    WriteIdV2(writer, selection.OpportunityId, indexMap);
                    WriteZigZagLong(writer, selection.RoomEpoch);
                }

                WriteVarUInt(writer, (uint)checkpoint.Opportunities.Length);
                foreach (var opportunity in checkpoint.Opportunities)
                {
                    WriteIdV2(writer, opportunity.Id, indexMap);
                    WriteVarUInt(writer, indexMap[opportunity.RuleId]);
                    WriteVarUInt(writer, indexMap[opportunity.GroupId]);
                    WriteVarUInt(writer, indexMap[opportunity.RoomId]);
                    WriteZigZagInt(writer, checked(opportunity.CycleIndex - cycleIndex));
                    WriteZigZagInt(writer, checked(opportunity.Step - firstStep));
                    WriteZigZagInt(writer, opportunity.State);
                    writer.Write(opportunity.Optional);
                }
            }
            catch (EncoderFallbackException)
            {
                return null;
            }

            return CompressBlock(bytes);
        }

        private static string CompressBlock(MemoryStream bytes)
        {
            if (bytes.Length > MaxBlockBytes) return null;
            using var compressed = new MemoryStream();
            using (var archive = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                archive.Write(bytes.GetBuffer(), 0, (int)bytes.Length);
            return Convert.ToBase64String(compressed.GetBuffer(), 0, (int)compressed.Length);
        }

        private static RoomRunCycleCheckpoint Decode(string block)
        {
            if (string.IsNullOrEmpty(block))
                throw new ArgumentException("An archived room cycle is empty.");
            byte[] raw;
            try { raw = Convert.FromBase64String(block); }
            catch (FormatException error)
            {
                throw new ArgumentException("An archived room cycle cannot be decoded.", error);
            }
            return DecodeRaw(raw);
        }

        internal static RoomRunCycleCheckpoint DecodeRaw(byte[] raw)
        {
            if (raw == null || raw.Length == 0)
                throw new ArgumentException("An archived room cycle is empty.");
            try
            {
                using var compressed = new MemoryStream(raw, writable: false);
                using var archive = new GZipStream(compressed, CompressionMode.Decompress);
                using var bytes = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = archive.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (bytes.Length + read > MaxBlockBytes)
                        throw new ArgumentException("An archived room cycle is too large.");
                    bytes.Write(buffer, 0, read);
                }

                bytes.Position = 0;
                using var reader = new BinaryReader(bytes, Utf8);
                int version = reader.ReadInt32();
                RoomRunCycleCheckpoint checkpoint = version switch
                {
                    LegacyBlockVersion => DecodeV1(reader),
                    BlockVersion => DecodeV2(reader),
                    _ => throw new ArgumentException("Unsupported room archive block version.")
                };
                if (bytes.Position != bytes.Length)
                    throw new ArgumentException("An archived room cycle has trailing data.");
                return checkpoint;
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException ||
                                          error is FormatException || error is DecoderFallbackException ||
                                          error is OverflowException)
            {
                throw new ArgumentException("An archived room cycle cannot be decoded.", error);
            }
        }

        private static RoomRunCycleCheckpoint DecodeV1(BinaryReader reader) => new()
        {
            Cycle = new RoomPlanCycleRecord
            {
                Index = reader.ReadInt32(),
                Length = reader.ReadInt32(),
                Fingerprint = reader.ReadString(),
                Variants = ReadRows(reader, r => new RoomVariantDecisionRecord
                {
                    Group = r.ReadString(),
                    Variant = r.ReadString()
                }),
                Doors = ReadRows(reader, ReadDoor)
            },
            Offers = ReadRows(reader, ReadOffer),
            Selections = ReadRows(reader, r => new RoomSelectionStateRecord
            {
                Step = r.ReadInt32(),
                OpportunityId = r.ReadString(),
                RoomEpoch = r.ReadInt64()
            }),
            Opportunities = ReadRows(reader, ReadOpportunity)
        };

        private static RoomRunCycleCheckpoint DecodeV2(BinaryReader reader)
        {
            int stringCount = ReadCountV2(reader);
            var stringTable = new string[stringCount];
            for (int i = 0; i < stringCount; i++)
            {
                byte tag = reader.ReadByte();
                if (tag == 0)
                    stringTable[i] = ReadHex16(reader);
                else if (tag == 1)
                    stringTable[i] = reader.ReadString();
                else
                    throw new ArgumentException("Invalid room archive string tag.");
            }

            int cycleIndex = reader.ReadInt32();
            int cycleLength = reader.ReadInt32();
            if (cycleIndex < 0 || cycleLength <= 0)
                throw new ArgumentException("Invalid archived room cycle bounds.");
            int firstStep = checked(cycleIndex * cycleLength + 1);
            string fingerprint = ReadStringRefV2(reader, stringTable);

            int variantCount = ReadCountV2(reader);
            var variants = new RoomVariantDecisionRecord[variantCount];
            for (int i = 0; i < variantCount; i++)
            {
                variants[i] = new RoomVariantDecisionRecord
                {
                    Group = ReadStringRefV2(reader, stringTable),
                    Variant = ReadStringRefV2(reader, stringTable)
                };
            }

            int doorCount = ReadCountV2(reader);
            var doors = new RoomDoorPlanRecord[doorCount];
            for (int i = 0; i < doorCount; i++)
            {
                string opportunityId = ReadIdV2(reader, stringTable);
                string ruleId = ReadStringRefV2(reader, stringTable);
                string groupId = ReadStringRefV2(reader, stringTable);
                string stageId = ReadStringRefV2(reader, stringTable);
                string roomId = ReadStringRefV2(reader, stringTable);
                string rewardKey = ReadStringRefV2(reader, stringTable);
                string presentationKey = ReadStringRefV2(reader, stringTable);
                string conditionPolicyKey = ReadStringRefV2(reader, stringTable);
                string entryFeeKey = ReadStringRefV2(reader, stringTable);
                int step = checked(firstStep + ReadZigZagInt(reader));
                int doorIndex = ReadZigZagInt(reader);
                int conditionalChange = ReadZigZagInt(reader);
                byte flags = reader.ReadByte();
                if ((flags & ~0x07) != 0)
                    throw new ArgumentException("Invalid archived room door flags.");
                doors[i] = new RoomDoorPlanRecord
                {
                    OpportunityId = opportunityId,
                    RuleId = ruleId,
                    GroupId = groupId,
                    StageId = stageId,
                    RoomId = roomId,
                    RewardKey = rewardKey,
                    PresentationKey = presentationKey,
                    ConditionPolicyKey = conditionPolicyKey,
                    EntryFeeKey = entryFeeKey,
                    Step = step,
                    DoorIndex = doorIndex,
                    ConditionalChange = conditionalChange,
                    Optional = (flags & 1) != 0,
                    SingleDoor = (flags & 2) != 0,
                    IsRandomChoice = (flags & 4) != 0
                };
            }

            int offerCount = ReadCountV2(reader);
            var offers = new RoomOfferStateRecord[offerCount];
            for (int i = 0; i < offerCount; i++)
            {
                int step = checked(firstStep + ReadZigZagInt(reader));
                long sequence = ReadZigZagLong(reader);
                long sourceRoomEpoch = ReadZigZagLong(reader);
                int conditionalCount = ReadCountV2(reader);
                var conditionals = new string[conditionalCount];
                for (int c = 0; c < conditionalCount; c++)
                    conditionals[c] = ReadIdV2(reader, stringTable);
                int bindingCount = ReadCountV2(reader);
                var bindings = new RoomOfferBindingRecord[bindingCount];
                for (int b = 0; b < bindingCount; b++)
                {
                    bindings[b] = new RoomOfferBindingRecord
                    {
                        OpportunityId = ReadIdV2(reader, stringTable),
                        RoomId = ReadStringRefV2(reader, stringTable),
                        PresentationKey = ReadStringRefV2(reader, stringTable)
                    };
                }
                offers[i] = new RoomOfferStateRecord
                {
                    Step = step,
                    Sequence = sequence,
                    SourceRoomEpoch = sourceRoomEpoch,
                    AcceptedConditionalIds = conditionals,
                    OrdinaryBindings = bindings
                };
            }

            int selectionCount = ReadCountV2(reader);
            var selections = new RoomSelectionStateRecord[selectionCount];
            for (int i = 0; i < selectionCount; i++)
            {
                selections[i] = new RoomSelectionStateRecord
                {
                    Step = checked(firstStep + ReadZigZagInt(reader)),
                    OpportunityId = ReadIdV2(reader, stringTable),
                    RoomEpoch = ReadZigZagLong(reader)
                };
            }

            int opportunityCount = ReadCountV2(reader);
            var opportunities = new RoomOpportunityStateRecord[opportunityCount];
            for (int i = 0; i < opportunityCount; i++)
            {
                opportunities[i] = new RoomOpportunityStateRecord
                {
                    Id = ReadIdV2(reader, stringTable),
                    RuleId = ReadStringRefV2(reader, stringTable),
                    GroupId = ReadStringRefV2(reader, stringTable),
                    RoomId = ReadStringRefV2(reader, stringTable),
                    CycleIndex = checked(cycleIndex + ReadZigZagInt(reader)),
                    Step = checked(firstStep + ReadZigZagInt(reader)),
                    State = ReadZigZagInt(reader),
                    Optional = reader.ReadBoolean()
                };
            }

            return new RoomRunCycleCheckpoint
            {
                Cycle = new RoomPlanCycleRecord
                {
                    Index = cycleIndex,
                    Length = cycleLength,
                    Fingerprint = fingerprint,
                    Variants = variants,
                    Doors = doors
                },
                Offers = offers,
                Selections = selections,
                Opportunities = opportunities
            };
        }

        private static bool IsLowerHex32(string value)
        {
            if (value == null || value.Length != 32) return false;
            for (int i = 0; i < 32; i++)
            {
                char c = value[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    return false;
            }
            return true;
        }

        private static int HexNibble(char c) => c <= '9' ? c - '0' : c - 'a' + 10;

        private static void WriteHex16(BinaryWriter writer, string hex32)
        {
            for (int i = 0; i < 16; i++)
                writer.Write((byte)((HexNibble(hex32[i * 2]) << 4) | HexNibble(hex32[i * 2 + 1])));
        }

        private static string ReadHex16(BinaryReader reader)
        {
            byte[] raw = reader.ReadBytes(16);
            if (raw.Length != 16) throw new EndOfStreamException("Unexpected end of hex id.");
            var chars = new char[32];
            for (int i = 0; i < 16; i++)
            {
                byte b = raw[i];
                chars[i * 2] = LowerHexChars[b >> 4];
                chars[i * 2 + 1] = LowerHexChars[b & 0x0F];
            }
            return new string(chars);
        }

        private static void WriteIdV2(BinaryWriter writer, string value, Dictionary<string, uint> indexMap)
        {
            if (IsLowerHex32(value))
            {
                writer.Write((byte)0);
                WriteHex16(writer, value);
            }
            else
            {
                writer.Write((byte)1);
                WriteVarUInt(writer, indexMap[value]);
            }
        }

        private static string ReadIdV2(BinaryReader reader, string[] stringTable)
        {
            byte tag = reader.ReadByte();
            if (tag == 0) return ReadHex16(reader);
            if (tag == 1) return ReadStringRefV2(reader, stringTable);
            throw new ArgumentException("Invalid archived room id tag.");
        }

        private static string ReadStringRefV2(BinaryReader reader, string[] stringTable)
        {
            uint index = ReadVarUInt(reader);
            if (index >= (uint)stringTable.Length)
                throw new ArgumentException("Archived room string table index out of range.");
            return stringTable[index];
        }

        private static int ReadCountV2(BinaryReader reader)
        {
            uint count = ReadVarUInt(reader);
            if (count > int.MaxValue || count > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new ArgumentException("An archived room array has an invalid size.");
            return (int)count;
        }

        private static void WriteVarUInt(BinaryWriter writer, uint value)
        {
            while (value >= 0x80u)
            {
                writer.Write((byte)((value & 0x7Fu) | 0x80u));
                value >>= 7;
            }
            writer.Write((byte)value);
        }

        private static uint ReadVarUInt(BinaryReader reader)
        {
            uint result = 0;
            int shift = 0;
            for (int i = 0; i < 5; i++)
            {
                byte b = reader.ReadByte();
                if (i == 4 && (b & 0xF0) != 0)
                    throw new ArgumentException("Archived room varint overflow.");
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new ArgumentException("Archived room varint is too long.");
        }

        private static void WriteVarULong(BinaryWriter writer, ulong value)
        {
            while (value >= 0x80ul)
            {
                writer.Write((byte)((value & 0x7Ful) | 0x80ul));
                value >>= 7;
            }
            writer.Write((byte)value);
        }

        private static ulong ReadVarULong(BinaryReader reader)
        {
            ulong result = 0;
            int shift = 0;
            for (int i = 0; i < 10; i++)
            {
                byte b = reader.ReadByte();
                if (i == 9 && (b & 0xFE) != 0)
                    throw new ArgumentException("Archived room varlong overflow.");
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new ArgumentException("Archived room varlong is too long.");
        }

        private static void WriteZigZagInt(BinaryWriter writer, int value) =>
            WriteVarUInt(writer, (uint)((value << 1) ^ (value >> 31)));

        private static int ReadZigZagInt(BinaryReader reader)
        {
            uint raw = ReadVarUInt(reader);
            return (int)((raw >> 1) ^ (uint)-(int)(raw & 1u));
        }

        private static void WriteZigZagLong(BinaryWriter writer, long value) =>
            WriteVarULong(writer, (ulong)((value << 1) ^ (value >> 63)));

        private static long ReadZigZagLong(BinaryReader reader)
        {
            ulong raw = ReadVarULong(reader);
            return (long)((raw >> 1) ^ (ulong)-(long)(raw & 1ul));
        }

        private static void WriteRows<T>(BinaryWriter writer, T[] rows, Action<BinaryWriter, T> write)
        {
            writer.Write(rows.Length);
            foreach (T row in rows) write(writer, row);
        }

        private static T[] ReadRows<T>(BinaryReader reader, Func<BinaryReader, T> read)
        {
            int count = reader.ReadInt32();
            // Even an empty string occupies one byte. Reject corrupted counts before allocating.
            if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new ArgumentException("An archived room array has an invalid size.");
            var rows = new T[count];
            for (int i = 0; i < count; i++) rows[i] = read(reader);
            return rows;
        }

        private static void WriteDoor(BinaryWriter writer, RoomDoorPlanRecord row)
        {
            writer.Write(row.OpportunityId);
            writer.Write(row.RuleId);
            writer.Write(row.GroupId);
            writer.Write(row.StageId);
            writer.Write(row.RoomId);
            writer.Write(row.RewardKey);
            writer.Write(row.PresentationKey);
            writer.Write(row.ConditionPolicyKey);
            writer.Write(row.EntryFeeKey);
            writer.Write(row.Step);
            writer.Write(row.DoorIndex);
            writer.Write(row.ConditionalChange);
            writer.Write(row.Optional);
            writer.Write(row.SingleDoor);
            writer.Write(row.IsRandomChoice);
        }

        private static RoomDoorPlanRecord ReadDoor(BinaryReader reader) => new()
        {
            OpportunityId = reader.ReadString(),
            RuleId = reader.ReadString(),
            GroupId = reader.ReadString(),
            StageId = reader.ReadString(),
            RoomId = reader.ReadString(),
            RewardKey = reader.ReadString(),
            PresentationKey = reader.ReadString(),
            ConditionPolicyKey = reader.ReadString(),
            EntryFeeKey = reader.ReadString(),
            Step = reader.ReadInt32(),
            DoorIndex = reader.ReadInt32(),
            ConditionalChange = reader.ReadInt32(),
            Optional = reader.ReadBoolean(),
            SingleDoor = reader.ReadBoolean(),
            IsRandomChoice = reader.ReadBoolean()
        };

        private static void WriteOffer(BinaryWriter writer, RoomOfferStateRecord row)
        {
            writer.Write(row.Step);
            writer.Write(row.Sequence);
            writer.Write(row.SourceRoomEpoch);
            WriteRows(writer, row.AcceptedConditionalIds, (w, id) => w.Write(id));
            WriteRows(writer, row.OrdinaryBindings, (w, binding) =>
            {
                w.Write(binding.OpportunityId);
                w.Write(binding.RoomId);
                w.Write(binding.PresentationKey);
            });
        }

        private static RoomOfferStateRecord ReadOffer(BinaryReader reader) => new()
        {
            Step = reader.ReadInt32(),
            Sequence = reader.ReadInt64(),
            SourceRoomEpoch = reader.ReadInt64(),
            AcceptedConditionalIds = ReadRows(reader, r => r.ReadString()),
            OrdinaryBindings = ReadRows(reader, r => new RoomOfferBindingRecord
            {
                OpportunityId = r.ReadString(),
                RoomId = r.ReadString(),
                PresentationKey = r.ReadString()
            })
        };

        private static void WriteOpportunity(BinaryWriter writer, RoomOpportunityStateRecord row)
        {
            writer.Write(row.Id);
            writer.Write(row.RuleId);
            writer.Write(row.GroupId);
            writer.Write(row.RoomId);
            writer.Write(row.CycleIndex);
            writer.Write(row.Step);
            writer.Write(row.State);
            writer.Write(row.Optional);
        }

        private static RoomOpportunityStateRecord ReadOpportunity(BinaryReader reader) => new()
        {
            Id = reader.ReadString(),
            RuleId = reader.ReadString(),
            GroupId = reader.ReadString(),
            RoomId = reader.ReadString(),
            CycleIndex = reader.ReadInt32(),
            Step = reader.ReadInt32(),
            State = reader.ReadInt32(),
            Optional = reader.ReadBoolean()
        };
    }
}
