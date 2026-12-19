using System;

namespace ZeroEngine.Combat.Core
{
    public interface IPoiseVitalSink
    {
        float CurrentPoise { get; }
        float MaxPoise { get; }
        bool IsBroken { get; }
        void DecreasePoise(float amount);
    }

    [Serializable]
    public struct PoiseStandaloneSnapshot
    {
        public uint Epoch;
        public float CurrentPoise;
        public float MaxPoise;
        public bool IsBroken;
        public uint ReceiptSequenceState;
        public int ExternalMutationVersion;
        public CombatPoiseReceipt LastReceipt;
    }

    /// <summary>
    /// Pure C# poise / posture settlement kernel usable either with an external vital sink (e.g. game Stats)
    /// or standalone with built-in poise tracking and NaN-safe snapshot capture/restore.
    /// Rejects non-finite external sink readings and prevents standalone snapshots from rewinding receipt
    /// sequences past shared or external-sink settlements.
    /// </summary>
    public sealed class PoiseStateMachine
    {
        private readonly CombatReceiptSequenceGenerator sequenceGenerator;
        private readonly bool ownsSequenceGenerator;
        private float standaloneCurrent;
        private float standaloneMax;
        private bool standaloneBroken;
        private int externalMutationVersion;

        public PoiseStateMachine(
            CombatActorId targetActorId = default,
            float maxPoise = 100f,
            CombatReceiptSequenceGenerator sharedSequence = null)
        {
            TargetActorId = targetActorId;
            ownsSequenceGenerator = sharedSequence == null;
            sequenceGenerator = sharedSequence ?? new CombatReceiptSequenceGenerator();
            Epoch = 1u;
            standaloneMax = CombatVector3.IsFiniteScalar(maxPoise) && maxPoise > 0f ? maxPoise : 0f;
            standaloneCurrent = standaloneMax;
        }

        public CombatActorId TargetActorId { get; set; }
        public uint Epoch { get; set; }
        public float CurrentPoise => standaloneCurrent;
        public float MaxPoise => standaloneMax;
        public bool IsBroken => standaloneBroken;
        public CombatPoiseReceipt LastReceipt { get; private set; }
        public event Action<CombatPoiseReceipt> PoiseResolved;

        public bool TryApplyDamage(
            float amount,
            CombatActorId sourceActor,
            IPoiseVitalSink externalSink,
            out CombatPoiseReceipt receipt,
            bool emitReceiptEvent = true)
        {
            receipt = default;
            if (!CombatVector3.IsFiniteScalar(amount) || amount < 0f) return false;

            uint epoch = Epoch == 0u ? 1u : Epoch;
            if (externalSink != null)
            {
                if (externalSink.IsBroken) return false;
                float before = externalSink.CurrentPoise;
                if (!CombatVector3.IsFiniteScalar(before)) return false;

                // Lock rollback protection BEFORE invoking externalSink.DecreasePoise so a synchronous reentrant
                // RestoreStandaloneSnapshot inside the sink callback can never rewind Epoch or receipt sequence.
                externalMutationVersion++;
                externalSink.DecreasePoise(amount);
                float after = externalSink.CurrentPoise;
                if (!CombatVector3.IsFiniteScalar(after)) return false;

                receipt = new CombatPoiseReceipt(
                    sequenceGenerator.Next(),
                    epoch,
                    sourceActor,
                    TargetActorId,
                    amount,
                    before,
                    after,
                    externalSink.IsBroken);
            }
            else
            {
                if (standaloneBroken) return false;
                float before = standaloneCurrent;
                standaloneCurrent = Math.Max(0f, standaloneCurrent - amount);
                if (standaloneMax > 0f && standaloneCurrent <= 0f)
                    standaloneBroken = true;
                receipt = new CombatPoiseReceipt(
                    sequenceGenerator.Next(),
                    epoch,
                    sourceActor,
                    TargetActorId,
                    amount,
                    before,
                    standaloneCurrent,
                    standaloneBroken);
            }

            LastReceipt = receipt;
            if (emitReceiptEvent)
                PoiseResolved?.Invoke(receipt);
            return true;
        }

        public void RecoverStandalone(float amount)
        {
            if (!CombatVector3.IsFiniteScalar(amount) || amount <= 0f) return;
            standaloneCurrent = Math.Min(standaloneMax, standaloneCurrent + amount);
            if (standaloneCurrent > 0f) standaloneBroken = false;
        }

        public void ResetStandalone(float maxPoise, uint nextEpoch = 0u)
        {
            if (nextEpoch != 0u) Epoch = nextEpoch;
            standaloneMax = CombatVector3.IsFiniteScalar(maxPoise) && maxPoise > 0f ? maxPoise : 0f;
            standaloneCurrent = standaloneMax;
            standaloneBroken = false;
            LastReceipt = default;
        }

        public PoiseStandaloneSnapshot CaptureStandaloneSnapshot() => new()
        {
            Epoch = Epoch == 0u ? 1u : Epoch,
            CurrentPoise = standaloneCurrent,
            MaxPoise = standaloneMax,
            IsBroken = standaloneBroken,
            ReceiptSequenceState = sequenceGenerator.CaptureState(),
            ExternalMutationVersion = externalMutationVersion,
            LastReceipt = LastReceipt
        };

        /// <summary>
        /// Restores standalone poise state. Sanitizes nested <see cref="LastReceipt"/> against NaN/Infinity.
        /// Enforces monotonic safety: Epoch and receipt sequence can only be restored when this instance owns a
        /// private sequence generator and has never processed external-sink mutations (even if
        /// <paramref name="restoreReceiptSequence"/> is passed as true); callers sharing a sequence generator or
        /// external sink manage sequence/epoch rollback on that shared owner directly.
        /// </summary>
        public void RestoreStandaloneSnapshot(in PoiseStandaloneSnapshot snapshot, bool? restoreReceiptSequence = null)
        {
            RestoreStandaloneSnapshot(snapshot.CurrentPoise, snapshot.MaxPoise, snapshot.IsBroken);
            LastReceipt = SanitizePoiseReceipt(snapshot.LastReceipt);

            bool canSafelyRestoreOrder = ownsSequenceGenerator && externalMutationVersion == 0 && snapshot.ExternalMutationVersion == 0;
            bool shouldRestoreOrder = canSafelyRestoreOrder && (restoreReceiptSequence ?? true);
            if (shouldRestoreOrder)
            {
                if (snapshot.Epoch != 0u)
                    Epoch = snapshot.Epoch;
                sequenceGenerator.RestoreState(snapshot.ReceiptSequenceState);
            }
        }

        public void RestoreStandaloneSnapshot(float current, float max, bool isBroken)
        {
            float safeMax = CombatVector3.IsFiniteScalar(max) && max > 0f ? max : 0f;
            float safeCurrent = CombatVector3.IsFiniteScalar(current) ? current : 0f;
            if (safeCurrent < 0f) safeCurrent = 0f;
            else if (safeCurrent > safeMax) safeCurrent = safeMax;

            standaloneMax = safeMax;
            standaloneCurrent = safeCurrent;
            standaloneBroken = isBroken;
        }

        private static CombatPoiseReceipt SanitizePoiseReceipt(CombatPoiseReceipt raw)
        {
            if (!raw.IsValid) return default;
            if (!CombatVector3.IsFiniteScalar(raw.PoiseDamage) ||
                !CombatVector3.IsFiniteScalar(raw.PoiseBefore) ||
                !CombatVector3.IsFiniteScalar(raw.PoiseAfter))
            {
                return default;
            }
            return raw;
        }
    }
}
