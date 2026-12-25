using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZeroEngine.Leaderboards.Delivery;

namespace ZeroEngine.Leaderboards.Trusted
{
    /// <summary>
    /// Platform-neutral, pure-C# trusted leaderboard outbox and receipt delivery state machine.
    /// Zero UnityEngine, zero UniTask, and zero Steam coupling; supports any platform identity
    /// provider implementing <see cref="ILeaderboardIdentityAuthProvider"/>.
    /// </summary>
    public sealed class TrustedLeaderboardDeliveryClient
    {
        public const int CoalesceTargetEvents = 4;
        public static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(8);

        public LeaderboardRunJournal Journal { get; }
        public event Action<string, int> DeliveryFailed;
        public bool EnableProgressBatchCoalescing { get; set; }
        public bool IsRetrying => lastDeliveryFailure != null;

        public bool HasRecordedClear(int roomIndex, string room) =>
            roomIndex > 0 && Journal.lastClearedRoomIndex == roomIndex && Journal.lastClearedRoom == room;

        private readonly ITrustedLeaderboardRunStore store;
        private readonly ITrustedLeaderboardRunTransport transport;
        private readonly Func<CancellationToken, Task<ILeaderboardAuthTicket>> ticketProvider;
        private readonly Func<LeaderboardRunJournal, CancellationToken, Task> confirmCatalog;
        private readonly Func<TimeSpan, CancellationToken, Task> ticketRetryDelay;
        private readonly Func<DateTimeOffset> utcNow;
        private readonly SemaphoreSlim sender = new(1, 1);
        private readonly object synchronousJournalWriteGate = new();
        private readonly Random retryRandom = new(Guid.NewGuid().GetHashCode());

        private bool retrySynchronousJournalWrite;
        private string lastDeliveryFailure;
        private TrustedLeaderboardRequestRejected terminalRejection;
        private TaskCompletionSource<bool> settlementWake;
        private bool settlementUrgent;
        private DateTimeOffset? batchWindowOpenedAtUtc;

        public TrustedLeaderboardDeliveryClient(
            LeaderboardRunJournal journal,
            ITrustedLeaderboardRunStore store,
            ITrustedLeaderboardRunTransport transport,
            ILeaderboardIdentityAuthProvider authProvider = null,
            Func<LeaderboardRunJournal, CancellationToken, Task> confirmCatalog = null,
            Func<TimeSpan, CancellationToken, Task> ticketRetryDelay = null,
            bool enableProgressBatchCoalescing = false,
            Func<DateTimeOffset> utcNow = null)
            : this(
                journal,
                store,
                transport,
                authProvider != null ? authProvider.AcquireTicketAsync : (Func<CancellationToken, Task<ILeaderboardAuthTicket>>)null,
                confirmCatalog,
                ticketRetryDelay,
                enableProgressBatchCoalescing,
                utcNow)
        {
        }

        public TrustedLeaderboardDeliveryClient(
            LeaderboardRunJournal journal,
            ITrustedLeaderboardRunStore store,
            ITrustedLeaderboardRunTransport transport,
            Func<CancellationToken, Task<ILeaderboardAuthTicket>> ticketProvider,
            Func<LeaderboardRunJournal, CancellationToken, Task> confirmCatalog = null,
            Func<TimeSpan, CancellationToken, Task> ticketRetryDelay = null,
            bool enableProgressBatchCoalescing = false,
            Func<DateTimeOffset> utcNow = null)
        {
            Journal = journal ?? throw new ArgumentNullException(nameof(journal));
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            this.ticketProvider = ticketProvider;
            this.confirmCatalog = confirmCatalog;
            this.ticketRetryDelay = ticketRetryDelay;
            EnableProgressBatchCoalescing = enableProgressBatchCoalescing;
            this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

            NormalizeJournal(Journal);
        }

