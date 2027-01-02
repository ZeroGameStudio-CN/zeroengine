using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.Recovery
{
    /// <summary>
    /// Strict dependency barrier stages for mid-run reconnect and late-join recovery.
    /// Stage 0 (SessionMetaAndRoute) always completes before Stage 1 (RoomCommit),
    /// preventing room-apply crashes when the host has advanced since the peer disconnected.
    /// </summary>
    public enum RecoveryPipelineStage : byte
    {
        SessionMetaAndRoute = 0,
        RoomCommit = 1,
        RoomStateBaseline = 2,
        PlayerState = 3,
        PostRestoreCatchup = 4
    }

    public sealed class RecoveryPipelineContext
    {
        public RecoveryPipelineContext(
            SessionId sessionId,
            uint stateEpoch,
            string playerId,
            int seatIndex,
            ulong barrierSequence)
        {
            if (sessionId.IsEmpty)
                throw new ArgumentException("Session id is required.", nameof(sessionId));
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (string.IsNullOrWhiteSpace(playerId))
                throw new ArgumentException("Player id is required.", nameof(playerId));
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));

            SessionId = sessionId;
            StateEpoch = stateEpoch;
            PlayerId = playerId.Trim();
            SeatIndex = seatIndex;
            BarrierSequence = barrierSequence;
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public string PlayerId { get; }
        public int SeatIndex { get; }
        public ulong BarrierSequence { get; }
    }

    public sealed class RecoverySectionEnvelope
    {
        public const int MaxSectionIdLength = 128;

        public RecoverySectionEnvelope(
            string sectionId,
            RecoveryPipelineStage stage,
            int schemaVersion,
            byte[] payload,
            bool isRequired = true)
        {
            if (string.IsNullOrWhiteSpace(sectionId))
                throw new ArgumentException("Section id is required.", nameof(sectionId));
            string trimmed = sectionId.Trim();
            if (trimmed.Length > MaxSectionIdLength)
                throw new ArgumentOutOfRangeException(nameof(sectionId));
            if (stage > RecoveryPipelineStage.PostRestoreCatchup)
                throw new ArgumentOutOfRangeException(nameof(stage));
            if (schemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(schemaVersion));

            SectionId = trimmed;
            Stage = stage;
            SchemaVersion = schemaVersion;
            IsRequired = isRequired;
            _payload = payload == null || payload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])payload.Clone();
        }

        private readonly byte[] _payload;

        public string SectionId { get; }
        public RecoveryPipelineStage Stage { get; }
        public int SchemaVersion { get; }
        public bool IsRequired { get; }
        public int PayloadLength => _payload.Length;

        public byte[] CopyPayload() =>
            _payload.Length == 0 ? Array.Empty<byte>() : (byte[])_payload.Clone();
    }

    public readonly struct RecoveryStageResult
    {
        private RecoveryStageResult(bool succeeded, string error)
        {
            Succeeded = succeeded;
            Error = error ?? string.Empty;
        }

        public bool Succeeded { get; }
        public string Error { get; }

        public static RecoveryStageResult Ok() => new RecoveryStageResult(true, string.Empty);
        public static RecoveryStageResult Fail(string error) =>
            new RecoveryStageResult(false, string.IsNullOrWhiteSpace(error) ? "recovery.stage_failed" : error);
    }

    public interface IRecoverySnapshotParticipant
    {
        string SectionId { get; }
        RecoveryPipelineStage Stage { get; }
        int OrderInStage { get; }
        int SchemaVersion { get; }
        bool IsRequired { get; }
        byte[] CaptureSection(RecoveryPipelineContext context);
        Task<RecoveryStageResult> RestoreSectionAsync(
            RecoveryPipelineContext context,
            RecoverySectionEnvelope envelope,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Convenience marker interface for room-scoped state participants (shops, props, timers,
    /// encounters, minigames) that always restore in <see cref="RecoveryPipelineStage.RoomStateBaseline"/>.
    /// </summary>
    public interface IRoomStateSnapshotParticipant : IRecoverySnapshotParticipant
    {
    }

    public sealed class OrderedRecoveryResult
    {
        public OrderedRecoveryResult(
            bool succeeded,
            IReadOnlyList<string> appliedSections,
            IReadOnlyList<string> skippedUnknownSections,
            RecoveryPipelineStage? failedStage = null,
            string failedSectionId = "",
            string error = "")
        {
            Succeeded = succeeded;
            AppliedSections = appliedSections ?? Array.Empty<string>();
            SkippedUnknownSections = skippedUnknownSections ?? Array.Empty<string>();
            FailedStage = failedStage;
            FailedSectionId = failedSectionId ?? string.Empty;
            Error = error ?? string.Empty;
        }

        public bool Succeeded { get; }
        public IReadOnlyList<string> AppliedSections { get; }
        public IReadOnlyList<string> SkippedUnknownSections { get; }
        public RecoveryPipelineStage? FailedStage { get; }
        public string FailedSectionId { get; }
        public string Error { get; }
    }

    /// <summary>
    /// Deterministic length-prefixed binary codec for multi-section recovery bundles.
    /// Validates magic header, section count cap, byte length bounds, and SHA-256 checksum
    /// before exposing decoded sections.
    /// </summary>
    public static class RecoverySectionEnvelopeCodec
    {
        public const uint Magic = 0x4352455Au; // "ZERC"
        public const ushort FormatVersion = 1;
        public const int MaxSections = 64;
        private const int Sha256DigestBytes = 32;

        public static byte[] Encode(IReadOnlyList<RecoverySectionEnvelope> sections)
        {
            if (sections == null)
                throw new ArgumentNullException(nameof(sections));
            if (sections.Count > MaxSections)
                throw new ArgumentOutOfRangeException(nameof(sections), "Section count exceeds limit.");

            byte[] body;
            using (var ms = new MemoryStream())
            using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write((ushort)sections.Count);

                for (int i = 0; i < sections.Count; i++)
                {
                    RecoverySectionEnvelope section = sections[i];
                    if (section == null)
                        throw new ArgumentException("Recovery section cannot be null.", nameof(sections));

                    byte[] idBytes = Encoding.UTF8.GetBytes(section.SectionId);
                    byte[] payload = section.CopyPayload();
                    writer.Write((ushort)idBytes.Length);
                    writer.Write(idBytes);
                    writer.Write((byte)section.Stage);
                    writer.Write(section.IsRequired ? (byte)1 : (byte)0);
                    writer.Write(section.SchemaVersion);
                    writer.Write(payload.Length);
                    if (payload.Length > 0)
                        writer.Write(payload);
                }

                writer.Flush();
                body = ms.ToArray();
            }

            if (body.Length + Sha256DigestBytes > RecoverySnapshotManifest.MaximumPayloadBytes)
                throw new InvalidOperationException("Encoded recovery bundle exceeds maximum payload size.");

            string hex = MultiplayerHash.ComputeSha256Hex(body);
            byte[] digest = HexToBytes(hex);
            var output = new byte[body.Length + Sha256DigestBytes];
            Buffer.BlockCopy(body, 0, output, 0, body.Length);
            Buffer.BlockCopy(digest, 0, output, body.Length, Sha256DigestBytes);
            return output;
        }

        public static bool TryDecode(
            byte[] encoded,
            out RecoverySectionEnvelope[] sections,
            out string error)
        {
            sections = null;
            if (!TryExtractVerifiedBody(encoded, out byte[] body, out error))
                return false;

            try
            {
                using (var ms = new MemoryStream(body, writable: false))
                using (var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
                {
                    if (!TryReadHeader(reader, out ushort count, out error))
                        return false;

                    var decoded = new RecoverySectionEnvelope[count];
                    var seenIds = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < count; i++)
                    {
                        if (!TryReadSection(ms, reader, seenIds, out decoded[i], out error))
                            return false;
                    }

                    if (ms.Position != ms.Length)
                    {
                        error = "recovery_codec.trailing_bytes";
                        return false;
                    }

                    sections = decoded;
                    return true;
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException || ex is ArgumentException)
            {
                error = "recovery_codec.corrupt_stream";
                return false;
            }
        }

        private static bool TryExtractVerifiedBody(byte[] encoded, out byte[] body, out string error)
        {
            body = null;
            error = string.Empty;
            if (encoded == null ||
                encoded.Length < 8 + Sha256DigestBytes ||
                encoded.Length > RecoverySnapshotManifest.MaximumPayloadBytes)
            {
                error = "recovery_codec.invalid_length";
                return false;
            }

            int bodyLength = encoded.Length - Sha256DigestBytes;
            body = new byte[bodyLength];
            Buffer.BlockCopy(encoded, 0, body, 0, bodyLength);
            byte[] actualDigest = HexToBytes(MultiplayerHash.ComputeSha256Hex(body));
            for (int i = 0; i < Sha256DigestBytes; i++)
            {
                if (actualDigest[i] != encoded[bodyLength + i])
                {
                    body = null;
                    error = "recovery_codec.checksum_mismatch";
                    return false;
                }
            }

            return true;
        }

        private static bool TryReadHeader(BinaryReader reader, out ushort count, out string error)
        {
            count = 0;
            error = string.Empty;
            if (reader.ReadUInt32() != Magic)
            {
                error = "recovery_codec.bad_magic";
                return false;
            }

            ushort formatVersion = reader.ReadUInt16();
            if (formatVersion != FormatVersion)
            {
                error = $"recovery_codec.unsupported_format:{formatVersion}";
                return false;
            }

            count = reader.ReadUInt16();
            if (count > MaxSections)
            {
                error = "recovery_codec.too_many_sections";
                return false;
            }

            return true;
        }

        private static bool TryReadSection(
            MemoryStream ms,
            BinaryReader reader,
            HashSet<string> seenIds,
            out RecoverySectionEnvelope envelope,
            out string error)
        {
            envelope = null;
            error = string.Empty;
            ushort idLen = reader.ReadUInt16();
            if (idLen == 0 || idLen > RecoverySectionEnvelope.MaxSectionIdLength * 4 || ms.Position + idLen > ms.Length)
            {
                error = "recovery_codec.invalid_section_id";
                return false;
            }

            string rawSectionId = Encoding.UTF8.GetString(reader.ReadBytes(idLen));
            string sectionId = rawSectionId.Trim();
            if (string.IsNullOrWhiteSpace(sectionId) || sectionId.Length > RecoverySectionEnvelope.MaxSectionIdLength)
            {
                error = "recovery_codec.invalid_section_id";
                return false;
            }
            byte stageByte = reader.ReadByte();
            byte requiredByte = reader.ReadByte();
            int schemaVersion = reader.ReadInt32();
            int payloadLen = reader.ReadInt32();

            if (stageByte > (byte)RecoveryPipelineStage.PostRestoreCatchup ||
                schemaVersion <= 0 ||
                payloadLen < 0 ||
                ms.Position + payloadLen > ms.Length)
            {
                error = "recovery_codec.invalid_section_header";
                return false;
            }

            if (!seenIds.Add(sectionId))
            {
                error = $"recovery_codec.duplicate_section:{sectionId}";
                return false;
            }

            byte[] payload = payloadLen == 0 ? Array.Empty<byte>() : reader.ReadBytes(payloadLen);
            envelope = new RecoverySectionEnvelope(
                sectionId,
                (RecoveryPipelineStage)stageByte,
                schemaVersion,
                payload,
                requiredByte != 0);
            return true;
        }

        private static byte[] HexToBytes(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)((ParseHexNibble(hex[i * 2]) << 4) | ParseHexNibble(hex[i * 2 + 1]));
            }
            return bytes;
        }

        private static int ParseHexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return c - 'A' + 10;
        }
    }

    /// <summary>
    /// Orchestrates ordered snapshot capture and strict stage-barrier restoration across
    /// registered <see cref="IRecoverySnapshotParticipant"/> modules.
    /// </summary>
    public sealed class OrderedRecoveryPipeline
    {
        private readonly Dictionary<string, IRecoverySnapshotParticipant> _participants =
            new Dictionary<string, IRecoverySnapshotParticipant>(StringComparer.Ordinal);

        public int ParticipantCount => _participants.Count;

        public void RegisterParticipant(IRecoverySnapshotParticipant participant)
        {
            if (participant == null)
                throw new ArgumentNullException(nameof(participant));
            if (string.IsNullOrWhiteSpace(participant.SectionId))
                throw new ArgumentException("Participant section id is required.", nameof(participant));
            if (participant.Stage > RecoveryPipelineStage.PostRestoreCatchup)
                throw new ArgumentOutOfRangeException(nameof(participant), "Participant stage is invalid.");
            if (participant is IRoomStateSnapshotParticipant && participant.Stage != RecoveryPipelineStage.RoomStateBaseline)
                throw new ArgumentException("IRoomStateSnapshotParticipant must declare RecoveryPipelineStage.RoomStateBaseline.", nameof(participant));
            if (participant.SchemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(participant), "Participant schema version must be positive.");
            if (_participants.Count >= RecoverySectionEnvelopeCodec.MaxSections)
                throw new InvalidOperationException($"Recovery participant count exceeds limit ({RecoverySectionEnvelopeCodec.MaxSections}).");

            string key = participant.SectionId.Trim();
            if (_participants.ContainsKey(key))
                throw new InvalidOperationException($"Duplicate recovery participant section id '{key}'.");

            _participants.Add(key, participant);
        }

        public bool UnregisterParticipant(string sectionId)
        {
            if (string.IsNullOrWhiteSpace(sectionId))
                return false;
            return _participants.Remove(sectionId.Trim());
        }

        public RecoverySectionEnvelope[] CaptureSections(RecoveryPipelineContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            List<IRecoverySnapshotParticipant> ordered = GetSortedParticipants();
            var envelopes = new List<RecoverySectionEnvelope>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++)
            {
                IRecoverySnapshotParticipant p = ordered[i];
                byte[] payload = p.CaptureSection(context);
                if (payload == null)
                {
                    if (p.IsRequired)
                        throw new InvalidOperationException($"Required recovery participant '{p.SectionId}' returned a null payload.");
                    continue;
                }

                envelopes.Add(new RecoverySectionEnvelope(
                    p.SectionId,
                    p.Stage,
                    p.SchemaVersion,
                    payload,
                    p.IsRequired));
            }
            return envelopes.ToArray();
        }

        public byte[] CaptureEncodedBundle(RecoveryPipelineContext context)
        {
            return RecoverySectionEnvelopeCodec.Encode(CaptureSections(context));
        }

        public async Task<OrderedRecoveryResult> RestoreEncodedBundleAsync(
            RecoveryPipelineContext context,
            byte[] encodedBundle,
            CancellationToken cancellationToken = default)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            if (!RecoverySectionEnvelopeCodec.TryDecode(encodedBundle, out RecoverySectionEnvelope[] sections, out string decodeError))
            {
                return new OrderedRecoveryResult(
                    succeeded: false,
                    appliedSections: Array.Empty<string>(),
                    skippedUnknownSections: Array.Empty<string>(),
                    failedStage: RecoveryPipelineStage.SessionMetaAndRoute,
                    failedSectionId: string.Empty,
                    error: decodeError);
            }

            return await RestoreSectionsAsync(context, sections, cancellationToken).ConfigureAwait(false);
        }

        public async Task<OrderedRecoveryResult> RestoreSectionsAsync(
            RecoveryPipelineContext context,
            IReadOnlyList<RecoverySectionEnvelope> sections,
            CancellationToken cancellationToken = default)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            if (sections == null)
                throw new ArgumentNullException(nameof(sections));

            var byId = new Dictionary<string, RecoverySectionEnvelope>(StringComparer.Ordinal);
            var skippedUnknown = new List<string>();
            for (int i = 0; i < sections.Count; i++)
            {
                RecoverySectionEnvelope env = sections[i];
                if (env == null)
                    continue;

                if (byId.ContainsKey(env.SectionId))
                {
                    return new OrderedRecoveryResult(
                        false,
                        Array.Empty<string>(),
                        skippedUnknown,
                        env.Stage,
                        env.SectionId,
                        "recovery.duplicate_section");
                }

                byId[env.SectionId] = env;
                if (!_participants.ContainsKey(env.SectionId))
                {
                    if (env.IsRequired)
                    {
                        return new OrderedRecoveryResult(
                            false,
                            Array.Empty<string>(),
                            skippedUnknown,
                            env.Stage,
                            env.SectionId,
                            $"recovery.missing_required_participant:{env.SectionId}");
                    }
                    skippedUnknown.Add(env.SectionId);
                }
            }

            List<IRecoverySnapshotParticipant> ordered = GetSortedParticipants();

            // Pre-validate bundle completeness and stage alignment before executing Stage 0
            // so incomplete/mismatched bundles fail closed with zero side effects.
            for (int i = 0; i < ordered.Count; i++)
            {
                IRecoverySnapshotParticipant participant = ordered[i];
                string key = participant.SectionId.Trim();
                if (!byId.TryGetValue(key, out RecoverySectionEnvelope envelope))
                {
                    if (participant.IsRequired)
                    {
                        return new OrderedRecoveryResult(
                            false,
                            Array.Empty<string>(),
                            skippedUnknown,
                            participant.Stage,
                            key,
                            $"recovery.missing_required_section:{key}");
                    }
                    continue;
                }

                if (envelope.Stage != participant.Stage)
                {
                    return new OrderedRecoveryResult(
                        false,
                        Array.Empty<string>(),
                        skippedUnknown,
                        participant.Stage,
                        key,
                        $"recovery.stage_mismatch:{envelope.Stage}!={participant.Stage}");
                }
            }

            var applied = new List<string>(ordered.Count);

            for (int stageValue = 0; stageValue <= (int)RecoveryPipelineStage.PostRestoreCatchup; stageValue++)
            {
                var currentStage = (RecoveryPipelineStage)stageValue;
                for (int i = 0; i < ordered.Count; i++)
                {
                    IRecoverySnapshotParticipant participant = ordered[i];
                    if (participant.Stage != currentStage)
                        continue;

                    cancellationToken.ThrowIfCancellationRequested();

                    string key = participant.SectionId.Trim();
                    if (!byId.TryGetValue(key, out RecoverySectionEnvelope envelope))
                        continue;

                    RecoveryStageResult stepResult = await participant
                        .RestoreSectionAsync(context, envelope, cancellationToken)
                        .ConfigureAwait(false);

                    if (!stepResult.Succeeded)
                    {
                        return new OrderedRecoveryResult(
                            false,
                            applied,
                            skippedUnknown,
                            currentStage,
                            key,
                            stepResult.Error);
                    }

                    applied.Add(key);
                }
            }

            return new OrderedRecoveryResult(true, applied, skippedUnknown);
        }

        private List<IRecoverySnapshotParticipant> GetSortedParticipants()
        {
            var list = new List<IRecoverySnapshotParticipant>(_participants.Values);
            list.Sort((a, b) =>
            {
                int stageCmp = ((int)a.Stage).CompareTo((int)b.Stage);
                if (stageCmp != 0) return stageCmp;
                int orderCmp = a.OrderInStage.CompareTo(b.OrderInStage);
                if (orderCmp != 0) return orderCmp;
                return StringComparer.Ordinal.Compare(a.SectionId, b.SectionId);
            });
            return list;
        }
    }
}
