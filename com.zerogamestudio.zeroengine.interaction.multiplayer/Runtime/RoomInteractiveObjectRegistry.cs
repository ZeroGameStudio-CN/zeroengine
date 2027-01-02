using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Interaction.Multiplayer
{
    public enum InteractiveOwnershipPolicy : byte
    {
        SharedFirstCome = 0,
        PerSeatPersonal = 1,
        RestrictedActor = 2,
        PartyUnanimous = 3
    }

    public enum InteractiveObjectOrigin : byte
    {
        RoomSceneStatic = 0,
        DynamicSpawned = 1
    }

    public enum InteractiveClaimDecision : byte
    {
        Accepted = 0,
        DuplicateAccepted = 1,
        PendingUnanimous = 2,
        OutOfStock = 3,
        SeatCapReached = 4,
        CooldownActive = 5,
        UnauthorizedActor = 6,
        NotRegistered = 7,
        Retired = 8,
        StaleEpoch = 9,
        StaleRevision = 10,
        PriceMismatch = 11,
        BusinessRejected = 12,
        InvalidRequest = 13
    }

    public sealed class InteractiveObjectDescriptor
    {
        public const int MaxMetadataBytes = 4096;

        public InteractiveObjectDescriptor(
            string objectId,
            string kindId,
            InteractiveObjectOrigin origin,
            InteractiveOwnershipPolicy ownershipPolicy,
            int initialStock = 1,
            int perSeatCap = 1,
            double cooldownSeconds = 0d,
            int price = 0,
            NetworkEntityKey restrictedActor = default,
            byte[] metadata = null)
        {
            if (string.IsNullOrWhiteSpace(objectId))
                throw new ArgumentException("Object id is required.", nameof(objectId));
            if (string.IsNullOrWhiteSpace(kindId))
                throw new ArgumentException("Kind id is required.", nameof(kindId));
            if (initialStock < -1)
                throw new ArgumentOutOfRangeException(nameof(initialStock), "Initial stock must be -1 (unlimited) or >= 0.");
            if (perSeatCap < -1)
                throw new ArgumentOutOfRangeException(nameof(perSeatCap), "Per-seat cap must be -1 (unlimited) or >= 0.");
            if (cooldownSeconds < 0d || double.IsNaN(cooldownSeconds) || double.IsInfinity(cooldownSeconds))
                throw new ArgumentOutOfRangeException(nameof(cooldownSeconds));
            if (price < 0)
                throw new ArgumentOutOfRangeException(nameof(price));
            if (ownershipPolicy == InteractiveOwnershipPolicy.RestrictedActor && !restrictedActor.IsValid)
                throw new ArgumentException("RestrictedActor policy requires a valid restricted actor.", nameof(restrictedActor));
            if (metadata != null && metadata.Length > MaxMetadataBytes)
                throw new ArgumentOutOfRangeException(nameof(metadata));

            ObjectId = objectId.Trim();
            KindId = kindId.Trim();
            Origin = origin;
            OwnershipPolicy = ownershipPolicy;
            InitialStock = initialStock;
            PerSeatCap = perSeatCap;
            CooldownSeconds = cooldownSeconds;
            Price = price;
            RestrictedActor = restrictedActor;
            _metadata = metadata == null || metadata.Length == 0
                ? Array.Empty<byte>()
                : (byte[])metadata.Clone();
        }

        private readonly byte[] _metadata;

        public string ObjectId { get; }
        public string KindId { get; }
        public InteractiveObjectOrigin Origin { get; }
        public InteractiveOwnershipPolicy OwnershipPolicy { get; }
        public int InitialStock { get; }
        public int PerSeatCap { get; }
        public double CooldownSeconds { get; }
        public int Price { get; }
        public NetworkEntityKey RestrictedActor { get; }
        public byte[] CopyMetadata() => _metadata.Length == 0 ? Array.Empty<byte>() : (byte[])_metadata.Clone();
    }

    public sealed class InteractiveObjectState
    {
        private readonly Dictionary<int, int> _seatClaimCounts;
        private readonly int[] _unanimousReadySeats;
        private readonly byte[] _metadata;

        public InteractiveObjectState(
            string objectId,
            string kindId,
            uint roomEpoch,
            uint revision,
            InteractiveObjectOrigin origin,
            InteractiveOwnershipPolicy ownershipPolicy,
            int remainingStock,
            int perSeatCap,
            double cooldownSeconds,
            int price,
            bool isRetired,
            NetworkEntityKey restrictedActor,
            IReadOnlyDictionary<int, int> seatClaimCounts = null,
            IReadOnlyList<int> unanimousReadySeats = null,
            byte[] metadata = null)
        {
            if (string.IsNullOrWhiteSpace(objectId))
                throw new ArgumentException("Object id is required.", nameof(objectId));
            if (string.IsNullOrWhiteSpace(kindId))
                throw new ArgumentException("Kind id is required.", nameof(kindId));
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (revision == 0u)
                throw new ArgumentOutOfRangeException(nameof(revision));
            if (origin > InteractiveObjectOrigin.DynamicSpawned)
                throw new ArgumentOutOfRangeException(nameof(origin));
            if (ownershipPolicy > InteractiveOwnershipPolicy.PartyUnanimous)
                throw new ArgumentOutOfRangeException(nameof(ownershipPolicy));
            if (remainingStock < -1)
                throw new ArgumentOutOfRangeException(nameof(remainingStock));
            if (perSeatCap < -1)
                throw new ArgumentOutOfRangeException(nameof(perSeatCap));
            if (cooldownSeconds < 0d || double.IsNaN(cooldownSeconds) || double.IsInfinity(cooldownSeconds))
                throw new ArgumentOutOfRangeException(nameof(cooldownSeconds));
            if (price < 0)
                throw new ArgumentOutOfRangeException(nameof(price));
            if (metadata != null && metadata.Length > InteractiveObjectDescriptor.MaxMetadataBytes)
                throw new ArgumentOutOfRangeException(nameof(metadata));

            ObjectId = objectId.Trim();
            KindId = kindId.Trim();
            RoomEpoch = roomEpoch;
            Revision = revision;
            Origin = origin;
            OwnershipPolicy = ownershipPolicy;
            RemainingStock = remainingStock;
            PerSeatCap = perSeatCap;
            CooldownSeconds = cooldownSeconds;
            Price = price;
            IsRetired = isRetired;
            RestrictedActor = restrictedActor;

            _seatClaimCounts = seatClaimCounts == null || seatClaimCounts.Count == 0
                ? new Dictionary<int, int>()
                : new Dictionary<int, int>(seatClaimCounts);

            if (unanimousReadySeats == null || unanimousReadySeats.Count == 0)
            {
                _unanimousReadySeats = Array.Empty<int>();
            }
            else
            {
                _unanimousReadySeats = new int[unanimousReadySeats.Count];
                for (int i = 0; i < unanimousReadySeats.Count; i++)
                    _unanimousReadySeats[i] = unanimousReadySeats[i];
                Array.Sort(_unanimousReadySeats);
            }

            _metadata = metadata == null || metadata.Length == 0
                ? Array.Empty<byte>()
                : (byte[])metadata.Clone();
        }

        public string ObjectId { get; }
        public string KindId { get; }
        public uint RoomEpoch { get; }
        public uint Revision { get; }
        public InteractiveObjectOrigin Origin { get; }
        public InteractiveOwnershipPolicy OwnershipPolicy { get; }
        public int RemainingStock { get; }
        public int PerSeatCap { get; }
        public double CooldownSeconds { get; }
        public int Price { get; }
        public bool IsRetired { get; }
        public NetworkEntityKey RestrictedActor { get; }
        public IReadOnlyDictionary<int, int> SeatClaimCounts => _seatClaimCounts;
        public IReadOnlyList<int> UnanimousReadySeats => _unanimousReadySeats;
        public int MetadataLength => _metadata.Length;

        public byte[] CopyMetadata() => _metadata.Length == 0 ? Array.Empty<byte>() : (byte[])_metadata.Clone();

        public int GetSeatClaimCount(int seatIndex) =>
            _seatClaimCounts.TryGetValue(seatIndex, out int count) ? count : 0;

        public bool CanSeatClaim(int seatIndex)
        {
            if (IsRetired)
                return false;
            if (OwnershipPolicy == InteractiveOwnershipPolicy.PerSeatPersonal)
                return PerSeatCap < 0 || GetSeatClaimCount(seatIndex) < PerSeatCap;
            if (RemainingStock == 0)
                return false;
            if (PerSeatCap >= 0 && GetSeatClaimCount(seatIndex) >= PerSeatCap)
                return false;
            return true;
        }
    }

    public readonly struct InteractiveCommitResult
    {
        private InteractiveCommitResult(bool succeeded, string diagnostic, byte[] receiptPayload)
        {
            Succeeded = succeeded;
            Diagnostic = diagnostic ?? string.Empty;
            ReceiptPayload = receiptPayload == null || receiptPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])receiptPayload.Clone();
        }

        public bool Succeeded { get; }
        public string Diagnostic { get; }
        public byte[] ReceiptPayload { get; }

        public static InteractiveCommitResult Ok(byte[] receiptPayload = null, string diagnostic = "") =>
            new InteractiveCommitResult(true, diagnostic, receiptPayload);

        public static InteractiveCommitResult Fail(string diagnostic) =>
            new InteractiveCommitResult(false, string.IsNullOrWhiteSpace(diagnostic) ? "business_rejected" : diagnostic, null);
    }

    public sealed class InteractiveClaimOutcome
    {
        private readonly byte[] _receiptPayload;

        public InteractiveClaimOutcome(
            InteractiveClaimDecision decision,
            string objectId,
            int seatIndex,
            ulong requestId,
            uint resultRevision,
            int remainingStock,
            int seatClaimCount,
            string diagnostic = "",
            byte[] receiptPayload = null)
        {
            Decision = decision;
            ObjectId = objectId ?? string.Empty;
            SeatIndex = seatIndex;
            RequestId = requestId;
            ResultRevision = resultRevision;
            RemainingStock = remainingStock;
            SeatClaimCount = seatClaimCount;
            Diagnostic = diagnostic ?? string.Empty;
            _receiptPayload = receiptPayload == null || receiptPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])receiptPayload.Clone();
        }

        public InteractiveClaimDecision Decision { get; }
        public string ObjectId { get; }
        public int SeatIndex { get; }
        public ulong RequestId { get; }
        public uint ResultRevision { get; }
        public int RemainingStock { get; }
        public int SeatClaimCount { get; }
        public string Diagnostic { get; }
        public bool IsSuccess =>
            Decision == InteractiveClaimDecision.Accepted ||
            Decision == InteractiveClaimDecision.DuplicateAccepted;

        public byte[] CopyReceiptPayload() =>
            _receiptPayload.Length == 0 ? Array.Empty<byte>() : (byte[])_receiptPayload.Clone();
    }

    /// <summary>
    /// Unified room-scoped authority registry and client mirror for both static scene interactables
    /// and dynamically spawned pickups/shop shelves/gacha machines. Natively enforces ownership
    /// policies (<see cref="InteractiveOwnershipPolicy"/>), stock, per-seat caps, cooldowns,
    /// quote/price revisions, idempotent request replay, and late-join baselines.
    /// </summary>
    public sealed class RoomInteractiveObjectRegistry
    {
        private sealed class Entry
        {
            public string ObjectId;
            public string KindId;
            public InteractiveObjectOrigin Origin;
            public InteractiveOwnershipPolicy OwnershipPolicy;
            public uint Revision;
            public int RemainingStock;
            public int PerSeatCap;
            public double CooldownSeconds;
            public int Price;
            public bool IsRetired;
            public NetworkEntityKey RestrictedActor;
            public byte[] Metadata;
            public readonly Dictionary<int, int> SeatClaimCounts = new Dictionary<int, int>();
            public readonly Dictionary<int, double> LastClaimTimesBySeat = new Dictionary<int, double>();
            public double LastGlobalClaimTime = double.NegativeInfinity;
            public readonly HashSet<int> UnanimousReadySeats = new HashSet<int>();

            public InteractiveObjectState ToImmutable(uint roomEpoch)
            {
                var readyList = UnanimousReadySeats.Count == 0
                    ? null
                    : new List<int>(UnanimousReadySeats);
                return new InteractiveObjectState(
                    ObjectId,
                    KindId,
                    roomEpoch,
                    Revision,
                    Origin,
                    OwnershipPolicy,
                    RemainingStock,
                    PerSeatCap,
                    CooldownSeconds,
                    Price,
                    IsRetired,
                    RestrictedActor,
                    SeatClaimCounts,
                    readyList,
                    Metadata);
            }
        }

        private sealed class SeatClaimLedger
        {
            public readonly Dictionary<ulong, InteractiveClaimOutcome> Outcomes = new Dictionary<ulong, InteractiveClaimOutcome>();
            public readonly Queue<ulong> Order = new Queue<ulong>();
        }

        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Dictionary<int, SeatClaimLedger> _historyBySeat = new Dictionary<int, SeatClaimLedger>();
        private readonly int _maxHistoryPerSeat;

        public RoomInteractiveObjectRegistry(uint initialRoomEpoch = 1u, int maxHistoryEntries = 1024)
        {
            if (initialRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(initialRoomEpoch));
            if (maxHistoryEntries < 16)
                throw new ArgumentOutOfRangeException(nameof(maxHistoryEntries));

            RoomEpoch = initialRoomEpoch;
            _maxHistoryPerSeat = Math.Max(16, Math.Min(maxHistoryEntries, 256));
        }

        public uint RoomEpoch { get; private set; }
        public int Count => _entries.Count;

        public event Action<InteractiveObjectState> ObjectChanged;

        public void BeginRoom(uint nextRoomEpoch)
        {
            if (nextRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(nextRoomEpoch));

            RoomEpoch = nextRoomEpoch;
            _entries.Clear();
            _historyBySeat.Clear();
        }

        /// <summary>
        /// Clears any pending <see cref="InteractiveOwnershipPolicy.PartyUnanimous"/> votes held by
        /// a disconnected or removed seat so stale votes cannot prematurely satisfy reduced quorums.
        /// </summary>
        public int ClearSeatUnanimousVotes(int seatIndex)
        {
            if (seatIndex < 0)
                return 0;

            int updated = 0;
            foreach (Entry entry in _entries.Values)
            {
                if (entry.OwnershipPolicy != InteractiveOwnershipPolicy.PartyUnanimous)
                    continue;
                if (!entry.UnanimousReadySeats.Remove(seatIndex))
                    continue;

                entry.Revision = entry.Revision == uint.MaxValue ? 1u : entry.Revision + 1u;
                updated++;
                ObjectChanged?.Invoke(entry.ToImmutable(RoomEpoch));
            }
            return updated;
        }

        public bool TryRegister(InteractiveObjectDescriptor descriptor, out InteractiveObjectState state)
        {
            state = null;
            if (descriptor == null || _entries.ContainsKey(descriptor.ObjectId))
                return false;

            var entry = new Entry
            {
                ObjectId = descriptor.ObjectId,
                KindId = descriptor.KindId,
                Origin = descriptor.Origin,
                OwnershipPolicy = descriptor.OwnershipPolicy,
                Revision = 1u,
                RemainingStock = descriptor.InitialStock,
                PerSeatCap = descriptor.PerSeatCap,
                CooldownSeconds = descriptor.CooldownSeconds,
                Price = descriptor.Price,
                IsRetired = false,
                RestrictedActor = descriptor.RestrictedActor,
                Metadata = descriptor.CopyMetadata()
            };

            _entries.Add(entry.ObjectId, entry);
            state = entry.ToImmutable(RoomEpoch);
            ObjectChanged?.Invoke(state);
            return true;
        }

        public bool TryUpdateTerms(
            string objectId,
            int? newPrice,
            int? newRemainingStock,
            byte[] newMetadata,
            out InteractiveObjectState state)
        {
            state = null;
            if (string.IsNullOrWhiteSpace(objectId))
                return false;
            if (!_entries.TryGetValue(objectId.Trim(), out Entry entry) || entry.IsRetired)
                return false;
            if (newPrice.HasValue && newPrice.Value < 0)
                return false;
            if (newRemainingStock.HasValue && newRemainingStock.Value < -1)
                return false;
            if (newMetadata != null && newMetadata.Length > InteractiveObjectDescriptor.MaxMetadataBytes)
                return false;

            if (newPrice.HasValue)
                entry.Price = newPrice.Value;
            if (newRemainingStock.HasValue)
                entry.RemainingStock = newRemainingStock.Value;
            if (newMetadata != null)
                entry.Metadata = newMetadata.Length == 0 ? Array.Empty<byte>() : (byte[])newMetadata.Clone();

            entry.Revision = entry.Revision == uint.MaxValue ? 1u : entry.Revision + 1u;
            state = entry.ToImmutable(RoomEpoch);
            ObjectChanged?.Invoke(state);
            return true;
        }

        public bool TryRetire(string objectId, out InteractiveObjectState state)
        {
            state = null;
            if (string.IsNullOrWhiteSpace(objectId))
                return false;
            if (!_entries.TryGetValue(objectId.Trim(), out Entry entry))
                return false;

            if (entry.IsRetired)
            {
                state = entry.ToImmutable(RoomEpoch);
                return false;
            }

            entry.IsRetired = true;
            entry.UnanimousReadySeats.Clear();
            entry.Revision = entry.Revision == uint.MaxValue ? 1u : entry.Revision + 1u;
            state = entry.ToImmutable(RoomEpoch);
            ObjectChanged?.Invoke(state);
            return true;
        }

        public InteractiveClaimOutcome TryClaim(
            uint roomEpoch,
            int seatIndex,
            NetworkEntityKey actor,
            string objectId,
            ulong requestId,
            double nowSeconds,
            uint? expectedRevision = null,
            int? expectedPrice = null,
            int activeEligibleSeatCount = 1,
            Func<InteractiveObjectState, int, InteractiveCommitResult> commitBusinessEffect = null)
        {
            if (seatIndex < 0 || string.IsNullOrWhiteSpace(objectId) || requestId == 0ul ||
                double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds))
            {
                string diag = (double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds)) ? "invalid_timestamp" : "invalid_request";
                return new InteractiveClaimOutcome(InteractiveClaimDecision.InvalidRequest, objectId ?? string.Empty, seatIndex, requestId, 0u, 0, 0, diag);
            }

            string key = objectId.Trim();
            if (roomEpoch != RoomEpoch)
                return new InteractiveClaimOutcome(InteractiveClaimDecision.StaleEpoch, key, seatIndex, requestId, 0u, 0, 0, "stale_epoch");

            if (TryGetReplayClaim(seatIndex, requestId, key, out InteractiveClaimOutcome replay))
                return replay;

            if (!_entries.TryGetValue(key, out Entry entry))
                return new InteractiveClaimOutcome(InteractiveClaimDecision.NotRegistered, key, seatIndex, requestId, 0u, 0, 0, "not_registered");

            int currentSeatCount = GetSeatCount(entry, seatIndex);
            InteractiveClaimOutcome guardFailure = ValidateClaimPreconditions(
                entry,
                key,
                seatIndex,
                actor,
                requestId,
                nowSeconds,
                expectedRevision,
                expectedPrice,
                currentSeatCount);
            if (guardFailure != null)
                return guardFailure;

            if (entry.OwnershipPolicy == InteractiveOwnershipPolicy.PartyUnanimous &&
                !TrySatisfyUnanimous(entry, seatIndex, activeEligibleSeatCount))
            {
                return new InteractiveClaimOutcome(InteractiveClaimDecision.PendingUnanimous, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "pending_unanimous");
            }

            InteractiveClaimOutcome outcome = CommitClaim(entry, key, seatIndex, requestId, nowSeconds, currentSeatCount, commitBusinessEffect);
            if (outcome.IsSuccess)
                RecordCommittedClaim(seatIndex, requestId, outcome);
            return outcome;
        }

        private bool TryGetReplayClaim(
            int seatIndex,
            ulong requestId,
            string key,
            out InteractiveClaimOutcome replay)
        {
            replay = null;
            if (!_historyBySeat.TryGetValue(seatIndex, out SeatClaimLedger ledger) ||
                !ledger.Outcomes.TryGetValue(requestId, out InteractiveClaimOutcome prior))
            {
                return false;
            }

            if (!string.Equals(prior.ObjectId, key, StringComparison.Ordinal))
            {
                replay = new InteractiveClaimOutcome(
                    InteractiveClaimDecision.InvalidRequest,
                    key,
                    seatIndex,
                    requestId,
                    0u,
                    0,
                    0,
                    "request_id_target_mismatch");
                return true;
            }

            if (prior.IsSuccess)
            {
                replay = new InteractiveClaimOutcome(
                    InteractiveClaimDecision.DuplicateAccepted,
                    prior.ObjectId,
                    prior.SeatIndex,
                    prior.RequestId,
                    prior.ResultRevision,
                    prior.RemainingStock,
                    prior.SeatClaimCount,
                    prior.Diagnostic,
                    prior.CopyReceiptPayload());
                return true;
            }

            replay = prior;
            return true;
        }

        private static InteractiveClaimOutcome ValidateClaimPreconditions(
            Entry entry,
            string key,
            int seatIndex,
            NetworkEntityKey actor,
            ulong requestId,
            double nowSeconds,
            uint? expectedRevision,
            int? expectedPrice,
            int currentSeatCount)
        {
            if (entry.IsRetired)
                return new InteractiveClaimOutcome(InteractiveClaimDecision.Retired, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "retired");
            if (expectedRevision.HasValue && expectedRevision.Value != entry.Revision)
                return new InteractiveClaimOutcome(InteractiveClaimDecision.StaleRevision, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "stale_revision");
            if (expectedPrice.HasValue && expectedPrice.Value != entry.Price)
                return new InteractiveClaimOutcome(InteractiveClaimDecision.PriceMismatch, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "price_mismatch");
            if (entry.OwnershipPolicy == InteractiveOwnershipPolicy.RestrictedActor && (!actor.IsValid || actor != entry.RestrictedActor))
                return new InteractiveClaimOutcome(InteractiveClaimDecision.UnauthorizedActor, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "unauthorized_actor");
            if (entry.OwnershipPolicy != InteractiveOwnershipPolicy.PerSeatPersonal && entry.RemainingStock == 0)
                return new InteractiveClaimOutcome(InteractiveClaimDecision.OutOfStock, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "out_of_stock");
            if (entry.PerSeatCap >= 0 && currentSeatCount >= entry.PerSeatCap)
                return new InteractiveClaimOutcome(InteractiveClaimDecision.SeatCapReached, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "seat_cap_reached");
            if (IsCooldownActive(entry, seatIndex, nowSeconds))
                return new InteractiveClaimOutcome(InteractiveClaimDecision.CooldownActive, key, seatIndex, requestId, entry.Revision, entry.RemainingStock, currentSeatCount, "cooldown_active");
            return null;
        }

        private static bool IsCooldownActive(Entry entry, int seatIndex, double nowSeconds)
        {
            if (entry.CooldownSeconds <= 0d)
                return false;

            double referenceTime = entry.OwnershipPolicy == InteractiveOwnershipPolicy.PerSeatPersonal
                ? (entry.LastClaimTimesBySeat.TryGetValue(seatIndex, out double seatTime) ? seatTime : double.NegativeInfinity)
                : entry.LastGlobalClaimTime;
            return nowSeconds - referenceTime < entry.CooldownSeconds;
        }

        private bool TrySatisfyUnanimous(Entry entry, int seatIndex, int activeEligibleSeatCount)
        {
            int requiredSeats = Math.Max(1, activeEligibleSeatCount);
            bool alreadyReady = entry.UnanimousReadySeats.Contains(seatIndex);
            int projectedCount = entry.UnanimousReadySeats.Count + (alreadyReady ? 0 : 1);
            if (projectedCount >= requiredSeats)
                return true;

            if (!alreadyReady)
            {
                entry.UnanimousReadySeats.Add(seatIndex);
                entry.Revision = entry.Revision == uint.MaxValue ? 1u : entry.Revision + 1u;
                ObjectChanged?.Invoke(entry.ToImmutable(RoomEpoch));
            }
            return false;
        }

        private InteractiveClaimOutcome CommitClaim(
            Entry entry,
            string key,
            int seatIndex,
            ulong requestId,
            double nowSeconds,
            int currentSeatCount,
            Func<InteractiveObjectState, int, InteractiveCommitResult> commitBusinessEffect)
        {
            byte[] receiptPayload = Array.Empty<byte>();
            string diagnostic = string.Empty;
            if (commitBusinessEffect != null)
            {
                InteractiveCommitResult commitResult = commitBusinessEffect(entry.ToImmutable(RoomEpoch), seatIndex);
                if (!commitResult.Succeeded)
                {
                    return new InteractiveClaimOutcome(
                        InteractiveClaimDecision.BusinessRejected,
                        key,
                        seatIndex,
                        requestId,
                        entry.Revision,
                        entry.RemainingStock,
                        currentSeatCount,
                        commitResult.Diagnostic);
                }

                receiptPayload = commitResult.ReceiptPayload;
                diagnostic = commitResult.Diagnostic;
            }

            int nextSeatCount = currentSeatCount + 1;
            entry.SeatClaimCounts[seatIndex] = nextSeatCount;
            entry.LastClaimTimesBySeat[seatIndex] = nowSeconds;
            entry.LastGlobalClaimTime = nowSeconds;
            if (entry.OwnershipPolicy == InteractiveOwnershipPolicy.PartyUnanimous)
            {
                foreach (int readySeat in entry.UnanimousReadySeats)
                {
                    if (readySeat == seatIndex) continue;
                    entry.SeatClaimCounts[readySeat] = GetSeatCount(entry, readySeat) + 1;
                    entry.LastClaimTimesBySeat[readySeat] = nowSeconds;
                }
                entry.UnanimousReadySeats.Clear();
            }

            if (entry.OwnershipPolicy != InteractiveOwnershipPolicy.PerSeatPersonal && entry.RemainingStock > 0)
            {
                entry.RemainingStock--;
                if (entry.RemainingStock == 0)
                    entry.IsRetired = true;
            }

            entry.Revision = entry.Revision == uint.MaxValue ? 1u : entry.Revision + 1u;
            ObjectChanged?.Invoke(entry.ToImmutable(RoomEpoch));

            return new InteractiveClaimOutcome(
                InteractiveClaimDecision.Accepted,
                key,
                seatIndex,
                requestId,
                entry.Revision,
                entry.RemainingStock,
                nextSeatCount,
                diagnostic,
                receiptPayload);
        }

        public bool TryApplyClientDelta(InteractiveObjectState delta)
        {
            if (delta == null || delta.RoomEpoch != RoomEpoch)
                return false;

            if (_entries.TryGetValue(delta.ObjectId, out Entry existing) &&
                delta.Revision <= existing.Revision)
            {
                return false;
            }

            var updated = FromImmutable(delta);
            _entries[delta.ObjectId] = updated;
            ObjectChanged?.Invoke(delta);
            return true;
        }

        public bool TryApplyClientBaseline(uint roomEpoch, IReadOnlyList<InteractiveObjectState> states)
        {
            if (roomEpoch == 0u || roomEpoch < RoomEpoch)
                return false;

            BeginRoom(roomEpoch);
            if (states != null)
            {
                for (int i = 0; i < states.Count; i++)
                {
                    InteractiveObjectState state = states[i];
                    if (state == null || state.RoomEpoch != roomEpoch)
                        continue;

                    _entries[state.ObjectId] = FromImmutable(state);
                    ObjectChanged?.Invoke(state);
                }
            }
            return true;
        }

        public bool TryGetState(string objectId, out InteractiveObjectState state)
        {
            state = null;
            if (string.IsNullOrWhiteSpace(objectId))
                return false;
            if (!_entries.TryGetValue(objectId.Trim(), out Entry entry))
                return false;

            state = entry.ToImmutable(RoomEpoch);
            return true;
        }

        public InteractiveObjectState[] CopyBaseline()
        {
            if (_entries.Count == 0)
                return Array.Empty<InteractiveObjectState>();

            var list = new InteractiveObjectState[_entries.Count];
            int i = 0;
            foreach (Entry entry in _entries.Values)
                list[i++] = entry.ToImmutable(RoomEpoch);
            Array.Sort(list, (a, b) => StringComparer.Ordinal.Compare(a.ObjectId, b.ObjectId));
            return list;
        }

        private void RecordCommittedClaim(int seatIndex, ulong requestId, InteractiveClaimOutcome outcome)
        {
            if (!_historyBySeat.TryGetValue(seatIndex, out SeatClaimLedger ledger))
            {
                ledger = new SeatClaimLedger();
                _historyBySeat[seatIndex] = ledger;
            }

            if (!ledger.Outcomes.ContainsKey(requestId))
            {
                while (ledger.Outcomes.Count >= _maxHistoryPerSeat && ledger.Order.Count > 0)
                    ledger.Outcomes.Remove(ledger.Order.Dequeue());
                ledger.Order.Enqueue(requestId);
            }

            ledger.Outcomes[requestId] = outcome;
        }

        private static int GetSeatCount(Entry entry, int seatIndex) =>
            entry.SeatClaimCounts.TryGetValue(seatIndex, out int count) ? count : 0;

        private static Entry FromImmutable(InteractiveObjectState state)
        {
            var entry = new Entry
            {
                ObjectId = state.ObjectId,
                KindId = state.KindId,
                Origin = state.Origin,
                OwnershipPolicy = state.OwnershipPolicy,
                Revision = state.Revision,
                RemainingStock = state.RemainingStock,
                PerSeatCap = state.PerSeatCap,
                CooldownSeconds = state.CooldownSeconds,
                Price = state.Price,
                IsRetired = state.IsRetired,
                RestrictedActor = state.RestrictedActor,
                Metadata = state.CopyMetadata()
            };
            foreach (KeyValuePair<int, int> kv in state.SeatClaimCounts)
                entry.SeatClaimCounts[kv.Key] = kv.Value;
            for (int i = 0; i < state.UnanimousReadySeats.Count; i++)
                entry.UnanimousReadySeats.Add(state.UnanimousReadySeats[i]);
            return entry;
        }
    }
}
