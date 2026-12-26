using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    public sealed class RoomModeContextStage
    {
        public StageId Id { get; }
        public string DisplayName { get; }
        public string GameplayContextKey { get; }
        public RoomModeContextStage(StageId id, string displayName, string gameplayContextKey)
        {
            if (!id.IsValid || string.IsNullOrWhiteSpace(gameplayContextKey)) throw new ArgumentException("A context stage needs identity and gameplay context.");
            Id = id; DisplayName = displayName ?? string.Empty; GameplayContextKey = gameplayContextKey;
        }
    }

    public sealed class RoomModeDefinition
    {
        public GameModeId Id { get; }
        public string FlowPolicyKey { get; }
        public string FlowPolicyRevision { get; }
        public GenerationProfileId? ProfileId { get; }
        public IReadOnlyList<GenerationProfileId> ShortProfileIds { get; }
        public IEnumerable<GenerationProfileId> ProfileIds => ProfileId.HasValue ? ShortProfileIds.Prepend(ProfileId.Value) : ShortProfileIds;
        public bool OwnsProfile(GenerationProfileId profile) => ProfileId == profile || ShortProfileIds.Contains(profile);
        public string DisplayName { get; }
        public string NameKey { get; }
        public string MenuGroup { get; }
        public string AnalyticsKey { get; }
        public IReadOnlyDictionary<string, RoomId> Entries { get; }
        public IReadOnlyDictionary<string, StageId> EntryStages { get; }
        public IReadOnlyDictionary<StageId, RoomModeContextStage> ContextStages { get; }
        public RoomTagQuery TimedRooms { get; }
        public IReadOnlyList<RoomPhase> TimedPhases { get; }
        public string GameplayFingerprint { get; }

        public RoomModeDefinition(GameModeId id, string flowPolicyKey, string revision, GenerationProfileId? profileId,
            string displayName, string nameKey, string menuGroup, string analyticsKey,
            IReadOnlyDictionary<string, RoomId> entries, RoomTagQuery timedRooms, IEnumerable<RoomPhase> timedPhases,
            IEnumerable<RoomModeContextStage> contextStages = null, IReadOnlyDictionary<string, StageId> entryStages = null,
            IEnumerable<GenerationProfileId> shortProfiles = null)
        {
            if (!id.IsValid || string.IsNullOrWhiteSpace(flowPolicyKey) || string.IsNullOrWhiteSpace(revision) || profileId.HasValue && !profileId.Value.IsValid)
                throw new ArgumentException("A mode requires resolved identity, flow policy and revision.");
            var bindings = (entries ?? throw new ArgumentNullException(nameof(entries))).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            if (bindings.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || !pair.Value.IsValid)) throw new ArgumentException("Invalid mode entry binding.");
            var phases = (timedPhases ?? throw new ArgumentNullException(nameof(timedPhases))).Distinct().OrderBy(value => value).ToArray();
            if (phases.Any(value => !Enum.IsDefined(typeof(RoomPhase), value))) throw new ArgumentException("Unknown timed phase.");
            Id = id; FlowPolicyKey = flowPolicyKey; FlowPolicyRevision = revision; ProfileId = profileId;
            var shorter = (shortProfiles ?? Array.Empty<GenerationProfileId>()).OrderBy(value => value).ToArray();
            if (shorter.Length > 0 && !profileId.HasValue || shorter.Any(value => !value.IsValid || value == profileId) || shorter.Distinct().Count() != shorter.Length)
                throw new ArgumentException("Short routes require a default profile and distinct valid identities.");
            ShortProfileIds = Array.AsReadOnly(shorter);
            DisplayName = displayName ?? string.Empty; NameKey = nameKey ?? string.Empty; MenuGroup = menuGroup ?? string.Empty; AnalyticsKey = analyticsKey ?? string.Empty;
            Entries = new ReadOnlyDictionary<string, RoomId>(bindings);
            var stages = (contextStages ?? Array.Empty<RoomModeContextStage>()).ToArray();
            if (stages.Any(stage => stage == null) || stages.Select(stage => stage.Id).Distinct().Count() != stages.Length)
                throw new ArgumentException("Mode context stage identities must be non-null and unique.");
            ContextStages = new ReadOnlyDictionary<StageId, RoomModeContextStage>(stages.ToDictionary(stage => stage.Id));
            var entryStageMap = (entryStages ?? new Dictionary<string, StageId>()).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            if (entryStageMap.Any(pair => !bindings.ContainsKey(pair.Key) || !pair.Value.IsValid))
                throw new ArgumentException("An entry stage requires an existing entry and a resolved stage identity.");
            EntryStages = new ReadOnlyDictionary<string, StageId>(entryStageMap);
            TimedRooms = timedRooms ?? throw new ArgumentNullException(nameof(timedRooms));
            TimedPhases = Array.AsReadOnly(phases);
            GameplayFingerprint = Fingerprint();
        }

        public RoomId GetEntry(string role) => Entries.TryGetValue(role, out RoomId room) ? room :
            throw new KeyNotFoundException("Mode has no entry for role " + role);

        public StageId? GetEntryStage(string role)
        {
            if (!Entries.ContainsKey(role)) throw new KeyNotFoundException("Mode has no entry for role " + role);
            return EntryStages.TryGetValue(role, out var stage) ? stage : (StageId?)null;
        }

        public bool CountsGameplayTime(RoomContext context)
        {
            if (context == null || !context.HasActiveRun || context.ModeId != Id) return false;
            bool phaseMatched = false;
            for (int i = 0; i < TimedPhases.Count; i++)
            {
                if (TimedPhases[i] == context.Phase)
                {
                    phaseMatched = true;
                    break;
                }
            }
            return phaseMatched && TimedRooms.Matches(context.Tags);
        }

        private string Fingerprint()
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write("pob.room-mode/v1"); writer.Write(Id.Value); writer.Write(FlowPolicyKey); writer.Write(FlowPolicyRevision);
                writer.Write(ProfileId?.Value ?? string.Empty); writer.Write(Entries.Count);
                // Starting options do not retire a committed run using an unchanged selected profile.
                // The session fingerprints that profile; resume separately verifies its mode ownership.
                foreach (var pair in Entries.OrderBy(value => value.Key, StringComparer.Ordinal)) { writer.Write(pair.Key); writer.Write(pair.Value.Value); }
                writer.Write(ContextStages.Count);
                foreach (var pair in ContextStages.OrderBy(pair => pair.Key))
                { writer.Write(pair.Key.Value); writer.Write(pair.Value.GameplayContextKey); }
                writer.Write(EntryStages.Count);
                foreach (var pair in EntryStages.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                { writer.Write(pair.Key); writer.Write(pair.Value.Value); }
                foreach (var tags in new[] { TimedRooms.All, TimedRooms.Any, TimedRooms.None })
                {
                    writer.Write(tags.Count);
                    foreach (var tag in tags) writer.Write(tag.Value);
                }
                writer.Write(TimedPhases.Count);
                foreach (var phase in TimedPhases) writer.Write((int)phase);
            }
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(stream.ToArray()).Select(value => value.ToString("x2")));
        }
    }
}