        public static void NormalizeJournal(LeaderboardRunJournal journal)
        {
            if (journal == null)
                return;

            // Unity JsonUtility can materialize a serialized null class as an empty object.
            if (journal.pendingStart != null && string.IsNullOrEmpty(journal.pendingStart.clientRunId))
                journal.pendingStart = null;
            if (journal.pendingStart != null)
                journal.pendingStart.ticket = null;
            if (journal.receipt != null && (!Valid(journal.receipt) || !IsHex(journal.receipt.token, 64)))
                journal.receipt = null;
            if (journal.inflight != null && journal.inflight.sequence == 0 && string.IsNullOrEmpty(journal.inflight.kind))
                journal.inflight = null;
            if (journal.pending != null)
            {
                foreach (var progress in journal.pending)
                    if (progress != null && progress.evidence?.version != 1)
                        progress.evidence = null;
            }
            if (journal.inflight != null && journal.inflight.evidence?.version != 1)
                journal.inflight.evidence = null;
            if (journal.inflightBatch?.events == null || journal.inflightBatch.sequence <= 0 || journal.inflightBatch.events.Count == 0)
                journal.inflightBatch = null;
            if (journal.inflightBatch != null)
            {
                foreach (var progress in journal.inflightBatch.events)
                    if (progress != null && progress.evidence?.version != 1)
                        progress.evidence = null;
            }
            journal.pending ??= new List<LeaderboardRunEvent>();
        }

        public async Task<LeaderboardRoomCheckpoint> PrepareRoomEntryAsync(int index, string room)
        {
            if (Journal.finishQueued || Journal.locallyRevoked || index <= 0 || string.IsNullOrEmpty(room) ||
                (Journal.receipt?.state != "active" && !HasPendingStart))
                return null;

            var entry = new LeaderboardRoomCheckpoint
            {
                clientRunId = Journal.clientRunId,
                entryId = Guid.NewGuid().ToString("N"),
                roomIndex = index,
                room = room,
                battleMs = Journal.lastBattleMs
            };
            Journal.preparedRoom = entry;
            // The save slot may commit only after the outbox holds this intent, the original
            // start, and all preceding clears. Staging an entry never sends it.
            await PersistJournalAsync();
            return entry;
        }

        public bool CommitPreparedRoom(
            LeaderboardRoomCheckpoint checkpoint,
            int index,
            string room,
            string kind,
            LeaderboardRunEvidence evidence,
            bool deferSave)
        {
            var entry = Journal.preparedRoom;
            if (entry == null || checkpoint == null || !Guid.TryParseExact(entry.entryId, "N", out _) ||
                entry.entryId != checkpoint.entryId || entry.clientRunId != Journal.clientRunId ||
                checkpoint.clientRunId != Journal.clientRunId || entry.roomIndex != index ||
                entry.room != room || Journal.locallyRevoked || Journal.finishQueued ||
                (Journal.receipt?.state != "active" && !HasPendingStart))
                return false;

            // Removing the intent and appending its event share the same outbox snapshot.
            Journal.preparedRoom = null;
            Enqueue("enter", index, room, entry.battleMs, evidence, kind, deferSave);
            return true;
        }

        // Old slots lack a prepared ID. Keep this proposed enter behind existing work and
        // resolve it against the original server receipt before any dispatch.
        public void ReconcileLegacyRoom(int index, string room, string kind)
        {
            if (Journal.locallyRevoked || Journal.finishQueued || Journal.reconcileEnterSequence != 0 ||
                (Journal.receipt?.state != "active" && !HasPendingStart) || Journal.pending.Count >= 10000 ||
                index <= 0 || string.IsNullOrEmpty(room) || Journal.lastClearedRoomIndex > index ||
                HasRecordedClear(index, room) || Journal.pending.Exists(e => e.roomIndex == index &&
                    e.room == room && (e.kind == "enter" || e.kind == "clear")))
                return;

            if (Journal.pending.Count == 0 && Journal.receipt is { roomCursorVersion: >= 1 } known &&
                !ImmediatelyPrecedes(known, index))
                return;

            Journal.reconcileEnterSequence = checked((Journal.receipt?.sequence ?? 0) + Journal.pending.Count + 1);
            Enqueue("enter", index, room, Journal.lastBattleMs, null, kind, deferSave: true);
        }

        private static bool ImmediatelyPrecedes(LeaderboardRunReceipt cursor, int index) =>
            cursor.roomIndex == index - 1 && (index == 1
                ? cursor.sequence == 0 && string.IsNullOrEmpty(cursor.room)
                : !string.IsNullOrEmpty(cursor.room));

