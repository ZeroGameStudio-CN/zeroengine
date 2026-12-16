using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Leaderboards.Trusted;

namespace ZeroEngine.Leaderboards.Tests.Editor.Trusted
{
    [TestFixture]
    public sealed class TrustedLeaderboardKernelTests
    {
        private sealed class MemoryStore : ITrustedLeaderboardRunStore
        {
            public string LastJson { get; private set; }
            public int SaveCount { get; private set; }

            public void Save(LeaderboardRunJournal journal)
            {
                SaveCount++;
                LastJson = TrustedLeaderboardJson.SerializeJournal(journal);
            }
        }

        private sealed class MockRunTransport : ITrustedLeaderboardRunTransport, ITrustedLeaderboardRunBatchTransport
        {
            public readonly List<LeaderboardRunStart> Starts = new();
            public readonly List<string> SentEvents = new();
            public readonly List<string> SentBatches = new();
            public int StatusCalls;
            public int BatchVersion = 1;
            public int EvidenceVersion = 1;
            public int RoomKinds = 1;
            public int RoomCursorVersion = 1;
            public string FinishState = "published";
            public Func<LeaderboardRunStart, LeaderboardRunReceipt> OnStart;
            public Func<LeaderboardRunEvent, LeaderboardRunReceipt> OnSend;
            public Func<LeaderboardRunBatch, LeaderboardRunReceipt> OnBatch;
            public Func<LeaderboardRunReceipt> OnStatus;
            private int lastSequence;

            public Task<LeaderboardRunReceipt> StartAsync(LeaderboardRunStart start, CancellationToken ct)
            {
                Starts.Add(start);
                if (OnStart != null) return Task.FromResult(OnStart(start));
                lastSequence = 0;
                return Task.FromResult(MakeReceipt(0, "active"));
            }

            public Task<LeaderboardRunReceipt> SendAsync(string runId, string token, LeaderboardRunEvent progress, CancellationToken ct)
            {
                SentEvents.Add(TrustedLeaderboardJson.SerializeProgressWire(progress));
                if (OnSend != null) return Task.FromResult(OnSend(progress));
                lastSequence = progress.sequence;
                string state = progress.kind == "finish" ? FinishState : progress.kind == "revoke" ? "revoked" : "active";
                return Task.FromResult(MakeReceipt(progress.sequence, state, progress.roomIndex, progress.room));
            }

            public Task<LeaderboardRunReceipt> SendBatchAsync(string runId, string token, LeaderboardRunBatch batch, CancellationToken ct)
            {
                SentBatches.Add(TrustedLeaderboardJson.SerializeBatchWire(batch));
                if (OnBatch != null) return Task.FromResult(OnBatch(batch));
                int endSeq = batch.sequence + batch.events.Count - 1;
                lastSequence = endSeq;
                var last = batch.events[batch.events.Count - 1];
                string state = last.kind == "finish" ? FinishState : last.kind == "revoke" ? "revoked" : "active";
                return Task.FromResult(MakeReceipt(endSeq, state, last.roomIndex, last.room));
            }

            public Task<LeaderboardRunReceipt> StatusAsync(string runId, string token, CancellationToken ct)
            {
                StatusCalls++;
                if (OnStatus != null) return Task.FromResult(OnStatus());
                return Task.FromResult(MakeReceipt(lastSequence, "published"));
            }

            public LeaderboardRunReceipt MakeReceipt(int sequence, string state, int roomIndex = 0, string room = "") => new()
            {
                runId = new string('a', 32),
                token = new string('b', 64),
                nonce = sequence.ToString("x32"),
                sequence = sequence,
                state = state,
                targetBoard = "ZGS_Trusted_Fixture",
                batchVersion = BatchVersion,
                evidenceVersion = EvidenceVersion,
                roomKinds = RoomKinds,
                roomCursorVersion = RoomCursorVersion,
                roomIndex = roomIndex,
                room = room
            };
        }

