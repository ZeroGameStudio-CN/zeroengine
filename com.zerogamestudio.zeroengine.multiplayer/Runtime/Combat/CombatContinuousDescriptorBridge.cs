using System;
using System.Collections.Generic;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.MultiPart;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Multiplayer.Combat
{
    /// <summary>
    /// Globally unique replicated beam key scoped by <see cref="OwnerLifetime"/> so concurrent Bosses
    /// with independent per-rig CastId counters never overwrite or terminate each other's beams.
    /// </summary>
    public readonly struct ReplicatedBeamKey : IEquatable<ReplicatedBeamKey>
    {
        public readonly CombatActorLifetime OwnerLifetime;
        public readonly uint CastId;
        public readonly byte AxisId;
        public readonly uint Generation;

        public ReplicatedBeamKey(CombatActorLifetime ownerLifetime, uint castId, byte axisId, uint generation)
        {
            OwnerLifetime = ownerLifetime;
            CastId = castId;
            AxisId = axisId;
            Generation = generation;
        }

        public bool IsValid => OwnerLifetime.IsValid && CastId != 0u && Generation != 0u;

        public bool Equals(ReplicatedBeamKey other) =>
            OwnerLifetime == other.OwnerLifetime &&
            CastId == other.CastId &&
            AxisId == other.AxisId &&
            Generation == other.Generation;

        public override bool Equals(object obj) => obj is ReplicatedBeamKey other && Equals(other);

        public override int GetHashCode() => unchecked(
            (OwnerLifetime.GetHashCode() * 397) ^
            ((int)CastId * 31) ^
            ((int)Generation * 17) ^
            AxisId);
    }

    public enum ReplicatedBeamApplyKind : byte
    {
        Ignored = 0,
        Spawned = 1,
        Updated = 2,
        LateJoinRestored = 3,
        Ended = 4
    }

    public readonly struct ReplicatedBeamReconcileEntry
    {
        public readonly ReplicatedBeamKey Key;
        public readonly ReplicatedBeamApplyKind Kind;
        public readonly BeamStateSnapshot Snapshot;

        public ReplicatedBeamReconcileEntry(ReplicatedBeamKey key, ReplicatedBeamApplyKind kind, BeamStateSnapshot snapshot)
        {
            Key = key;
            Kind = kind;
            Snapshot = snapshot;
        }
    }

    /// <summary>
    /// Client-side epoch/revision/generation-fenced continuous beam mirror supporting:
    /// - Owner-scoped keys (multi-Boss safe)
    /// - Sequenced late-join baseline reconciliation (never deleting newer updates or tombstoning unseen future casts)
    /// - Revision-checked End tombstones (out-of-order stale End cannot kill a newer active beam)
    /// - Owner-lifetime termination fencing (recycled entities cannot be killed or resurrected by stale packets)
    /// - Host authoritative clipped-length resolution.
    /// </summary>
    public sealed class ReplicatedBeamMirror
    {
        private readonly struct Tombstone
        {
            public readonly uint Epoch;
            public readonly uint Revision;

            public Tombstone(uint epoch, uint revision)
            {
                Epoch = epoch;
                Revision = revision;
            }
        }

        private readonly struct OwnerTerminationRecord
        {
            public readonly uint Epoch;
            public readonly uint Generation;

            public OwnerTerminationRecord(uint epoch, uint generation)
            {
                Epoch = epoch;
                Generation = generation;
            }
        }

        private readonly Dictionary<ReplicatedBeamKey, BeamStateSnapshot> activeBeams = new();
        private readonly Dictionary<ReplicatedBeamKey, Tombstone> endedTombstones = new();
        private readonly Dictionary<CombatActorId, OwnerTerminationRecord> terminatedOwners = new();
        private readonly List<ReplicatedBeamKey> scratchKeys = new(16);

        private uint lastBaselineSequence;

        public uint CurrentEpoch { get; private set; }
        public int ActiveCount => activeBeams.Count;
        public IReadOnlyDictionary<ReplicatedBeamKey, BeamStateSnapshot> ActiveBeams => activeBeams;

        public void Reset(uint nextEpoch = 0u)
        {
            activeBeams.Clear();
            endedTombstones.Clear();
            terminatedOwners.Clear();
            lastBaselineSequence = 0u;
            CurrentEpoch = nextEpoch;
        }

        /// <summary>
        /// Clears all active beams at or before <paramref name="clearSequence"/> while preserving and advancing
        /// the monotonic <see cref="lastBaselineSequence"/> watermark so delayed unreliable packets older than
        /// <paramref name="clearSequence"/> can never resurrect ghost beams.
        /// </summary>
        public void ClearAtSequence(uint epoch, uint clearSequence, List<ReplicatedBeamReconcileEntry> outChanges = null)
        {
            if (epoch == 0u || clearSequence == 0u)
            {
                outChanges?.Clear();
                return;
            }

            ApplyBaseline(epoch, clearSequence, Array.Empty<BeamStateSnapshot>(), outChanges);
        }

        public ReplicatedBeamApplyKind ApplySnapshot(in BeamStateSnapshot incoming) =>
            ApplySnapshotInternal(incoming, fromVerifiedBaseline: false);

        private ReplicatedBeamApplyKind ApplySnapshotInternal(in BeamStateSnapshot incoming, bool fromVerifiedBaseline)
        {
            if (!incoming.IsValid) return ReplicatedBeamApplyKind.Ignored;

            if (!TryAdvanceEpoch(incoming.Epoch))
                return ReplicatedBeamApplyKind.Ignored;

            if (IsOwnerGenerationTerminated(incoming.OwnerLifetime, incoming.Epoch))
                return ReplicatedBeamApplyKind.Ignored;

            // Once a sequenced baseline has been established in this epoch, require every incremental delta
            // to carry a non-zero AuthoritativeSequence strictly newer than lastBaselineSequence so
            // delayed or unsequenced (0) packets can never bypass baseline reconciliation or resurrect pruned beams.
            if (!fromVerifiedBaseline &&
                lastBaselineSequence != 0u &&
                incoming.Epoch == CurrentEpoch &&
                (incoming.AuthoritativeSequence == 0u ||
                 !CombatOrdering.IsNewerSnapshot(incoming.Epoch, incoming.AuthoritativeSequence, CurrentEpoch, lastBaselineSequence)))
            {
                return ReplicatedBeamApplyKind.Ignored;
            }

            var key = new ReplicatedBeamKey(incoming.OwnerLifetime, incoming.CastId, incoming.AxisId, incoming.Generation);

            if (incoming.Phase == BeamPhase.Ended)
            {
                return ApplyEnd(incoming.Epoch, key, incoming.Revision)
                    ? ReplicatedBeamApplyKind.Ended
                    : ReplicatedBeamApplyKind.Ignored;
            }

            if (endedTombstones.TryGetValue(key, out var tomb))
            {
                // Order End vs Active symmetrically by Revision so out-of-order End(v4) followed by Active(v5)
                // resolves identically to Active(v5) followed by End(v4), while owner termination remains absolute.
                if (incoming.Epoch == tomb.Epoch &&
                    !CombatOrdering.IsNewerSnapshot(incoming.Epoch, incoming.Revision, tomb.Epoch, tomb.Revision))
                {
                    return ReplicatedBeamApplyKind.Ignored;
                }
                endedTombstones.Remove(key);
            }

            if (activeBeams.TryGetValue(key, out var existing))
            {
                if (!CombatOrdering.IsNewerSnapshot(incoming.Epoch, incoming.Revision, existing.Epoch, existing.Revision))
                    return ReplicatedBeamApplyKind.Ignored;
                activeBeams[key] = incoming;
                return ReplicatedBeamApplyKind.Updated;
            }

            activeBeams[key] = incoming;
            return fromVerifiedBaseline ? ReplicatedBeamApplyKind.LateJoinRestored : ReplicatedBeamApplyKind.Spawned;
        }

        public bool ApplyEnd(uint epoch, in ReplicatedBeamKey key, uint revision)
        {
            if (epoch == 0u || revision == 0u || !key.IsValid) return false;
            if (!TryAdvanceEpoch(epoch)) return false;

            // Out-of-order stale End must NEVER kill a currently active beam with an equal-or-newer revision.
            if (activeBeams.TryGetValue(key, out var active) &&
                !CombatOrdering.IsNewerSnapshot(epoch, revision, active.Epoch, active.Revision))
            {
                return false;
            }

            if (endedTombstones.TryGetValue(key, out var existingTomb) &&
                !CombatOrdering.IsNewerSnapshot(epoch, revision, existingTomb.Epoch, existingTomb.Revision))
            {
                return false;
            }

            endedTombstones[key] = new Tombstone(epoch, revision);
            return activeBeams.Remove(key);
        }

        /// <summary>
        /// Reconciles the active beam set against a sequenced Host baseline snapshot.
        /// Rejects out-of-order older baselines, restores missing active beams as <see cref="ReplicatedBeamApplyKind.LateJoinRestored"/>
        /// (skipping onset SFX), and removes only beams captured at or before <paramref name="baselineMaxRevision"/>
        /// without fabricating permanent tombstones for future updates.
        /// </summary>
        public void ApplyBaseline(
            uint epoch,
            uint baselineSequence,
            IReadOnlyList<BeamStateSnapshot> baselineBeams,
            List<ReplicatedBeamReconcileEntry> outChanges = null,
            uint baselineMaxRevision = uint.MaxValue)
        {
            outChanges?.Clear();
            if (epoch == 0u || baselineSequence == 0u) return;

            bool epochAdvanced = CurrentEpoch != 0u && CombatOrdering.IsNewerEpoch(epoch, CurrentEpoch);
            if (!TryAdvanceEpoch(epoch)) return;

            if (!epochAdvanced && lastBaselineSequence != 0u &&
                !CombatOrdering.IsNewerSnapshot(epoch, baselineSequence, CurrentEpoch, lastBaselineSequence))
            {
                return;
            }
            lastBaselineSequence = baselineSequence;

            var seen = new HashSet<ReplicatedBeamKey>();
            if (baselineBeams != null)
            {
                for (int i = 0; i < baselineBeams.Count; i++)
                {
                    var snap = baselineBeams[i];
                    if (!snap.IsValid || snap.Epoch != epoch || snap.Phase == BeamPhase.Ended) continue;
                    if (snap.AuthoritativeSequence == 0u)
                        snap.AuthoritativeSequence = baselineSequence;
                    var key = new ReplicatedBeamKey(snap.OwnerLifetime, snap.CastId, snap.AxisId, snap.Generation);
                    seen.Add(key);
                    var kind = ApplySnapshotInternal(snap, fromVerifiedBaseline: true);
                    if (kind != ReplicatedBeamApplyKind.Ignored)
                        outChanges?.Add(new ReplicatedBeamReconcileEntry(key, kind, snap));
                }
            }

            scratchKeys.Clear();
            foreach (var kv in activeBeams)
            {
                if (seen.Contains(kv.Key)) continue;

                // Primary rule: prune ONLY beams captured at or before baselineSequence using unified AuthoritativeSequence
                // so a newly spawned beam (even Revision=1) captured AFTER baselineSequence is never wrongly deleted.
                if (kv.Value.AuthoritativeSequence != 0u)
                {
                    if (CombatOrdering.IsNewerSnapshot(kv.Value.Epoch, kv.Value.AuthoritativeSequence, epoch, baselineSequence))
                        continue;
                }
                else if (baselineMaxRevision != uint.MaxValue &&
                    CombatOrdering.IsNewerSnapshot(kv.Value.Epoch, kv.Value.Revision, epoch, baselineMaxRevision))
                {
                    continue;
                }

                scratchKeys.Add(kv.Key);
            }

            for (int i = 0; i < scratchKeys.Count; i++)
            {
                var removedKey = scratchKeys[i];
                if (activeBeams.TryGetValue(removedKey, out var oldSnap))
                {
                    activeBeams.Remove(removedKey);
                    // Record revision-bounded tombstone so delayed re-delivery of the pruned revision cannot resurrect it
                    // (while a strictly newer post-baseline revision or sequence still wins cleanly).
                    if (!endedTombstones.TryGetValue(removedKey, out var prevTomb) ||
                        CombatOrdering.IsNewerSnapshot(epoch, oldSnap.Revision, prevTomb.Epoch, prevTomb.Revision))
                    {
                        endedTombstones[removedKey] = new Tombstone(epoch, oldSnap.Revision);
                    }
                    outChanges?.Add(new ReplicatedBeamReconcileEntry(removedKey, ReplicatedBeamApplyKind.Ended, oldSnap));
                }
            }
            scratchKeys.Clear();
        }

        /// <summary>
        /// Terminates all active beams belonging to the exact <paramref name="ownerLifetime"/> (ActorId + Generation)
        /// and records a generation tombstone so stale packets for a dead/recycled owner cannot resurrect beams
        /// while newer generations of the same pooled ActorId remain unaffected.
        /// </summary>
        public int RemoveBeamsForOwner(in CombatActorLifetime ownerLifetime, uint epoch, List<ReplicatedBeamKey> outRemoved = null)
        {
            outRemoved?.Clear();
            if (!ownerLifetime.IsValid || epoch == 0u) return 0;
            if (!TryAdvanceEpoch(epoch)) return 0;

            if (terminatedOwners.TryGetValue(ownerLifetime.ActorId, out var prev) &&
                prev.Epoch == epoch && ownerLifetime.Generation < prev.Generation)
            {
                return 0;
            }

            if (!terminatedOwners.TryGetValue(ownerLifetime.ActorId, out var current) ||
                current.Epoch != epoch || ownerLifetime.Generation >= current.Generation)
            {
                terminatedOwners[ownerLifetime.ActorId] = new OwnerTerminationRecord(epoch, ownerLifetime.Generation);
            }

            scratchKeys.Clear();
            foreach (var kv in activeBeams)
            {
                if (kv.Key.OwnerLifetime.ActorId == ownerLifetime.ActorId &&
                    kv.Key.OwnerLifetime.Generation <= ownerLifetime.Generation)
                {
                    scratchKeys.Add(kv.Key);
                }
            }

            for (int i = 0; i < scratchKeys.Count; i++)
            {
                var key = scratchKeys[i];
                uint rev = activeBeams.TryGetValue(key, out var snap) ? unchecked(snap.Revision + 1u) : 1u;
                activeBeams.Remove(key);
                endedTombstones[key] = new Tombstone(epoch, rev);
                outRemoved?.Add(key);
            }

            int removed = scratchKeys.Count;
            scratchKeys.Clear();
            return removed;
        }

        public static float ResolveAuthoritativeDisplayLength(
            in BeamStateSnapshot authoritative,
            bool hasLocalStaticClip,
            float localStaticClippedLength,
            float localShortenTolerance = 0.35f)
        {
            float hostLen = Math.Max(0f, Math.Min(authoritative.MaxLength, authoritative.ClippedLength));
            if (!hasLocalStaticClip || !CombatVector3.IsFiniteScalar(localStaticClippedLength) || localStaticClippedLength < 0f)
                return hostLen;

            if (localStaticClippedLength >= hostLen)
                return hostLen;

            float diff = hostLen - localStaticClippedLength;
            return diff <= Math.Max(0f, localShortenTolerance) ? localStaticClippedLength : hostLen;
        }

        private bool TryAdvanceEpoch(uint epoch)
        {
            if (epoch == 0u) return false;
            if (CurrentEpoch != 0u && epoch != CurrentEpoch)
            {
                if (!CombatOrdering.IsNewerEpoch(epoch, CurrentEpoch))
                    return false;
                activeBeams.Clear();
                endedTombstones.Clear();
                terminatedOwners.Clear();
                lastBaselineSequence = 0u;
                CurrentEpoch = epoch;
            }
            else if (CurrentEpoch == 0u)
            {
                CurrentEpoch = epoch;
            }
            return true;
        }

        private bool IsOwnerGenerationTerminated(in CombatActorLifetime ownerLifetime, uint epoch)
        {
            return terminatedOwners.TryGetValue(ownerLifetime.ActorId, out var rec) &&
                   rec.Epoch == epoch &&
                   ownerLifetime.Generation <= rec.Generation;
        }
    }

    /// <summary>
    /// Client-side single-writer mirror for <see cref="MultiPartRigSnapshot"/> with retained termination tombstones.
    /// Prevents stale packets from resurrecting a removed or pooled Boss rig while allowing strictly newer
    /// Actor/Encounter generations to rebind cleanly.
    /// </summary>
    public sealed class ReplicatedMultiPartRigMirror
    {
        private readonly struct RigTombstone
        {
            public readonly uint Epoch;
            public readonly uint OwnerGeneration;
            public readonly uint EncounterGeneration;

            public RigTombstone(uint epoch, uint ownerGeneration, uint encounterGeneration)
            {
                Epoch = epoch;
                OwnerGeneration = ownerGeneration;
                EncounterGeneration = encounterGeneration;
            }
        }

        private readonly Dictionary<CombatActorId, MultiPartRigSnapshot> rigs = new();
        private readonly Dictionary<CombatActorId, RigTombstone> tombstones = new();

        public uint CurrentEpoch { get; private set; }
        public int ActiveRigCount => rigs.Count;

        public void Reset(uint nextEpoch = 0u)
        {
            rigs.Clear();
            tombstones.Clear();
            CurrentEpoch = nextEpoch;
        }

        public bool HasAuthoritativeProjection(CombatActorId ownerActorId) =>
            ownerActorId.IsValid && rigs.ContainsKey(ownerActorId);

        public bool TryGetRig(CombatActorId ownerActorId, out MultiPartRigSnapshot snapshot) =>
            rigs.TryGetValue(ownerActorId, out snapshot);

        public bool ApplySnapshot(in MultiPartRigSnapshot incoming)
        {
            if (!incoming.IsValid) return false;

            if (CurrentEpoch != 0u && incoming.Epoch != CurrentEpoch)
            {
                if (!CombatOrdering.IsNewerEpoch(incoming.Epoch, CurrentEpoch))
                    return false;
                rigs.Clear();
                tombstones.Clear();
                CurrentEpoch = incoming.Epoch;
            }
            else if (CurrentEpoch == 0u)
            {
                CurrentEpoch = incoming.Epoch;
            }

            CombatActorId ownerId = incoming.OwnerLifetime.ActorId;

            if (tombstones.TryGetValue(ownerId, out var tomb) && tomb.Epoch == incoming.Epoch)
            {
                if (incoming.OwnerLifetime.Generation < tomb.OwnerGeneration)
                    return false;
                if (incoming.OwnerLifetime.Generation == tomb.OwnerGeneration &&
                    incoming.EncounterGeneration <= tomb.EncounterGeneration)
                {
                    return false;
                }
            }

            if (rigs.TryGetValue(ownerId, out var existing))
            {
                if (incoming.OwnerLifetime.Generation < existing.OwnerLifetime.Generation)
                    return false;
                if (incoming.OwnerLifetime.Generation == existing.OwnerLifetime.Generation &&
                    incoming.EncounterGeneration < existing.EncounterGeneration)
                    return false;
                if (incoming.OwnerLifetime.Generation == existing.OwnerLifetime.Generation &&
                    incoming.EncounterGeneration == existing.EncounterGeneration &&
                    !CombatOrdering.IsNewerSnapshot(incoming.Epoch, incoming.Revision, existing.Epoch, existing.Revision))
                {
                    return false;
                }
            }

            rigs[ownerId] = incoming;
            return true;
        }

        /// <summary>
        /// Removes the active rig for a specific <paramref name="encounterGeneration"/> of <paramref name="ownerLifetime"/>
        /// and records a tombstone for that encounter so stale packets cannot resurrect it while newer encounters stay intact.
        /// </summary>
        public bool RemoveRig(in CombatActorLifetime ownerLifetime, uint epoch, uint encounterGeneration)
        {
            if (!ownerLifetime.IsValid || epoch == 0u || encounterGeneration == 0u) return false;
            return RemoveRigInternal(ownerLifetime, epoch, encounterGeneration);
        }

        /// <summary>
        /// Explicitly terminates the entire <paramref name="ownerLifetime"/> across all encounter generations
        /// (e.g. Boss actor despawned/destroyed), while allowing strictly newer actor generations to rebind.
        /// </summary>
        public bool TerminateOwner(in CombatActorLifetime ownerLifetime, uint epoch)
        {
            if (!ownerLifetime.IsValid || epoch == 0u) return false;
            return RemoveRigInternal(ownerLifetime, epoch, uint.MaxValue);
        }

        private bool RemoveRigInternal(in CombatActorLifetime ownerLifetime, uint epoch, uint encounterGeneration)
        {
            if (CurrentEpoch != 0u && epoch != CurrentEpoch)
            {
                if (!CombatOrdering.IsNewerEpoch(epoch, CurrentEpoch))
                    return false;
                rigs.Clear();
                tombstones.Clear();
                CurrentEpoch = epoch;
            }
            else if (CurrentEpoch == 0u)
            {
                CurrentEpoch = epoch;
            }

            CombatActorId ownerId = ownerLifetime.ActorId;
            if (rigs.TryGetValue(ownerId, out var existing))
            {
                if (ownerLifetime.Generation < existing.OwnerLifetime.Generation)
                    return false;
                if (ownerLifetime.Generation == existing.OwnerLifetime.Generation &&
                    encounterGeneration < existing.EncounterGeneration)
                {
                    return false;
                }
            }

            if (tombstones.TryGetValue(ownerId, out var prev) && prev.Epoch == epoch)
            {
                if (ownerLifetime.Generation < prev.OwnerGeneration)
                    return false;
                if (ownerLifetime.Generation == prev.OwnerGeneration && encounterGeneration < prev.EncounterGeneration)
                    return false;
            }

            tombstones[ownerId] = new RigTombstone(epoch, ownerLifetime.Generation, encounterGeneration);
            return rigs.Remove(ownerId);
        }
    }
}