        private async Task ResolveLegacyEnterAsync(CancellationToken cancellation)
        {
            var cursor = Journal.receipt;
            if (cursor.roomCursorVersion < 1)
            {
                var confirmed = await transport.StatusAsync(cursor.runId, cursor.token, cancellation);
                if (!Valid(confirmed) || confirmed.runId != cursor.runId || confirmed.targetBoard != cursor.targetBoard ||
                    confirmed.sequence != cursor.sequence || confirmed.nonce != cursor.nonce)
                    throw new InvalidOperationException("The leaderboard recovery cursor does not match its acknowledged receipt.");
                confirmed.token = cursor.token;
                Journal.receipt = cursor = confirmed;
            }

            // Same-step passages and older/downgraded receivers cannot prove a missing enter.
            if (cursor.state != "active" || cursor.roomCursorVersion < 1 ||
                Journal.pending[0].kind != "enter" || !ImmediatelyPrecedes(cursor, Journal.pending[0].roomIndex))
                Journal.pending.RemoveAt(0);
            Journal.reconcileEnterSequence = 0;
            await PersistJournalAsync();
        }

        public void QueueStart(LeaderboardRunStart start, bool deferSave = false)
        {
            if (start == null || string.IsNullOrEmpty(start.clientRunId) || Journal.receipt != null || Journal.pendingStart != null)
                return;

            Journal.pendingStart = new LeaderboardRunStart
            {
                clientRunId = start.clientRunId,
                board = start.board,
                build = start.build,
                rules = start.rules,
                content = start.content,
                seed = start.seed,
                startedAt = start.startedAt,
                roomFlowVersion = start.roomFlowVersion
            };
            PersistJournal(deferSave);
        }

        public void PersistJournal(bool deferSave = false)
        {
            if (store is not ITrustedLeaderboardAsyncRunStore asynchronousStore)
            {
                SaveSynchronousJournal().GetAwaiter().GetResult();
                return;
            }

            if (deferSave)
                _ = asynchronousStore.SaveAsync(Journal);
            else
                asynchronousStore.Save(Journal);
        }

        public Task WaitForJournalWritesAsync() => store is ITrustedLeaderboardAsyncRunStore asynchronousStore
            ? asynchronousStore.WaitForPendingWritesAsync()
            : SaveSynchronousJournal(retryOnly: true);

        private Task PersistJournalAsync()
        {
            if (store is ITrustedLeaderboardAsyncRunStore asynchronousStore)
                return asynchronousStore.SaveAsync(Journal);
            return SaveSynchronousJournal();
        }

        private Task SaveSynchronousJournal(bool retryOnly = false)
        {
            lock (synchronousJournalWriteGate)
            {
                if (retryOnly && !retrySynchronousJournalWrite)
                    return Task.CompletedTask;

                retrySynchronousJournalWrite = false;
                try
                {
                    store.Save(Journal);
                    return Task.CompletedTask;
                }
                catch (Exception error)
                {
                    retrySynchronousJournalWrite = true;
                    return Task.FromException(error);
                }
            }
        }