        [Test]
        public void WireSerialization_PreservesExactLegacyStartAndProgressShapes()
        {
            var start = new LeaderboardRunStart
            {
                clientRunId = "run123",
                board = "S2_Normal",
                build = "1.0",
                rules = "r1",
                content = "c1",
                seed = "42",
                ticket = "opaque-gamecenter-token",
                startedAt = 0,
                roomFlowVersion = LeaderboardRunStart.NativeRoomFlowVersion
            };

            string legacyStart = TrustedLeaderboardJson.SerializeStartWire(start);
            StringAssert.DoesNotContain("startedAt", legacyStart);
            StringAssert.DoesNotContain("catalogRoute", legacyStart);
            StringAssert.DoesNotContain("roomFlowVersion", legacyStart);

            start.startedAt = 1700001000;
            string timestamped = TrustedLeaderboardJson.SerializeStartWire(start);
            StringAssert.Contains("\"startedAt\":1700001000", timestamped);
            StringAssert.DoesNotContain("catalogRoute", timestamped);
            StringAssert.DoesNotContain("roomFlowVersion", timestamped);

            start.catalogRoute = new DeferredLeaderboardRoute
            {
                channel = "production",
                slot = "weekly",
                season = 3,
                logicalBoard = "Weekly",
                targetBoard = "ZGS_Trusted_Weekly"
            };
            string catalogStart = TrustedLeaderboardJson.SerializeStartWire(start);
            StringAssert.Contains("\"catalogRoute\"", catalogStart);
            StringAssert.Contains("\"season\":3", catalogStart);
            StringAssert.DoesNotContain("roomFlowVersion", catalogStart);

            var legacyEv = new LeaderboardRunEvent
            {
                sequence = 1,
                nonce = "n",
                kind = "enter",
                roomIndex = 1,
                room = "Room1",
                battleMs = 100
            };
            string legacyProgress = TrustedLeaderboardJson.SerializeProgressWire(legacyEv);
            StringAssert.DoesNotContain("roomKind", legacyProgress);
            StringAssert.DoesNotContain("evidence", legacyProgress);

            legacyEv.evidence = new LeaderboardRunEvidence
            {
                version = 1,
                complete = true,
                values = new[] { new LeaderboardObservedValue { name = "gold", value = 12.5 } }
            };
            string evidenceProgress = TrustedLeaderboardJson.SerializeProgressWire(legacyEv);
            StringAssert.DoesNotContain("roomKind", evidenceProgress);
            StringAssert.Contains("\"evidence\"", evidenceProgress);
            StringAssert.Contains("\"value\":12.5", evidenceProgress);
        }

