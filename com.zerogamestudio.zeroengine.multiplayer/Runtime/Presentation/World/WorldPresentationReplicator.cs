using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Presentation
{
    public interface IWorldPresentationTransport
    {
        void SendBatch(in WorldPresentationBatch batch, WorldPresentationReliability reliability);
    }

    public interface IWorldPresentationSink
    {
        bool IsAnchorReady(WorldPresentationAnchor anchor);
        bool TryPlayCue(in WorldPresentationCue cue, float elapsedSeconds, uint adoptedPredictionViewId);
        bool TryApplyLease(in WorldPresentationLeaseSnapshot lease, float elapsedSeconds);
        void EndLease(uint instanceId, in WorldPresentationLeaseSnapshot terminal);
        void CancelPredictionView(uint localViewId);
        bool IsPredictionViewAlive(uint localViewId);
        void ClearAll();
    }

    public readonly struct WorldPresentationCueRequest
    {
        public WorldPresentationCueRequest(
            string recipeId,
            WorldPresentationPose pose,
            WorldPresentationAnchor anchor,
            uint seed = 0u,
            WorldPresentationCause cause = default,
            WorldPresentationPriority priority = WorldPresentationPriority.Cosmetic,
            WorldPresentationReliability reliability = WorldPresentationReliability.Unreliable,
            float playbackSpeed = 1f,
            WorldPresentationFlags flags = WorldPresentationFlags.None,
            byte[] metadata = null)
        {
            RecipeId = recipeId ?? string.Empty;
            Pose = pose;
            Anchor = anchor;
            Seed = seed;
            Cause = cause;
            Priority = priority;
            Reliability = reliability;
            PlaybackSpeed = playbackSpeed;
            Flags = flags;
            Metadata = metadata;
        }

        public string RecipeId { get; }
        public WorldPresentationPose Pose { get; }
        public WorldPresentationAnchor Anchor { get; }
        public uint Seed { get; }
        public WorldPresentationCause Cause { get; }
        public WorldPresentationPriority Priority { get; }
        public WorldPresentationReliability Reliability { get; }
        public float PlaybackSpeed { get; }
        public WorldPresentationFlags Flags { get; }
        public byte[] Metadata { get; }
    }

    public readonly struct WorldPresentationLeaseRequest
    {
        public WorldPresentationLeaseRequest(
            string recipeId,
            WorldPresentationPose pose,
            WorldPresentationAnchor anchor,
            uint seed = 0u,
            WorldPresentationCause cause = default,
            WorldPresentationPriority priority = WorldPresentationPriority.Combat,
            float ageSeconds = 0f,
            float playbackSpeed = 1f,
            WorldPresentationFlags flags = WorldPresentationFlags.None,
            byte[] visualPayload = null,
            byte[] clockPayload = null)
        {
            RecipeId = recipeId ?? string.Empty;
            Pose = pose;
            Anchor = anchor;
            Seed = seed;
            Cause = cause;
            Priority = priority;
            AgeSeconds = ageSeconds;
            PlaybackSpeed = playbackSpeed;
            Flags = flags;
            VisualPayload = visualPayload;
            ClockPayload = clockPayload;
        }

        public string RecipeId { get; }
        public WorldPresentationPose Pose { get; }
        public WorldPresentationAnchor Anchor { get; }
        public uint Seed { get; }
        public WorldPresentationCause Cause { get; }
        public WorldPresentationPriority Priority { get; }
        public float AgeSeconds { get; }
        public float PlaybackSpeed { get; }
        public WorldPresentationFlags Flags { get; }
        public byte[] VisualPayload { get; }
        public byte[] ClockPayload { get; }
    }

    public sealed class WorldPresentationReplicatorOptions
    {
        public int MaximumActiveLeases { get; set; } = 128;
        public int MaximumLeaseTombstones { get; set; } = 256;
        public int MaximumCuesPerFlush { get; set; } = 48;
        public int MaximumRecentCueIds { get; set; } = 256;
        public int MaximumQueuedBatches { get; set; } = 16;
        public int MaximumPredictionEntries { get; set; } = 128;
        public float MaximumElapsedCatchupSeconds { get; set; } = 0.25f;
        public float AnchorWaitTimeoutSeconds { get; set; } = 1.0f;
        public float PredictionUnconfirmedTimeoutSeconds { get; set; } = 2.0f;
        public float PredictionReceiptTimeoutSeconds { get; set; } = 8.0f;
    }

    /// <summary>
    /// Transport-neutral world presentation replicator separating fire-and-forget Cues (no 50ms polling,
    /// no baseline replay, split Reliable/Unreliable channels) from persistent Leases (Begin/Change/End,
    /// per-instance revision ordering, and late-join baseline recovery).
    /// </summary>
    public sealed class WorldPresentationReplicator
    {
        private sealed class WaitingCue
        {
            public WorldPresentationCue Cue;
            public float ElapsedSeconds;
            public float WaitSeconds;
        }

        private sealed class WaitingLease
        {
            public WorldPresentationLeaseSnapshot Lease;
            public float ElapsedSeconds;
            public float WaitSeconds;
            public bool Reported;
        }

        private readonly WorldPresentationReplicatorOptions _options;
        private readonly IWorldPresentationTransport _transport;
        private readonly IWorldPresentationSink _sink;
        private readonly ReplicatedLeaseLedger _ledger;
        private readonly WorldPresentationPredictionTracker _predictions;
        private readonly WorldPresentationCounters _counters = new WorldPresentationCounters();

        // Authority state
        private readonly Dictionary<uint, WorldPresentationLeaseSnapshot> _authorityLeases =
            new Dictionary<uint, WorldPresentationLeaseSnapshot>();
        private readonly List<WorldPresentationCue> _outgoingReliableCues = new List<WorldPresentationCue>();
        private readonly List<WorldPresentationCue> _outgoingUnreliableCues = new List<WorldPresentationCue>();
        private readonly List<WorldPresentationLeaseSnapshot> _outgoingReliableLeases = new List<WorldPresentationLeaseSnapshot>();
        private readonly List<WorldPresentationLeaseSnapshot> _outgoingUnreliableLeases = new List<WorldPresentationLeaseSnapshot>();

        // Client state
        private readonly Queue<WorldPresentationBatch> _incomingQueue = new Queue<WorldPresentationBatch>();
        private readonly Dictionary<uint, WorldPresentationLeaseSnapshot> _clientLeases =
            new Dictionary<uint, WorldPresentationLeaseSnapshot>();
        private readonly Dictionary<uint, uint> _clientLeaseSequences = new Dictionary<uint, uint>();
        private readonly HashSet<uint> _seenCueIds = new HashSet<uint>();
        private readonly Queue<uint> _seenCueOrder = new Queue<uint>();
        private readonly List<WaitingCue> _waitingCues = new List<WaitingCue>();
        private readonly Dictionary<uint, WaitingLease> _waitingLeases = new Dictionary<uint, WaitingLease>();
        private readonly HashSet<uint> _baselineScratch = new HashSet<uint>();
        private readonly List<uint> _expiredIdsScratch = new List<uint>();

        private uint _epoch;
        private bool _isAuthority;
        private bool _enabled;
        private uint _nextEventId;
        private uint _nextLeaseId;
        private uint _sendSequence;
        private uint _barrierSequence;

        public WorldPresentationReplicator(
            IWorldPresentationTransport transport,
            IWorldPresentationSink sink,
            WorldPresentationReplicatorOptions options = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _options = options ?? new WorldPresentationReplicatorOptions();
            if (_options.MaximumActiveLeases <= 0 || _options.MaximumLeaseTombstones <= 0 ||
                _options.MaximumCuesPerFlush <= 0 || _options.MaximumRecentCueIds <= 0 ||
                _options.MaximumQueuedBatches <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options));
            }

            _ledger = new ReplicatedLeaseLedger(_options.MaximumActiveLeases, _options.MaximumLeaseTombstones);
            _predictions = new WorldPresentationPredictionTracker(_options.MaximumPredictionEntries);
        }

        public uint Epoch => _epoch;
        public bool IsAuthority => _isAuthority;
        public bool IsEnabled => _enabled;
        public int ActiveAuthorityLeaseCount => _authorityLeases.Count;
        public int ActiveClientLeaseCount => _clientLeases.Count;
        public int PendingCueCount => _waitingCues.Count;
        public int PendingLeaseCount => _waitingLeases.Count;

        public WorldPresentationDiagnosticsSnapshot CaptureDiagnostics() =>
            _counters.Snapshot(_isAuthority ? _authorityLeases.Count : _clientLeases.Count);

        public void ResetDiagnostics() => _counters.Reset();

        public void Configure(uint epoch, bool isAuthority, bool enabled, uint authorityTick = 0u)
        {
            bool epochChanged = _epoch != epoch;
            bool roleChanged = _isAuthority != isAuthority;
            bool disabling = _isAuthority && _enabled && (!enabled || epoch == 0u);

            if (disabling && _epoch != 0u)
            {
                ClearAuthorityBuffers();
                SendBatchInternal(
                    _epoch,
                    authorityTick,
                    enabled: false,
                    isBaseline: false,
                    Array.Empty<WorldPresentationCue>(),
                    Array.Empty<WorldPresentationLeaseSnapshot>(),
                    WorldPresentationReliability.Reliable);
            }

            if (epochChanged || roleChanged)
            {
                ClearAuthorityState();
                ClearClientState();
                _epoch = epoch;
                _isAuthority = isAuthority;
                _nextEventId = 0u;
                _nextLeaseId = 0u;
                _sendSequence = 0u;
                _barrierSequence = 0u;
                _ledger.Reset(epoch);
            }

            _enabled = enabled && epoch != 0u;
            if (!_enabled && !isAuthority)
            {
                ClearClientViewsOnly();
            }
        }

        public bool TryEmitCue(
            in WorldPresentationCueRequest request,
            uint authorityTick,
            out uint eventId,
            out WorldPresentationRejectReason rejection)
        {
            eventId = 0u;
            if (!_isAuthority)
            {
                rejection = WorldPresentationRejectReason.NotAuthority;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            if (!_enabled || _epoch == 0u)
            {
                rejection = WorldPresentationRejectReason.GateDisabled;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            if (string.IsNullOrWhiteSpace(request.RecipeId))
            {
                rejection = WorldPresentationRejectReason.MissingRecipe;
                _counters.RecordRejection(rejection);
                return false;
            }

            if (!request.Anchor.IsValid)
            {
                rejection = WorldPresentationRejectReason.InvalidAnchor;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            uint id = NextNonZero(ref _nextEventId);
            uint seed = request.Seed != 0u
                ? request.Seed
                : (request.Cause.IsValid ? request.Cause.DeriveSeed() : WorldPresentationCause.DeriveDeterministicSeed(id, 0u));
            var cue = new WorldPresentationCue(
                _epoch,
                id,
                authorityTick,
                request.RecipeId,
                seed,
                request.Pose,
                request.Anchor,
                request.Cause,
                request.Priority,
                request.Reliability,
                request.PlaybackSpeed,
                request.Flags,
                request.Metadata);

            if (!cue.IsValid)
            {
                rejection = WorldPresentationRejectReason.InvalidPayload;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            List<WorldPresentationCue> target = request.Reliability == WorldPresentationReliability.Reliable
                ? _outgoingReliableCues
                : _outgoingUnreliableCues;

            int totalQueued = _outgoingReliableCues.Count + _outgoingUnreliableCues.Count;
            if (totalQueued >= _options.MaximumCuesPerFlush)
            {
                if (!TryEvictLowerPriorityCue(cue.Priority))
                {
                    rejection = WorldPresentationRejectReason.BudgetExceeded;
                    _counters.RecordRejection(rejection, request.RecipeId);
                    return false;
                }
            }

            target.Add(cue);
            _counters.LogicalCuesEmitted++;
            eventId = id;
            rejection = WorldPresentationRejectReason.None;
            return true;
        }

        public bool TryBeginLease(
            in WorldPresentationLeaseRequest request,
            uint authorityTick,
            out uint instanceId,
            out WorldPresentationRejectReason rejection)
        {
            instanceId = 0u;
            if (!_isAuthority)
            {
                rejection = WorldPresentationRejectReason.NotAuthority;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            if (!_enabled || _epoch == 0u)
            {
                rejection = WorldPresentationRejectReason.GateDisabled;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            if (string.IsNullOrWhiteSpace(request.RecipeId))
            {
                rejection = WorldPresentationRejectReason.MissingRecipe;
                _counters.RecordRejection(rejection);
                return false;
            }

            if (!request.Anchor.IsValid)
            {
                rejection = WorldPresentationRejectReason.InvalidAnchor;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            if (_authorityLeases.Count >= _options.MaximumActiveLeases)
            {
                rejection = WorldPresentationRejectReason.BudgetExceeded;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            uint id = NextNonZero(ref _nextLeaseId);
            uint seed = request.Seed != 0u
                ? request.Seed
                : (request.Cause.IsValid ? request.Cause.DeriveSeed() : WorldPresentationCause.DeriveDeterministicSeed(id, 0u));

            var snapshot = new WorldPresentationLeaseSnapshot(
                _epoch,
                id,
                1u,
                ReplicatedLeaseOperation.Begin,
                authorityTick,
                request.RecipeId,
                seed,
                request.Pose,
                request.Anchor,
                request.Cause,
                request.Priority,
                request.AgeSeconds,
                request.PlaybackSpeed,
                request.Flags,
                request.VisualPayload,
                request.ClockPayload);

            if (!snapshot.IsValid)
            {
                rejection = WorldPresentationRejectReason.InvalidPayload;
                _counters.RecordRejection(rejection, request.RecipeId);
                return false;
            }

            _authorityLeases[id] = snapshot;
            _outgoingReliableLeases.Add(snapshot);
            _counters.LogicalLeasesBegun++;
            instanceId = id;
            rejection = WorldPresentationRejectReason.None;
            return true;
        }

        public bool TryUpdateLease(
            uint instanceId,
            uint authorityTick,
            WorldPresentationPose pose,
            WorldPresentationAnchor anchor,
            float ageSeconds,
            float playbackSpeed,
            WorldPresentationFlags flags,
            out WorldPresentationRejectReason rejection,
            byte[] visualPayload = null,
            byte[] clockPayload = null,
            WorldPresentationReliability reliability = WorldPresentationReliability.Unreliable)
        {
            if (!_isAuthority)
            {
                rejection = WorldPresentationRejectReason.NotAuthority;
                _counters.RecordRejection(rejection);
                return false;
            }

            if (!_enabled || _epoch == 0u)
            {
                rejection = WorldPresentationRejectReason.GateDisabled;
                _counters.RecordRejection(rejection);
                return false;
            }

            if (!_authorityLeases.TryGetValue(instanceId, out WorldPresentationLeaseSnapshot previous))
            {
                rejection = WorldPresentationRejectReason.DuplicateOrStale;
                _counters.RecordRejection(rejection);
                return false;
            }

            uint nextRevision = NextNonZero(previous.Revision);
            var updated = new WorldPresentationLeaseSnapshot(
                _epoch,
                instanceId,
                nextRevision,
                ReplicatedLeaseOperation.Change,
                authorityTick,
                previous.RecipeId,
                previous.Seed,
                pose,
                anchor,
                previous.Cause,
                previous.Priority,
                ageSeconds,
                playbackSpeed,
                flags,
                visualPayload,
                clockPayload);

            if (!updated.IsValid)
            {
                rejection = WorldPresentationRejectReason.InvalidPayload;
                _counters.RecordRejection(rejection, previous.RecipeId);
                return false;
            }

            _authorityLeases[instanceId] = updated;
            List<WorldPresentationLeaseSnapshot> queue = reliability == WorldPresentationReliability.Reliable
                ? _outgoingReliableLeases
                : _outgoingUnreliableLeases;
            ReplaceOrAddLease(queue, updated);
            _counters.LeaseChangesPublished++;
            rejection = WorldPresentationRejectReason.None;
            return true;
        }

        public bool EndLease(uint instanceId, uint authorityTick)
        {
            if (!_isAuthority || !_authorityLeases.Remove(instanceId, out WorldPresentationLeaseSnapshot previous))
            {
                return false;
            }

            uint nextRevision = NextNonZero(previous.Revision);
            var terminal = new WorldPresentationLeaseSnapshot(
                _epoch,
                instanceId,
                nextRevision,
                ReplicatedLeaseOperation.End,
                authorityTick,
                previous.RecipeId,
                previous.Seed,
                previous.Pose,
                previous.Anchor,
                previous.Cause,
                previous.Priority,
                previous.AgeSeconds,
                previous.PlaybackSpeed,
                previous.Flags | WorldPresentationFlags.Hidden);

            RemoveLeaseFromQueue(_outgoingUnreliableLeases, instanceId);
            ReplaceOrAddLease(_outgoingReliableLeases, terminal);
            _counters.LeasesEnded++;
            return true;
        }

        public void Flush(uint authorityTick)
        {
            if (!_isAuthority || !_enabled || _epoch == 0u)
            {
                return;
            }

            FlushSplitBatches(_outgoingReliableCues, _outgoingReliableLeases, authorityTick, WorldPresentationReliability.Reliable);
            FlushSplitBatches(_outgoingUnreliableCues, _outgoingUnreliableLeases, authorityTick, WorldPresentationReliability.Unreliable);
        }

        public void FlushBaseline(uint authorityTick)
        {
            if (!_isAuthority || !_enabled || _epoch == 0u)
            {
                return;
            }

            var baseline = new List<WorldPresentationLeaseSnapshot>(_authorityLeases.Count);
            foreach (WorldPresentationLeaseSnapshot lease in _authorityLeases.Values)
            {
                baseline.Add(new WorldPresentationLeaseSnapshot(
                    _epoch,
                    lease.InstanceId,
                    lease.Revision,
                    ReplicatedLeaseOperation.Begin,
                    authorityTick,
                    lease.RecipeId,
                    lease.Seed,
                    lease.Pose,
                    lease.Anchor,
                    lease.Cause,
                    lease.Priority,
                    lease.AgeSeconds,
                    lease.PlaybackSpeed,
                    lease.Flags,
                    lease.VisualPayload,
                    lease.ClockPayload));
            }

            int offset = 0;
            do
            {
                int count = Math.Min(WorldPresentationBatch.MaximumLeasesPerBatch, baseline.Count - offset);
                WorldPresentationLeaseSnapshot[] slice = count == 0
                    ? Array.Empty<WorldPresentationLeaseSnapshot>()
                    : baseline.GetRange(offset, count).ToArray();
                SendBatchInternal(
                    _epoch,
                    authorityTick,
                    enabled: true,
                    isBaseline: offset == 0 && count == baseline.Count,
                    Array.Empty<WorldPresentationCue>(),
                    slice,
                    WorldPresentationReliability.Reliable);
                offset += count;
            } while (offset < baseline.Count);

            _counters.BaselinesSent++;
        }

        public bool TryRegisterPrediction(
            int actorId,
            in WorldPresentationCause cause,
            string recipeId,
            uint localViewId,
            float nowSeconds)
        {
            if (_isAuthority || !_enabled || _epoch == 0u || !cause.IsValid)
            {
                return false;
            }

            var key = new WorldPresentationPredictionKey(_epoch, actorId, cause.InputSequence, cause.Slot, cause.Cue, recipeId);
            if (!_predictions.TryBegin(key, localViewId, nowSeconds, _sink.CancelPredictionView))
            {
                return false;
            }

            _counters.PredictionsStarted++;
            return true;
        }

        public void CancelPredictionsForInput(int actorId, uint inputSequence, byte slot)
        {
            _counters.PredictionsCancelled += _predictions.CancelForInput(actorId, inputSequence, slot, _sink.CancelPredictionView);
        }

        public void ReceiveBatch(WorldPresentationBatch batch)
        {
            if (!batch.IsValid)
            {
                _counters.RecordRejection(WorldPresentationRejectReason.InvalidPayload);
                return;
            }

            if (_incomingQueue.Count >= _options.MaximumQueuedBatches)
            {
                _counters.RecordRejection(WorldPresentationRejectReason.BudgetExceeded);
                return;
            }

            _incomingQueue.Enqueue(batch);
            _counters.CuesReceived += batch.Cues.Length;
            _counters.LeasesReceived += batch.Leases.Length;
        }

        public void Step(float deltaSeconds, float nowSeconds, uint currentTick, float tickDeltaSeconds)
        {
            float safeDelta = deltaSeconds > 0f && !float.IsNaN(deltaSeconds) && !float.IsInfinity(deltaSeconds) ? deltaSeconds : 0f;

            _counters.PredictionsExpired += _predictions.Prune(
                nowSeconds,
                _options.PredictionUnconfirmedTimeoutSeconds,
                _options.PredictionReceiptTimeoutSeconds,
                _sink.IsPredictionViewAlive,
                _sink.CancelPredictionView);

            int pending = _incomingQueue.Count;
            while (pending-- > 0)
            {
                WorldPresentationBatch batch = _incomingQueue.Dequeue();
                if (_epoch != 0u && MessageSequenceGate.IsNewer(batch.Epoch, _epoch))
                {
                    _incomingQueue.Enqueue(batch);
                    continue;
                }

                ApplyBatch(in batch, nowSeconds, currentTick, tickDeltaSeconds);
            }

            RetryWaitingCues(safeDelta, nowSeconds);
            RetryWaitingLeases(safeDelta);
        }

        private void ApplyBatch(in WorldPresentationBatch batch, float nowSeconds, uint currentTick, float tickDeltaSeconds)
        {
            if (batch.Epoch != _epoch || _epoch == 0u)
            {
                _counters.RecordRejection(WorldPresentationRejectReason.StaleEpoch);
                return;
            }

            // Baselines and disable packets act as barriers; independent delta packets are ordered
            // per instance/event so reordered independent cues/leases are never lost.
            if (_barrierSequence != 0u && !MessageSequenceGate.IsNewer(batch.Sequence, _barrierSequence))
            {
                _counters.RecordRejection(WorldPresentationRejectReason.DuplicateOrStale);
                return;
            }

            if (batch.IsBaseline || !batch.Enabled)
            {
                _barrierSequence = batch.Sequence;
            }

            if (!batch.Enabled)
            {
                ClearClientViewsOnly();
                _ledger.Reset(_epoch);
                return;
            }

            float elapsed = ComputeElapsedCatchup(batch.AuthorityTick, currentTick, tickDeltaSeconds);

            for (int i = 0; i < batch.Cues.Length; i++)
            {
                ApplyCue(in batch.Cues[i], elapsed, nowSeconds);
            }

            _baselineScratch.Clear();
            for (int i = 0; i < batch.Leases.Length; i++)
            {
                WorldPresentationLeaseSnapshot lease = batch.Leases[i];
                if (batch.IsBaseline)
                {
                    _baselineScratch.Add(lease.InstanceId);
                }

                bool accepted = batch.IsBaseline
                    ? _ledger.AcceptBaseline(lease.ToLeaseUpdate())
                    : _ledger.Accept(lease.ToLeaseUpdate());
                if (!accepted)
                {
                    _counters.RecordRejection(WorldPresentationRejectReason.DuplicateOrStale, lease.RecipeId);
                    continue;
                }

                if (lease.Operation == ReplicatedLeaseOperation.End)
                {
                    RemoveClientLease(lease.InstanceId, in lease);
                    if (lease.Cause.IsValid)
                    {
                        var predKey = new WorldPresentationPredictionKey(
                            _epoch, lease.Cause.ActorId, lease.Cause.InputSequence, lease.Cause.Slot, lease.Cause.Cue, lease.RecipeId);
                        _predictions.ConfirmTerminal(predKey, nowSeconds, _sink.CancelPredictionView);
                    }
                    continue;
                }

                _clientLeases[lease.InstanceId] = lease;
                _clientLeaseSequences[lease.InstanceId] = batch.Sequence;
                TryDispatchLease(in lease, elapsed);
            }

            if (!batch.IsBaseline)
            {
                return;
            }

            _counters.BaselinesReceived++;
            _expiredIdsScratch.Clear();
            foreach (uint id in _clientLeases.Keys)
            {
                // Protect instances updated by a newer delta sequence than this baseline packet.
                if (!_baselineScratch.Contains(id) &&
                    (!_clientLeaseSequences.TryGetValue(id, out uint stamp) || !MessageSequenceGate.IsNewer(stamp, batch.Sequence)))
                {
                    _expiredIdsScratch.Add(id);
                }
            }

            for (int i = 0; i < _expiredIdsScratch.Count; i++)
            {
                uint id = _expiredIdsScratch[i];
                WorldPresentationLeaseSnapshot existing = _clientLeases[id];
                var terminal = new WorldPresentationLeaseSnapshot(
                    _epoch,
                    existing.InstanceId,
                    NextNonZero(existing.Revision),
                    ReplicatedLeaseOperation.End,
                    batch.AuthorityTick,
                    existing.RecipeId,
                    existing.Seed,
                    existing.Pose,
                    existing.Anchor,
                    existing.Cause,
                    existing.Priority,
                    existing.AgeSeconds,
                    existing.PlaybackSpeed,
                    existing.Flags | WorldPresentationFlags.Hidden);
                RemoveClientLease(id, in terminal);
                _ledger.Accept(terminal.ToLeaseUpdate());
            }
        }

        private void ApplyCue(in WorldPresentationCue cue, float elapsedSeconds, float nowSeconds)
        {
            if (!_seenCueIds.Add(cue.EventId))
            {
                _counters.RecordRejection(WorldPresentationRejectReason.DuplicateOrStale, cue.RecipeId);
                return;
            }

            _seenCueOrder.Enqueue(cue.EventId);
            while (_seenCueOrder.Count > _options.MaximumRecentCueIds)
            {
                _seenCueIds.Remove(_seenCueOrder.Dequeue());
            }

            if (cue.Anchor.IsAttached && !_sink.IsAnchorReady(cue.Anchor))
            {
                if (_waitingCues.Count < _options.MaximumCuesPerFlush * 2)
                {
                    _waitingCues.Add(new WaitingCue { Cue = cue, ElapsedSeconds = elapsedSeconds, WaitSeconds = 0f });
                }
                else
                {
                    _counters.RecordRejection(WorldPresentationRejectReason.BudgetExceeded, cue.RecipeId);
                }
                return;
            }

            DispatchCueNow(in cue, elapsedSeconds, nowSeconds);
        }

        private void DispatchCueNow(in WorldPresentationCue cue, float elapsedSeconds, float nowSeconds)
        {
            uint adoptedViewId = 0u;
            if (cue.Cause.IsValid)
            {
                var key = new WorldPresentationPredictionKey(
                    _epoch, cue.Cause.ActorId, cue.Cause.InputSequence, cue.Cause.Slot, cue.Cause.Cue, cue.RecipeId);
                WorldPresentationPredictionResolution resolution = _predictions.ResolveAuthority(
                    key, nowSeconds, out adoptedViewId, _sink.CancelPredictionView);
                if (resolution == WorldPresentationPredictionResolution.AlreadyCompletedLocally)
                {
                    _counters.PredictionsConfirmed++;
                    return;
                }

                if (resolution == WorldPresentationPredictionResolution.AdoptLocal)
                {
                    _counters.PredictionsConfirmed++;
                }
            }

            if (_sink.TryPlayCue(in cue, elapsedSeconds, adoptedViewId))
            {
                _counters.CuesPlayed++;
                return;
            }

            if (adoptedViewId != 0u)
            {
                _sink.CancelPredictionView(adoptedViewId);
                if (_sink.TryPlayCue(in cue, elapsedSeconds, 0u))
                {
                    _counters.CuesPlayed++;
                    return;
                }
            }

            _counters.RecordRejection(WorldPresentationRejectReason.PlaybackFailed, cue.RecipeId);
        }

        private void TryDispatchLease(in WorldPresentationLeaseSnapshot lease, float elapsedSeconds)
        {
            if (lease.Anchor.IsAttached && !_sink.IsAnchorReady(lease.Anchor))
            {
                _waitingLeases[lease.InstanceId] = new WaitingLease { Lease = lease, ElapsedSeconds = elapsedSeconds, WaitSeconds = 0f };
                return;
            }

            _waitingLeases.Remove(lease.InstanceId);
            if (!_sink.TryApplyLease(in lease, elapsedSeconds))
            {
                _counters.RecordRejection(WorldPresentationRejectReason.PlaybackFailed, lease.RecipeId);
            }
        }

        private void RetryWaitingCues(float deltaSeconds, float nowSeconds)
        {
            for (int i = _waitingCues.Count - 1; i >= 0; i--)
            {
                WaitingCue entry = _waitingCues[i];
                entry.ElapsedSeconds += deltaSeconds;
                entry.WaitSeconds += deltaSeconds;
                if (_sink.IsAnchorReady(entry.Cue.Anchor))
                {
                    _waitingCues.RemoveAt(i);
                    DispatchCueNow(in entry.Cue, entry.ElapsedSeconds, nowSeconds);
                }
                else if (entry.WaitSeconds > _options.AnchorWaitTimeoutSeconds)
                {
                    _waitingCues.RemoveAt(i);
                    _counters.RecordRejection(WorldPresentationRejectReason.WaitTimedOut, entry.Cue.RecipeId);
                }
            }
        }

        private void RetryWaitingLeases(float deltaSeconds)
        {
            if (_waitingLeases.Count == 0)
            {
                return;
            }

            _expiredIdsScratch.Clear();
            foreach (uint id in _waitingLeases.Keys)
            {
                _expiredIdsScratch.Add(id);
            }

            for (int i = 0; i < _expiredIdsScratch.Count; i++)
            {
                uint id = _expiredIdsScratch[i];
                if (!_waitingLeases.TryGetValue(id, out WaitingLease entry))
                {
                    continue;
                }

                entry.ElapsedSeconds += deltaSeconds;
                entry.WaitSeconds += deltaSeconds;
                if (_sink.IsAnchorReady(entry.Lease.Anchor))
                {
                    _waitingLeases.Remove(id);
                    if (!_sink.TryApplyLease(in entry.Lease, entry.ElapsedSeconds))
                    {
                        _counters.RecordRejection(WorldPresentationRejectReason.PlaybackFailed, entry.Lease.RecipeId);
                    }
                }
                else if (entry.WaitSeconds > _options.AnchorWaitTimeoutSeconds && !entry.Reported)
                {
                    entry.Reported = true;
                    _counters.RecordRejection(WorldPresentationRejectReason.WaitTimedOut, entry.Lease.RecipeId);
                }
            }
        }

        private void RemoveClientLease(uint instanceId, in WorldPresentationLeaseSnapshot terminal)
        {
            _waitingLeases.Remove(instanceId);
            _clientLeases.Remove(instanceId);
            _clientLeaseSequences.Remove(instanceId);
            _sink.EndLease(instanceId, in terminal);
        }

        private void FlushSplitBatches(
            List<WorldPresentationCue> cues,
            List<WorldPresentationLeaseSnapshot> leases,
            uint authorityTick,
            WorldPresentationReliability reliability)
        {
            if (cues.Count == 0 && leases.Count == 0)
            {
                return;
            }

            int cueOffset = 0;
            int leaseOffset = 0;
            while (cueOffset < cues.Count || leaseOffset < leases.Count)
            {
                int cueCount = Math.Min(WorldPresentationBatch.MaximumCuesPerBatch, cues.Count - cueOffset);
                int leaseCount = Math.Min(WorldPresentationBatch.MaximumLeasesPerBatch, leases.Count - leaseOffset);
                WorldPresentationCue[] cueSlice = cueCount == 0
                    ? Array.Empty<WorldPresentationCue>()
                    : cues.GetRange(cueOffset, cueCount).ToArray();
                WorldPresentationLeaseSnapshot[] leaseSlice = leaseCount == 0
                    ? Array.Empty<WorldPresentationLeaseSnapshot>()
                    : leases.GetRange(leaseOffset, leaseCount).ToArray();

                SendBatchInternal(_epoch, authorityTick, enabled: true, isBaseline: false, cueSlice, leaseSlice, reliability);
                cueOffset += cueCount;
                leaseOffset += leaseCount;
            }

            cues.Clear();
            leases.Clear();
        }

        private void SendBatchInternal(
            uint epoch,
            uint authorityTick,
            bool enabled,
            bool isBaseline,
            WorldPresentationCue[] cues,
            WorldPresentationLeaseSnapshot[] leases,
            WorldPresentationReliability reliability)
        {
            uint sequence = NextNonZero(ref _sendSequence);
            var batch = new WorldPresentationBatch(epoch, sequence, authorityTick, enabled, isBaseline, cues, leases, reliability);
            _transport.SendBatch(in batch, reliability);
            if (reliability == WorldPresentationReliability.Reliable)
            {
                _counters.BatchesSentReliable++;
            }
            else
            {
                _counters.BatchesSentUnreliable++;
            }

            _counters.EstimatedBytesSent += batch.EstimateWireBytes();
        }

        private bool TryEvictLowerPriorityCue(WorldPresentationPriority incomingPriority)
        {
            if (TryEvictFromList(_outgoingUnreliableCues, incomingPriority))
            {
                return true;
            }

            return TryEvictFromList(_outgoingReliableCues, incomingPriority);
        }

        private bool TryEvictFromList(List<WorldPresentationCue> list, WorldPresentationPriority incomingPriority)
        {
            int victimIndex = -1;
            WorldPresentationPriority lowest = incomingPriority;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Priority < lowest)
                {
                    lowest = list[i].Priority;
                    victimIndex = i;
                }
            }

            if (victimIndex < 0)
            {
                return false;
            }

            string evictedRecipe = list[victimIndex].RecipeId;
            list.RemoveAt(victimIndex);
            _counters.RecordRejection(WorldPresentationRejectReason.BudgetExceeded, evictedRecipe);
            return true;
        }

        private float ComputeElapsedCatchup(uint authorityTick, uint currentTick, float tickDeltaSeconds)
        {
            if (authorityTick == 0u || currentTick == 0u || tickDeltaSeconds <= 0f)
            {
                return 0f;
            }

            uint ticks = unchecked(currentTick - authorityTick);
            if (ticks >= 120u)
            {
                return 0f;
            }

            float elapsed = ticks * tickDeltaSeconds;
            return elapsed > _options.MaximumElapsedCatchupSeconds ? _options.MaximumElapsedCatchupSeconds : elapsed;
        }

        private static void ReplaceOrAddLease(List<WorldPresentationLeaseSnapshot> queue, in WorldPresentationLeaseSnapshot snapshot)
        {
            for (int i = 0; i < queue.Count; i++)
            {
                if (queue[i].InstanceId == snapshot.InstanceId)
                {
                    queue[i] = snapshot;
                    return;
                }
            }

            queue.Add(snapshot);
        }

        private static void RemoveLeaseFromQueue(List<WorldPresentationLeaseSnapshot> queue, uint instanceId)
        {
            for (int i = queue.Count - 1; i >= 0; i--)
            {
                if (queue[i].InstanceId == instanceId)
                {
                    queue.RemoveAt(i);
                }
            }
        }

        private void ClearAuthorityBuffers()
        {
            _outgoingReliableCues.Clear();
            _outgoingUnreliableCues.Clear();
            _outgoingReliableLeases.Clear();
            _outgoingUnreliableLeases.Clear();
        }

        private void ClearAuthorityState()
        {
            _authorityLeases.Clear();
            ClearAuthorityBuffers();
        }

        private void ClearClientViewsOnly()
        {
            _waitingCues.Clear();
            _waitingLeases.Clear();
            _clientLeases.Clear();
            _clientLeaseSequences.Clear();
            _seenCueIds.Clear();
            _seenCueOrder.Clear();
            _predictions.Clear(_sink.CancelPredictionView);
            _sink.ClearAll();
        }

        private void ClearClientState()
        {
            _incomingQueue.Clear();
            ClearClientViewsOnly();
        }

        private static uint NextNonZero(ref uint counter)
        {
            counter = unchecked(counter + 1u);
            if (counter == 0u) counter = 1u;
            return counter;
        }

        private static uint NextNonZero(uint value)
        {
            uint next = unchecked(value + 1u);
            return next == 0u ? 1u : next;
        }
    }
}