        public async Task FlushUntilDeliveredAsync(
            Func<TimeSpan, CancellationToken, Task> delay,
            CancellationToken cancellation)
        {
            if (delay == null)
                throw new ArgumentNullException(nameof(delay));

            int failures = 0;
            int statusPolls = 0;
            while (true)
            {
                int previousSequence = Journal.receipt?.sequence ?? 0;
                settlementUrgent = false; // This attempt includes every finish already queued.

                if (ShouldCoalesceProgressBatch(out TimeSpan coalesceWait))
                {
                    if (coalesceWait > TimeSpan.Zero)
                    {
                        var coalesceWake = settlementWake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        using (var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                        {
                            try
                            {
                                await Task.WhenAny(WaitForRetryAsync(delay, coalesceWait, waitCancellation.Token), coalesceWake.Task);
                            }
                            finally
                            {
                                if (ReferenceEquals(settlementWake, coalesceWake)) settlementWake = null;
                                waitCancellation.Cancel();
                            }
                        }
                        cancellation.ThrowIfCancellationRequested();
                    }
                    // After the coalescing window (or early wake on threshold/finish), drain now.
                    batchWindowOpenedAtUtc = null;
                }

                try
                {
                    if (HasPendingWork)
                        await FlushAsync(cancellation);
                    if (!HasPendingWork)
                    {
                        var writes = WaitForJournalWritesAsync();
                        if (cancellation.CanBeCanceled && !writes.IsCompleted)
                            await WaitWithCancellationAsync(writes, cancellation);
                        else
                            await writes;
                        if (HasPendingWork) continue;

                        batchWindowOpenedAtUtc = null;
                        if (string.IsNullOrEmpty(Journal.error))
                        {
                            terminalRejection = null;
                            lastDeliveryFailure = null;
                        }
                        else if (terminalRejection != null)
                        {
                            var rejected = terminalRejection;
                            terminalRejection = null;
                            ReportDeliveryFailure(rejected);
                        }
                        return;
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    // An internal request or auth-ticket timeout must stay recoverable while the caller is still live.
                    ReportDeliveryFailure(new TrustedLeaderboardTransportFailure(timedOut: true));
                }
                catch (Exception error)
                {
                    ReportDeliveryFailure(error); // Keep the frozen request and retry.
                }

                if ((Journal.receipt?.sequence ?? 0) > previousSequence)
                {
                    failures = 0;
                    statusPolls = 0;
                }

                cancellation.ThrowIfCancellationRequested();

                // A newly sealed finish gets one immediate attempt, even if progress
                // delivery was backing off. Further network failures retain backoff.
                if (settlementUrgent)
                {
                    settlementUrgent = false;
                    continue;
                }

                TimeSpan waitDelay;
                if (lastDeliveryFailure == null)
                {
                    waitDelay = LeaderboardRetryPolicy.ComputeStatusPollDelay(statusPolls);
                    statusPolls = Math.Min(statusPolls + 1, 4);
                }
                else
                {
                    statusPolls = 0;
                    waitDelay = LeaderboardRetryPolicy.ComputeFailureDelay(failures, retryRandom.NextDouble(), maxBackoffSeconds: 30.0);
                    failures = Math.Min(failures + 1, 5);
                }

                var wake = settlementWake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    try
                    {
                        await Task.WhenAny(WaitForRetryAsync(delay, waitDelay, waitCancellation.Token), wake.Task);
                    }
                    finally
                    {
                        if (ReferenceEquals(settlementWake, wake)) settlementWake = null;
                        waitCancellation.Cancel();
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                settlementUrgent = false;
            }
        }

        private static async Task WaitWithCancellationAsync(Task task, CancellationToken cancellation)
        {
            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellation.Register(static state => ((TaskCompletionSource<bool>)state).TrySetResult(true), cancelTcs))
            {
                Task completed = await Task.WhenAny(task, cancelTcs.Task);
                if (completed == cancelTcs.Task)
                    cancellation.ThrowIfCancellationRequested();
                await task;
            }
        }

        private bool ShouldCoalesceProgressBatch(out TimeSpan waitDuration)
        {
            waitDuration = TimeSpan.Zero;
            if (!EnableProgressBatchCoalescing || transport is not ITrustedLeaderboardRunBatchTransport)
                return false;
            if (Journal.receipt == null || Journal.receipt.state != "active" || Journal.receipt.batchVersion != 1)
                return false;
            if (Journal.inflight != null || Journal.inflightBatch != null)
                return false;
            if (Journal.reconcileEnterSequence == Journal.receipt.sequence + 1)
                return false;
            if (Journal.finishQueued || Journal.locallyRevoked)
                return false;

            int count = Journal.pending.Count;
            if (count == 0 || count >= CoalesceTargetEvents)
                return false;

            int approxBytes = 64;
            for (int i = 0; i < count; i++)
            {
                var item = Journal.pending[i];
                if (item.kind is "finish" or "revoke")
                    return false;
                approxBytes += Encoding.UTF8.GetByteCount(TrustedLeaderboardJson.SerializeEventForEstimate(item)) + 16;
                if (approxBytes >= LeaderboardRunBatch.MaxBytes - 256)
                    return false;
            }

            DateTimeOffset now = utcNow();
            if (!batchWindowOpenedAtUtc.HasValue)
                batchWindowOpenedAtUtc = now;
            TimeSpan elapsed = now - batchWindowOpenedAtUtc.Value;
            if (elapsed < TimeSpan.Zero)
                elapsed = TimeSpan.Zero;
            if (elapsed >= CoalesceWindow)
                return false;

            waitDuration = CoalesceWindow - elapsed;
            return true;
        }

        private static async Task WaitForRetryAsync(
            Func<TimeSpan, CancellationToken, Task> delay,
            TimeSpan duration,
            CancellationToken cancellation)
        {
            try
            {
                await delay(duration, cancellation);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
        }

        // A slot transaction can retain this exact draft before dispatching it.
        // The live sender/nonce and outbox are untouched until that transaction commits.
        public LeaderboardRunJournal PrepareTerminalSnapshot(string kind, int roomIndex, string room, int battleMs, string roomKind)
        {
            if (kind is not ("finish" or "revoke"))
                throw new ArgumentException("A terminal observation is required.", nameof(kind));

            var snapshot = TrustedLeaderboardJson.CloneJournal(Journal);
            var candidate = new TrustedLeaderboardDeliveryClient(snapshot, new SnapshotStore(), transport, ticketProvider);
            candidate.Enqueue(kind, roomIndex, room, battleMs, null, roomKind);
            if (snapshot.receipt != null)
                snapshot.receipt.token = null;
            return snapshot.finishQueued || snapshot.locallyRevoked ? snapshot : null;
        }

        private sealed class SnapshotStore : ITrustedLeaderboardRunStore
        {
            public void Save(LeaderboardRunJournal journal) { }
        }

        private bool HasPendingStart => Journal.receipt == null &&
            !string.IsNullOrEmpty(Journal.pendingStart?.clientRunId) && !Journal.locallyRevoked && ticketProvider != null;

        private bool HasPendingWork => (HasPendingStart && Journal.pending.Count > 0) ||
            (Journal.receipt != null && (Journal.receipt.state is "writing" or "ready" ||
             Journal.receipt.state == "active" && Journal.pending.Count > 0));

        public async Task StartAsync(LeaderboardRunStart start, CancellationToken cancellation)
        {
            if (Journal.startAttempted)
                return;

            Journal.startAttempted = true;
            await PersistJournalAsync();
            cancellation.ThrowIfCancellationRequested();
            if (Journal.locallyRevoked)
                return;

            // Never change the destination on retry, even when the first response was lost.
            start.catalogRoute = Journal.deferredRoute;
            LeaderboardRunReceipt receipt = await transport.StartAsync(start, cancellation);
            if (!Valid(receipt) || receipt.sequence != 0 || receipt.state != "active" ||
                receipt.targetBoard != Journal.targetBoard || string.IsNullOrEmpty(receipt.token) || receipt.token.Length != 64)
                throw new InvalidOperationException("Invalid leaderboard start receipt.");

            Journal.receipt = receipt;
            Journal.pendingStart = null;
            Journal.startFailureCode = null;
            if (Journal.receipt.evidenceVersion < 1)
            {
                foreach (var ev in Journal.pending)
                    ev.evidence = null;
            }
            await PersistJournalAsync();
        }

        public void Enqueue(string kind, int roomIndex, string room, int battleMs)
            => Enqueue(kind, roomIndex, room, battleMs, null);

        public void Enqueue(string kind, int roomIndex, string room, int battleMs, LeaderboardRunEvidence evidence)
            => Enqueue(kind, roomIndex, room, battleMs, evidence, null);

        public void Enqueue(
            string kind,
            int roomIndex,
            string room,
            int battleMs,
            LeaderboardRunEvidence evidence,
            string roomKind,
            bool deferSave = false)
        {
            bool activeOrDeferred = (Journal.receipt != null && Journal.receipt.state == "active") ||
                (Journal.receipt == null && !string.IsNullOrEmpty(Journal.pendingStart?.clientRunId));
            if (!activeOrDeferred ||
                (Journal.locallyRevoked && kind != "revoke") ||
                (Journal.finishQueued && kind != "revoke"))
                return;

            if (kind != "enter" && kind != "clear" && kind != "finish" && kind != "revoke")
                throw new ArgumentException("Unknown progress kind.", nameof(kind));
            if (roomIndex <= 0 || string.IsNullOrEmpty(room) || battleMs < 0)
                throw new ArgumentException("Invalid progress observation.");

            // A checkpoint can replay a room whose original clear is already durable.
            if (kind == "clear" && HasRecordedClear(roomIndex, room))
                return;

            if (Journal.pending.Count >= 10000)
            {
                Journal.locallyRevoked = true;
                Journal.error = "progress_limit";
                PersistJournal(deferSave);
                return;
            }

            if (kind == "revoke")
            {
                // Preserve an ambiguous dispatched finish, but never dispatch an unsent finish after debug use.
                Journal.pending.RemoveAll(progress => progress.kind == "finish" &&
                    (Journal.inflight == null || progress.sequence != Journal.inflight.sequence || progress.nonce != Journal.inflight.nonce) &&
                    (Journal.inflightBatch == null || progress.sequence < Journal.inflightBatch.sequence ||
                     progress.sequence >= Journal.inflightBatch.sequence + Journal.inflightBatch.events.Count));
                if (Journal.receipt == null)
                {
                    Journal.pendingStart = null;
                    Journal.pending.Clear();
                    Journal.locallyRevoked = true;
                    PersistJournal(deferSave);
                    return;
                }
            }

            // Settlement can appear after GameTimer resets; preserve this run's captured clear time.
            if (kind != "clear")
                battleMs = Math.Max(battleMs, Journal.lastBattleMs);
            Journal.lastBattleMs = Math.Max(Journal.lastBattleMs, battleMs);

            bool allowEvidence = (Journal.receipt == null || Journal.receipt.evidenceVersion >= 1) && Journal.pending.Count < 64;
            Journal.pending.Add(new LeaderboardRunEvent
            {
                kind = kind,
                roomIndex = roomIndex,
                room = room,
                battleMs = battleMs,
                roomKind = roomKind,
                // Optional observations must not crowd essential offline progress out of the 4 MiB journal.
                evidence = allowEvidence ? LeaderboardRunEvidence.Freeze(evidence) : null
            });

            if (kind == "finish")
                Journal.finishQueued = true;
            if (kind == "clear")
            {
                Journal.lastClearedRoomIndex = roomIndex;
                Journal.lastClearedRoom = room;
            }
            if (kind == "revoke")
                Journal.locallyRevoked = true;
            if (Journal.pending.Count == 1 && !batchWindowOpenedAtUtc.HasValue)
                batchWindowOpenedAtUtc = utcNow();

            PersistJournal(deferSave);

            if (kind is "finish" or "revoke")
            {
                settlementUrgent = true;
                settlementWake?.TrySetResult(true);
            }
            else if (EnableProgressBatchCoalescing && !ShouldCoalesceProgressBatch(out _))
            {
                settlementWake?.TrySetResult(true);
            }
        }

        public async Task FlushAsync(CancellationToken cancellation)
        {
            if (!await sender.WaitAsync(0, cancellation))
                return;

            try
            {
                await WaitForJournalWritesAsync();
                cancellation.ThrowIfCancellationRequested();
                if (HasPendingStart)
                    await StartPendingAsync(cancellation);

                while (Journal.receipt != null && Journal.pending.Count > 0 && Journal.receipt.state == "active")
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (Journal.inflight == null && Journal.inflightBatch == null &&
                        Journal.reconcileEnterSequence == Journal.receipt.sequence + 1)
                    {
                        await ResolveLegacyEnterAsync(cancellation);
                        continue;
                    }

                    if (Journal.inflight == null && (Journal.inflightBatch != null ||
                        Journal.receipt.batchVersion == 1 && transport is ITrustedLeaderboardRunBatchTransport))
                    {
                        if (Journal.inflightBatch == null)
                            await PrepareBatchAsync();
                        if (Journal.inflightBatch != null)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            var batch = Journal.inflightBatch;
                            var previous = Journal.receipt;
                            var received = await ((ITrustedLeaderboardRunBatchTransport)transport)
                                .SendBatchAsync(previous.runId, previous.token, batch, cancellation);
                            if (!Valid(received) || received.runId != previous.runId || received.targetBoard != Journal.targetBoard ||
                                received.sequence != batch.sequence + batch.events.Count - 1)
                                throw new InvalidOperationException("Invalid leaderboard batch receipt.");

                            received.token = previous.token;
                            Journal.receipt = received;
                            Journal.pending.RemoveRange(0, batch.events.Count);
                            Journal.inflightBatch = null;
                            Journal.error = null;
                            lastDeliveryFailure = null;
                            await PersistJournalAsync();
                            continue;
                        }
                    }

                    if (Journal.inflight == null)
                    {
                        Journal.inflight = Journal.pending[0];
                        if (Journal.receipt.roomKinds < 1)
                            Journal.inflight.roomKind = null;
                        Journal.inflight.sequence = checked(Journal.receipt.sequence + 1);
                        Journal.inflight.nonce = Journal.receipt.nonce;
                        await PersistJournalAsync();
                    }

                    cancellation.ThrowIfCancellationRequested();
                    var old = Journal.receipt;
                    var response = await transport.SendAsync(old.runId, old.token, Journal.inflight, cancellation);
                    if (!Valid(response) || response.runId != old.runId || response.targetBoard != Journal.targetBoard ||
                        response.sequence != Journal.inflight.sequence)
                        throw new InvalidOperationException("Invalid leaderboard progress receipt.");

                    response.token = old.token;
                    Journal.receipt = response;
                    Journal.pending.RemoveAt(0);
                    Journal.inflight = null;
                    Journal.error = null;
                    lastDeliveryFailure = null;
                    await PersistJournalAsync();
                }

                if (Journal.receipt?.state is "writing" or "ready")
                {
                    cancellation.ThrowIfCancellationRequested();
                    var old = Journal.receipt;
                    var response = await transport.StatusAsync(old.runId, old.token, cancellation);
                    if (!Valid(response) || response.runId != old.runId || response.targetBoard != Journal.targetBoard)
                        throw new InvalidOperationException("Invalid leaderboard status receipt.");

                    bool changed = !ReceiptsEqual(old, response);
                    response.token = old.token;
                    Journal.receipt = response;
                    lastDeliveryFailure = null;
                    if (changed)
                        await PersistJournalAsync();
                }
            }
            // An old server does not understand the optional binding. Never retry
            // without it, and do not lose the outbox during a rolling deployment.
            catch (TrustedLeaderboardRequestRejected ex) when (
                Journal.deferredRoute.IsSet && Journal.receipt == null &&
                ex.Status == 400 && ex.Code == "invalid_fields")
            {
                throw new TrustedLeaderboardTransportFailure(timedOut: false);
            }
            catch (TrustedLeaderboardRequestRejected ex) when (
                ex.ShouldStopRetryingFrozenRequest &&
                !(Journal.inflightBatch != null && ex.Status is 404 or 405))
            {
                Journal.locallyRevoked = true;
                Journal.pendingStart = null;
                Journal.error = "rejected_" + ex.Status + "_" + ex.Code;
                if (Journal.receipt != null)
                    Journal.receipt.state = "rejected";
                terminalRejection = ex;
                ReportDeliveryFailure(ex);
                await PersistJournalAsync();
            }
            finally
            {
                sender.Release();
            }
        }

        private async Task StartPendingAsync(CancellationToken cancellation)
        {
            for (int attempt = 0; attempt < 2 && HasPendingStart; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                // A prior attempt may already have committed. Replay it against the
                // original server route even if a newer directory has since rotated.
                if (Journal.deferredRoute.IsSet && !Journal.startAttempted)
                {
                    if (confirmCatalog == null)
                        throw new TrustedLeaderboardTransportFailure(timedOut: false);
                    await confirmCatalog(Journal, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if (!HasPendingStart)
                        return;
                }

                bool needTicketCooldown = false;
                using (var ticket = await ticketProvider(cancellation))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!HasPendingStart)
                        return;
                    if (ticket == null || string.IsNullOrEmpty(ticket.Ticket))
                        throw new InvalidOperationException("Leaderboard auth ticket unavailable.");

                    var start = Journal.pendingStart;
                    var request = new LeaderboardRunStart
                    {
                        clientRunId = start.clientRunId,
                        board = start.board,
                        build = start.build,
                        rules = start.rules,
                        content = start.content,
                        seed = start.seed,
                        startedAt = start.startedAt,
                        ticket = ticket.Ticket,
                        roomFlowVersion = start.roomFlowVersion
                    };
                    Journal.startAttempted = false;
                    try
                    {
                        await StartAsync(request, cancellation);
                        if (Journal.receipt == null)
                            return;
                        return;
                    }
                    catch (TrustedLeaderboardRequestRejected error) when (
                        error.HasKnownOriginCode &&
                        error.Status == 401 && error.Code == "invalid_ticket" && !Journal.startTicketRetried)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (!HasPendingStart)
                            return;
                        // Keep the once-per-run budget across offline delivery and restarts.
                        Journal.startTicketRetried = true;
                        await PersistJournalAsync();
                        needTicketCooldown = true;
                    }
                } // Retire each ticket before waiting or requesting its replacement.

                if (needTicketCooldown && ticketRetryDelay != null)
                {
                    TimeSpan cooldown = LeaderboardRetryPolicy.ComputeAuthTicketRetryDelay(retryRandom.NextDouble());
                    await ticketRetryDelay(cooldown, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if (!HasPendingStart)
                        return;
                }
            }
        }