        [Test]
        public void HistoricalPobJsonUtilityJournal_DeserializesAndResumesLosslessly()
        {
            // Exact format produced by historical Unity JsonUtility.ToJson(LeaderboardRunJournal) in POB,
            // including Unity's empty-object representation for null classes.
            string historicalPobJson =
                "{\"clientRunId\":\"0123456789abcdef0123456789abcdef\"," +
                "\"board\":\"S2_Normal\",\"localBoard\":\"S2_Normal\",\"slot\":\"main\"," +
                "\"submitBoard\":\"S2_Normal\",\"catalogRevision\":\"rev-9\"," +
                "\"deferredRoute\":{\"channel\":\"production\",\"slot\":\"main\",\"season\":2,\"logicalBoard\":\"S2_Normal\",\"targetBoard\":\"ZGS_Trusted_Fixture\"}," +
                "\"endpoint\":\"https://lb.zerogamestudio.com\",\"targetBoard\":\"ZGS_Trusted_Fixture\"," +
                "\"startAttempted\":true,\"startTicketRetried\":true,\"build\":\"EA 0.9\",\"startFailureCode\":\"\"," +
                "\"pendingStart\":{\"roomFlowVersion\":2,\"clientRunId\":\"0123456789abcdef0123456789abcdef\",\"board\":\"S2_Normal\",\"build\":\"EA 0.9\",\"rules\":\"r\",\"content\":\"c\",\"seed\":\"7\",\"ticket\":\"stale-secret\",\"startedAt\":1765000000}," +
                "\"preparedRoom\":{\"clientRunId\":\"\",\"entryId\":\"\",\"roomIndex\":0,\"room\":\"\",\"battleMs\":0}," +
                "\"reconcileEnterSequence\":0," +
                "\"receipt\":{\"runId\":\"\",\"token\":\"\",\"sequence\":0,\"nonce\":\"\",\"state\":\"\",\"score\":0,\"targetBoard\":\"\",\"expiresAt\":0,\"evidenceVersion\":0,\"roomKinds\":0,\"batchVersion\":0,\"roomCursorVersion\":0,\"roomIndex\":0,\"room\":\"\"}," +
                "\"pending\":[{\"sequence\":0,\"nonce\":\"\",\"kind\":\"enter\",\"roomIndex\":1,\"room\":\"R1\",\"battleMs\":100,\"roomKind\":\"battle\",\"evidence\":{\"version\":0,\"complete\":false,\"values\":[]}}," +
                "{\"sequence\":0,\"nonce\":\"\",\"kind\":\"finish\",\"roomIndex\":1,\"room\":\"R1\",\"battleMs\":250,\"roomKind\":\"finish\",\"evidence\":{\"version\":1,\"complete\":true,\"values\":[{\"name\":\"hp\",\"value\":99}]}}]," +
                "\"inflight\":{\"sequence\":0,\"nonce\":\"\",\"kind\":\"\",\"roomIndex\":0,\"room\":\"\",\"battleMs\":0,\"roomKind\":\"\",\"evidence\":{\"version\":0,\"complete\":false,\"values\":[]}}," +
                "\"inflightBatch\":{\"sequence\":0,\"nonce\":\"\",\"events\":[]}," +
                "\"lastBattleMs\":250,\"lastClearedRoomIndex\":1,\"lastClearedRoom\":\"R1\"," +
                "\"finishQueued\":true,\"locallyRevoked\":false,\"error\":\"\",\"evidencePolicy\":2}";

            var loaded = TrustedLeaderboardJson.DeserializeJournal(historicalPobJson);
            Assert.IsNotNull(loaded);
            Assert.IsNotNull(loaded.pendingStart);
            Assert.IsNull(loaded.preparedRoom);
            Assert.IsNull(loaded.receipt);
            Assert.IsNull(loaded.inflight);
            Assert.IsNull(loaded.inflightBatch);
            Assert.IsTrue(loaded.startTicketRetried);
            Assert.AreEqual(2, loaded.pending.Count);
            Assert.IsNull(loaded.pending[0].evidence);
            Assert.AreEqual(1, loaded.pending[1].evidence.version);
            Assert.AreEqual(99d, loaded.pending[1].evidence.values[0].value);

            var store = new MemoryStore();
            var transport = new MockRunTransport();
            // Platform-neutral non-Steam opaque identity provider (e.g., GameCenter/GooglePlay).
            var auth = new DelegateLeaderboardIdentityAuthProvider(
                "gamecenter",
                _ => Task.FromResult<ILeaderboardAuthTicket>(
                    new LeaderboardAuthTicket("gc.jwt.opaque.payload-1", providerType: "gamecenter")));

            var client = new TrustedLeaderboardDeliveryClient(loaded, store, transport, auth);
            Assert.IsNull(client.Journal.pendingStart.ticket, "Persisted stale ticket must be scrubbed on load.");

            client.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.AreEqual(1, transport.Starts.Count);
            Assert.AreEqual("gc.jwt.opaque.payload-1", transport.Starts[0].ticket);
            Assert.AreEqual(2, transport.Starts[0].roomFlowVersion);
            Assert.AreEqual("production", transport.Starts[0].catalogRoute.channel);
            Assert.AreEqual("published", client.Journal.receipt.state);
            Assert.IsEmpty(client.Journal.pending);
        }

