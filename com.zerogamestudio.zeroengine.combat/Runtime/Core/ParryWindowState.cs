using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.Core
{
    public struct ParryWindowSnapshot
    {
        public CombatActorId ActorId;
        public uint Epoch;
        public CombatParryKind CurrentKind;
        public bool HitAll;
        public bool IsEnabled;
        public int WindowVersion;
        public uint ReceiptSequenceState;
        public Dictionary<ParryWindowState, int> AreaContacts;
    }

    /// <summary>
    /// Pure C# dimension-agnostic parry window state machine.
    /// Tracks window versions, parry-kind compatibility, symmetric enable/disable deduplication,
    /// and complete deterministic snapshot capture/restore (including per-window area-contact deduplication
    /// and shared-sequence-safe rollback).
    /// </summary>
    public sealed class ParryWindowState
    {
        private readonly CombatReceiptSequenceGenerator sequenceGenerator;
        private readonly bool ownsSequenceGenerator;
        private readonly Dictionary<ParryWindowState, int> areaContacts = new();

        public ParryWindowState(
            CombatActorId actorId = default,
            CombatReceiptSequenceGenerator sharedSequence = null)
        {
            ActorId = actorId;
            ownsSequenceGenerator = sharedSequence == null;
            sequenceGenerator = sharedSequence ?? new CombatReceiptSequenceGenerator();
            Epoch = 1u;
        }

        public CombatActorId ActorId { get; set; }
        public uint Epoch { get; set; }
        public CombatParryKind CurrentKind { get; private set; }
        public bool HitAll { get; private set; }
        public bool IsEnabled { get; private set; }
        public int WindowVersion { get; private set; }
        public event Action<ParryWindowState, CombatParryReceipt> ParryMatched;
        public event Action<CombatActorId> ParriedBy;

        public void BeginWindow(CombatParryKind kind, CombatActorId actorId, bool hitAll)
        {
            if (kind == CombatParryKind.None) return;
            areaContacts.Clear();
            WindowVersion++;
            CurrentKind = kind;
            ActorId = actorId;
            HitAll = hitAll;
            IsEnabled = true;
        }

        /// <summary>
        /// Toggles active evaluation without resetting per-window contact deduplication (preserving
        /// defender/attacker symmetry when a window is temporarily paused and resumed without starting a new version).
        /// </summary>
        public void SetEnabled(bool enabled)
        {
            IsEnabled = enabled;
        }

        public void Reset(uint nextEpoch = 0u)
        {
            if (nextEpoch != 0u) Epoch = nextEpoch;
            IsEnabled = false;
            CurrentKind = CombatParryKind.None;
            HitAll = false;
            areaContacts.Clear();
        }

        public ParryWindowSnapshot CaptureSnapshot() => new()
        {
            ActorId = ActorId,
            Epoch = Epoch == 0u ? 1u : Epoch,
            CurrentKind = CurrentKind,
            HitAll = HitAll,
            IsEnabled = IsEnabled,
            WindowVersion = WindowVersion,
            ReceiptSequenceState = sequenceGenerator.CaptureState(),
            AreaContacts = areaContacts.Count > 0 ? new Dictionary<ParryWindowState, int>(areaContacts) : null
        };

        /// <summary>
        /// Restores parry window state including captured area-contact deduplication entries.
        /// Restores receipt sequence by default only when this instance owns a private sequence generator
        /// so restoring parry state never rewinds a shared actor sequence generator.
        /// </summary>
        public void RestoreSnapshot(in ParryWindowSnapshot snapshot, bool? restoreReceiptSequence = null)
        {
            ActorId = snapshot.ActorId;
            Epoch = snapshot.Epoch == 0u ? 1u : snapshot.Epoch;
            CurrentKind = snapshot.CurrentKind;
            HitAll = snapshot.HitAll;
            IsEnabled = snapshot.IsEnabled;
            WindowVersion = snapshot.WindowVersion < 0 ? 0 : snapshot.WindowVersion;

            areaContacts.Clear();
            if (snapshot.AreaContacts != null)
            {
                foreach (var kv in snapshot.AreaContacts)
                    areaContacts[kv.Key] = kv.Value;
            }

            if (restoreReceiptSequence ?? ownsSequenceGenerator)
                sequenceGenerator.RestoreState(snapshot.ReceiptSequenceState);
        }

        public void NotifyContactExit(ParryWindowState other)
        {
            if (other != null) areaContacts.Remove(other);
        }

        public void NotifyParriedBy(CombatActorId parrierActor)
        {
            ParriedBy?.Invoke(parrierActor);
        }

        public bool TryEvaluateContact(
            ParryWindowState other,
            bool isStaying,
            bool usesAreaFilter,
            CombatVector3 contactPoint,
            out CombatParryReceipt receipt,
            bool emitMatchEvent = true)
        {
            receipt = default;
            if (other == null || ReferenceEquals(other, this)) return false;
            if (!IsEnabled || !other.IsEnabled) return false;
            if (CurrentKind == CombatParryKind.None || other.CurrentKind == CombatParryKind.None) return false;
            if (other.CurrentKind == CurrentKind) return false;
            if (isStaying && !usesAreaFilter) return false;

            if (usesAreaFilter)
            {
                if (areaContacts.TryGetValue(other, out int seenVersion) && seenVersion == other.WindowVersion)
                    return false;
                areaContacts[other] = other.WindowVersion;
            }

            receipt = new CombatParryReceipt(
                sequenceGenerator.Next(),
                Epoch == 0u ? 1u : Epoch,
                ActorId,
                other.ActorId,
                CurrentKind,
                other.CurrentKind,
                other.WindowVersion,
                contactPoint);

            if (emitMatchEvent)
                ParryMatched?.Invoke(other, receipt);
            return true;
        }
    }
}