        private async Task PrepareBatchAsync()
        {
            var batch = new LeaderboardRunBatch
            {
                sequence = checked(Journal.receipt.sequence + 1),
                nonce = Journal.receipt.nonce
            };
            int bytes = Encoding.UTF8.GetByteCount(TrustedLeaderboardJson.SerializeBatchWire(batch));
            foreach (var progress in Journal.pending)
            {
                if (Journal.reconcileEnterSequence == batch.sequence + batch.events.Count)
                    break;
                var entry = new LeaderboardBatchEvent
                {
                    kind = progress.kind,
                    roomIndex = progress.roomIndex,
                    room = progress.room,
                    battleMs = progress.battleMs,
                    roomKind = Journal.receipt.roomKinds >= 1 ? progress.roomKind : null,
                    evidence = progress.evidence
                };
                int addedBytes = Encoding.UTF8.GetByteCount(TrustedLeaderboardJson.SerializeBatchEventWire(entry))
                    + (batch.events.Count == 0 ? 0 : 1);
                if (bytes + addedBytes > LeaderboardRunBatch.MaxBytes - 256)
                    break;
                bytes += addedBytes;
                batch.events.Add(entry);
                if (batch.events.Count == LeaderboardRunBatch.MaxEvents || progress.kind is "finish" or "revoke")
                    break;
            }

            if (batch.events.Count == 0)
                return; // Oversized single events retain the v1 route.

            for (int i = 0; i < batch.events.Count; i++)
                Journal.pending[i].sequence = checked(batch.sequence + i);

            Journal.inflightBatch = batch;
            // Freeze the exact batch before dispatch; retries and restart reuse it.
            await PersistJournalAsync();
        }