        [Test]
        public void C1OriginClassification_DistinguishesOriginRejectionsFromHtmlEdgeChallenges()
        {
            var origin403 = TrustedLeaderboardRequestRejected.FromResponse(
                403,
                "{\"error\":\"board_unavailable\",\"secret\":\"never-leak\"}",
                "application/json; charset=utf-8",
                TrustedLeaderboardRequestRejected.OriginHeaderVersion);
            Assert.IsTrue(origin403.HasVerifiedOriginHeader);
            Assert.IsTrue(origin403.HasKnownOriginCode);
            Assert.IsTrue(origin403.IsTerminalBusinessRejection);
            Assert.IsTrue(origin403.ShouldStopRetryingFrozenRequest);
            Assert.AreEqual("board_unavailable", origin403.Code);
            StringAssert.DoesNotContain("never-leak", origin403.ToString());

            var cfHtml403 = TrustedLeaderboardRequestRejected.FromResponse(
                403,
                "<!doctype html><html>Just a moment... {\"error\":\"board_unavailable\"}</html>",
                "text/html; charset=utf-8",
                originHeader: null);
            Assert.IsFalse(cfHtml403.HasVerifiedOriginHeader);
            Assert.IsFalse(cfHtml403.HasKnownOriginCode);
            Assert.IsFalse(cfHtml403.IsTerminalBusinessRejection);
            Assert.IsFalse(cfHtml403.ShouldStopRetryingFrozenRequest);

            var unknownEdgeJson401 = TrustedLeaderboardRequestRejected.FromResponse(
                401,
                "{\"error\":\"proxy_access_denied\"}",
                "application/json",
                originHeader: null);
            Assert.IsFalse(unknownEdgeJson401.HasKnownOriginCode);
            Assert.IsFalse(unknownEdgeJson401.IsTerminalBusinessRejection);
            Assert.IsFalse(unknownEdgeJson401.ShouldStopRetryingFrozenRequest);
            Assert.AreEqual("http_rejected", unknownEdgeJson401.Code);

            var rateLimited429 = TrustedLeaderboardRequestRejected.FromResponse(
                429,
                "{\"error\":\"rate_limited\"}",
                "application/json",
                TrustedLeaderboardRequestRejected.OriginHeaderVersion);
            Assert.IsTrue(rateLimited429.HasVerifiedOriginHeader);
            Assert.IsTrue(rateLimited429.HasKnownOriginCode);
            Assert.IsFalse(rateLimited429.IsTerminalBusinessRejection);
            Assert.IsFalse(rateLimited429.ShouldStopRetryingFrozenRequest);
        }

        [Test]
        public void SingleTicketReplacementBudget_RetiresOldTicketBeforeDelayAndSurvivesRestart()
        {
            var store = new MemoryStore();
            var transport = new MockRunTransport();
            int startCalls = 0;
            transport.OnStart = s =>
            {
                startCalls++;
                if (startCalls == 1)
                    throw new TrustedLeaderboardRequestRejected(401, "invalid_ticket", hasVerifiedOriginHeader: true);
                return transport.MakeReceipt(0, "active");
            };

            int issued = 0;
            var retiredOrder = new List<string>();
            var auth = new DelegateLeaderboardIdentityAuthProvider("googleplay", _ =>
            {
                int idx = ++issued;
                return Task.FromResult<ILeaderboardAuthTicket>(
                    new LeaderboardAuthTicket("gp-ticket-" + idx, () => retiredOrder.Add("retire-" + idx), "googleplay"));
            });

            var journal = new LeaderboardRunJournal { targetBoard = "ZGS_Trusted_Fixture" };
            var client = new TrustedLeaderboardDeliveryClient(
                journal,
                store,
                transport,
                auth,
                ticketRetryDelay: (_, _) =>
                {
                    retiredOrder.Add("delay");
                    return Task.CompletedTask;
                });

            client.QueueStart(new LeaderboardRunStart { clientRunId = new string('1', 32), board = "S1" });
            client.Enqueue("enter", 1, "R1", 10);
            client.Enqueue("finish", 1, "R1", 20);
            client.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.AreEqual(2, startCalls);
            Assert.AreEqual(2, issued);
            Assert.IsTrue(client.Journal.startTicketRetried);
            Assert.AreEqual("published", client.Journal.receipt.state);
            CollectionAssert.AreEqual(new[] { "retire-1", "delay", "retire-2" }, retiredOrder);

            // Non-origin HTML 401 must NOT revoke the run or consume startTicketRetried!
            var htmlStore = new MemoryStore();
            var htmlTransport = new MockRunTransport
            {
                OnStart = _ => throw TrustedLeaderboardRequestRejected.FromResponse(401, "<html>login</html>", "text/html")
            };
            var htmlJournal = new LeaderboardRunJournal { targetBoard = "ZGS_Trusted_Fixture" };
            var htmlClient = new TrustedLeaderboardDeliveryClient(htmlJournal, htmlStore, htmlTransport, auth);
            htmlClient.QueueStart(new LeaderboardRunStart { clientRunId = new string('2', 32), board = "S1" });
            htmlClient.Enqueue("enter", 1, "R1", 10);
            Assert.Throws<TrustedLeaderboardRequestRejected>(() => htmlClient.FlushAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.IsFalse(htmlClient.Journal.locallyRevoked);
            Assert.IsFalse(htmlClient.Journal.startTicketRetried);
            Assert.IsNotNull(htmlClient.Journal.pendingStart);
        }

        [Test]
        public void BatchDeliveryAndLostAck_PreserveFrozenPayloadAndSplitOversizedEvidence()
        {
            var store = new MemoryStore();
            var transport = new MockRunTransport();
            var client = new TrustedLeaderboardDeliveryClient(
                new LeaderboardRunJournal { targetBoard = "ZGS_Trusted_Fixture" }, store, transport);
            client.StartAsync(new LeaderboardRunStart(), CancellationToken.None).GetAwaiter().GetResult();

            var bigEvidence = new LeaderboardRunEvidence
            {
                version = 1,
                complete = true,
                values = Enumerable.Range(0, 64)
                    .Select(i => new LeaderboardObservedValue { name = new string('k', 70) + i, value = i })
                    .ToArray()
            };
            for (int i = 0; i < 8; i++)
                client.Enqueue("enter", i + 1, "Room", i, bigEvidence);
            client.Enqueue("finish", 8, "Room", 8);

            bool failFirstBatch = true;
            transport.OnBatch = b =>
            {
                if (failFirstBatch)
                {
                    failFirstBatch = false;
                    throw new IOException("lost_ack");
                }
                int endSeq = b.sequence + b.events.Count - 1;
                var last = b.events[b.events.Count - 1];
                return transport.MakeReceipt(endSeq, last.kind == "finish" ? "published" : "active", last.roomIndex, last.room);
            };

            Assert.Throws<IOException>(() => client.FlushAsync(CancellationToken.None).GetAwaiter().GetResult());
            // Restore from persisted journal -> MUST replay identical frozen batch!
            var restored = new TrustedLeaderboardDeliveryClient(
                TrustedLeaderboardJson.DeserializeJournal(store.LastJson), store, transport);
            restored.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

            Assert.AreEqual(transport.SentBatches[0], transport.SentBatches[1], "Frozen batch must replay byte-identically.");
            Assert.Greater(transport.SentBatches.Count, 2);
            Assert.IsTrue(transport.SentBatches.All(b => Encoding.UTF8.GetByteCount(b) <= LeaderboardRunBatch.MaxBytes));
            Assert.AreEqual("published", restored.Journal.receipt.state);
            Assert.IsEmpty(restored.Journal.pending);
        }

        [Test]
        public void AtomicLeaderboardRunFileStore_ManagesPendingMarkerAndPrunesOnlyOldTerminalRuns()
        {
            string dir = Path.Combine(Path.GetTempPath(), "zgs_lb_store_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string activeId = Guid.NewGuid().ToString("N");
                string oldPublishedId = Guid.NewGuid().ToString("N");
                string oldPendingMarkerId = Guid.NewGuid().ToString("N");

                string activePath = Path.Combine(dir, activeId + ".json");
                var activeStore = new AtomicLeaderboardRunFileStore(activePath);
                var activeJournal = new LeaderboardRunJournal
                {
                    clientRunId = activeId,
                    targetBoard = "ZGS_Trusted_Fixture",
                    finishQueued = true,
                    receipt = new LeaderboardRunReceipt
                    {
                        runId = new string('a', 32),
                        token = new string('b', 64),
                        nonce = new string('c', 32),
                        state = "active",
                        targetBoard = "ZGS_Trusted_Fixture"
                    },
                    pending = new List<LeaderboardRunEvent> { new() { kind = "finish", roomIndex = 1, room = "R1", battleMs = 5 } }
                };
                activeStore.SaveAsync(activeJournal).GetAwaiter().GetResult();
                Assert.IsTrue(File.Exists(activePath));
                Assert.IsTrue(File.Exists(activePath + ".pending"), "Pending terminal run must create .pending marker.");
                Assert.IsFalse(File.Exists(activePath + ".next"));

                // Transition to published -> .pending marker removed!
                activeJournal.receipt.state = "published";
                activeJournal.pending.Clear();
                activeStore.Save(activeJournal);
                Assert.IsFalse(File.Exists(activePath + ".pending"), "Completed terminal run must clear .pending marker.");

                // Old published run -> eligible for pruning
                string oldPubPath = Path.Combine(dir, oldPublishedId + ".json");
                new AtomicLeaderboardRunFileStore(oldPubPath).Save(new LeaderboardRunJournal
                {
                    clientRunId = oldPublishedId,
                    receipt = new LeaderboardRunReceipt { runId = new string('d', 32), token = new string('e', 64), nonce = new string('f', 32), state = "published", targetBoard = "B" }
                });
                File.SetLastWriteTimeUtc(oldPubPath, DateTime.UtcNow.AddDays(-120));

                // Old published file with leftover .pending marker -> must NOT be pruned
                string oldPendingPath = Path.Combine(dir, oldPendingMarkerId + ".json");
                new AtomicLeaderboardRunFileStore(oldPendingPath).Save(new LeaderboardRunJournal
                {
                    clientRunId = oldPendingMarkerId,
                    receipt = new LeaderboardRunReceipt { runId = new string('1', 32), token = new string('2', 64), nonce = new string('3', 32), state = "published", targetBoard = "B" }
                });
                File.WriteAllText(oldPendingPath + ".pending", string.Empty);
                File.SetLastWriteTimeUtc(oldPendingPath, DateTime.UtcNow.AddDays(-120));

                int pruned = AtomicLeaderboardRunFileStore.PruneCompleted(dir, DateTime.UtcNow.AddDays(-90));
                Assert.AreEqual(1, pruned);
                Assert.IsFalse(File.Exists(oldPubPath));
                Assert.IsTrue(File.Exists(oldPendingPath));
                Assert.IsTrue(File.Exists(activePath));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Test]
        public void PrepareCommitReconcileAndTerminalSnapshot_PreserveOutboxInvariants()
        {
            var store = new MemoryStore();
            var transport = new MockRunTransport { BatchVersion = 0, RoomCursorVersion = 0 };
            int sendCalls = 0;
            transport.OnSend = ev =>
            {
                sendCalls++;
                return transport.MakeReceipt(ev.sequence, ev.kind == "finish" ? "ready" : "active", ev.roomIndex, ev.room);
            };
            int statusCalls = 0;
            transport.OnStatus = () =>
            {
                statusCalls++;
                var r = transport.MakeReceipt(sendCalls, statusCalls >= 2 ? "published" : "ready", 1, "Room1");
                r.roomCursorVersion = 1;
                return r;
            };

            var client = new TrustedLeaderboardDeliveryClient(
                new LeaderboardRunJournal { clientRunId = new string('9', 32), targetBoard = "ZGS_Trusted_Fixture" },
                store,
                transport);
            client.StartAsync(new LeaderboardRunStart { clientRunId = new string('9', 32) }, CancellationToken.None).GetAwaiter().GetResult();

            var checkpoint = client.PrepareRoomEntryAsync(1, "Room1").GetAwaiter().GetResult();
            Assert.IsNotNull(checkpoint);
            Assert.IsTrue(client.CommitPreparedRoom(checkpoint, 1, "Room1", "battle", null, deferSave: false));
            Assert.IsNull(client.Journal.preparedRoom);

            // Terminal draft leaves live journal untouched and strips token
            var draft = client.PrepareTerminalSnapshot("finish", 1, "Room1", 500, "finish");
            Assert.IsNotNull(draft);
            Assert.IsTrue(draft.finishQueued);
            Assert.IsNull(draft.receipt.token);
            Assert.IsFalse(client.Journal.finishQueued);
            Assert.IsNotNull(client.Journal.receipt.token);

            client.Enqueue("finish", 1, "Room1", 500, null, "finish");
            var delays = new List<TimeSpan>();
            client.FlushUntilDeliveredAsync((d, _) => { delays.Add(d); return Task.CompletedTask; }, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.AreEqual(2, sendCalls);
            Assert.AreEqual(2, statusCalls);
            Assert.AreEqual("published", client.Journal.receipt.state);
            Assert.GreaterOrEqual(delays.Count, 1);
        }
    }
}