        private void ReportDeliveryFailure(Exception error)
        {
            string code = TrustedLeaderboardDiagnostics.FailureCode(error);
            if (lastDeliveryFailure == code)
                return;
            lastDeliveryFailure = code;
            try
            {
                DeliveryFailed?.Invoke(code, error is TrustedLeaderboardRequestRejected rejected ? rejected.Status : 0);
            }
            catch (Exception)
            {
                // Diagnostics must not alter delivery or retry.
            }
        }

        private static bool ReceiptsEqual(LeaderboardRunReceipt a, LeaderboardRunReceipt b) =>
            a != null && b != null &&
            a.runId == b.runId &&
            a.sequence == b.sequence &&
            a.nonce == b.nonce &&
            a.state == b.state &&
            a.score == b.score &&
            a.targetBoard == b.targetBoard &&
            a.expiresAt.Equals(b.expiresAt) &&
            a.evidenceVersion == b.evidenceVersion &&
            a.roomKinds == b.roomKinds &&
            a.batchVersion == b.batchVersion &&
            a.roomCursorVersion == b.roomCursorVersion &&
            a.roomIndex == b.roomIndex &&
            a.room == b.room;

        private static bool Valid(LeaderboardRunReceipt receipt) => receipt != null &&
            IsHex(receipt.runId, 32) && IsHex(receipt.nonce, 32) && receipt.sequence >= 0 &&
            !string.IsNullOrEmpty(receipt.state) && !string.IsNullOrEmpty(receipt.targetBoard);

        private static bool IsHex(string text, int length)
        {
            if (text?.Length != length)
                return false;
            foreach (char value in text)
            {
                if (!(value >= '0' && value <= '9' || value >= 'a' && value <= 'f'))
                    return false;
            }
            return true;
        }
    }
}
