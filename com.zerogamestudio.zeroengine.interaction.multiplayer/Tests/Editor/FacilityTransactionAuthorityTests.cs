using System;
using System.Text;
using NUnit.Framework;
using ZeroEngine.Interaction.Multiplayer;

namespace ZeroEngine.Interaction.Multiplayer.Tests
{
    public sealed class FacilityTransactionAuthorityTests
    {
        private sealed class FakeEscrow : IFacilityEscrowAdapter
        {
            public int Balance = 200;
            public int ReservedCount;
            public int CommittedCount;
            public int ReleasedCount;
            public bool FailCommit;

            public bool TryReserve(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer, out string reservationId, out string rejectReason)
            {
                if (Balance < 100)
                {
                    reservationId = null;
                    rejectReason = "no_gold";
                    return false;
                }
                Balance -= 100;
                ReservedCount++;
                reservationId = $"res-{ReservedCount}";
                rejectReason = string.Empty;
                return true;
            }

            public bool TryCommit(string reservationId, out string error)
            {
                if (FailCommit)
                {
                    error = "commit_io_fail";
                    return false;
                }
                CommittedCount++;
                error = string.Empty;
                return true;
            }

            public void Release(string reservationId)
            {
                Balance += 100;
                ReleasedCount++;
            }
        }

        private sealed class FakeForgeHandler : IFacilityTransactionHandler
        {
            public bool ShouldFailCommit;
            public bool ShouldThrow;
            public int CommitCalls;
            private readonly string _kind;
            private readonly bool _requiresOpenOffer;

            public FakeForgeHandler(string kind = "stat.forge", bool requiresOpenOffer = true)
            {
                _kind = kind;
                _requiresOpenOffer = requiresOpenOffer;
            }

            public string FacilityKind => _kind;
            public bool RequiresOpenOffer => _requiresOpenOffer;

            public FacilityPreviewOffer BuildPreview(FacilityPreviewRequest request, uint nextOfferGeneration)
            {
                return new FacilityPreviewOffer(
                    request.RoomEpoch,
                    request.FacilityId,
                    FacilityKind,
                    request.SeatIndex,
                    nextOfferGeneration,
                    costDigest: 100ul,
                    isAllowed: true,
                    opaqueOfferPayload: Encoding.UTF8.GetBytes("atk+5|hp+20"));
            }

            public FacilityTransactionReceipt ValidateAndCommit(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer)
            {
                CommitCalls++;
                if (ShouldThrow)
                    throw new InvalidOperationException("handler_boom");

                if (ShouldFailCommit)
                {
                    return new FacilityTransactionReceipt(
                        submission.RoomEpoch,
                        submission.FacilityId,
                        submission.SeatIndex,
                        submission.RequestSeq,
                        submission.OfferGeneration,
                        FacilityTransactionStatus.RejectedHandlerFailed,
                        "invalid_option");
                }

                return new FacilityTransactionReceipt(
                    submission.RoomEpoch,
                    submission.FacilityId,
                    submission.SeatIndex,
                    submission.RequestSeq,
                    submission.OfferGeneration,
                    FacilityTransactionStatus.Committed,
                    "forged",
                    submission.CopyChoicePayload());
            }
        }

        [Test]
        public void FacilityTransactionAuthority_EnforcesOfferGenerationEscrowRollbackAndIdempotency()
        {
            var authority = new FacilityTransactionAuthority(initialRoomEpoch: 3u);
            var handler = new FakeForgeHandler();
            var escrow = new FakeEscrow();
            authority.RegisterHandler(handler);

            // Preview -> Offer gen 1.
            FacilityPreviewOffer offer1 = authority.HandleOpenPreview(
                new FacilityPreviewRequest(3u, "Forge/Main", "stat.forge", seatIndex: 1, requestSeq: 1ul));
            Assert.That(offer1.IsAllowed, Is.True);
            Assert.That(offer1.OfferGeneration, Is.EqualTo(1u));

            // Invalidating facility offers (e.g. shop refresh) makes offer1 stale!
            authority.InvalidateFacilityOffers("Forge/Main");
            FacilityTransactionReceipt stale = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(3u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: offer1.OfferGeneration, requestSeq: 2ul, expectedCostDigest: 100ul),
                escrow);
            Assert.That(stale.Status, Is.EqualTo(FacilityTransactionStatus.RejectedStaleOfferGeneration));
            Assert.That(escrow.Balance, Is.EqualTo(200));

            // Re-open preview -> Offer gen 3; simulate handler exception -> escrow must release cleanly!
            FacilityPreviewOffer offer2 = authority.HandleOpenPreview(
                new FacilityPreviewRequest(3u, "Forge/Main", "stat.forge", seatIndex: 1, requestSeq: 3ul));
            handler.ShouldThrow = true;
            FacilityTransactionReceipt boom = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(3u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: offer2.OfferGeneration, requestSeq: 4ul, expectedCostDigest: 100ul),
                escrow);
            Assert.That(boom.Status, Is.EqualTo(FacilityTransactionStatus.RejectedHandlerFailed));
            Assert.That(escrow.ReleasedCount, Is.EqualTo(1));
            Assert.That(escrow.Balance, Is.EqualTo(200));

            // Now succeed cleanly and verify idempotent replay.
            handler.ShouldThrow = false;
            FacilityTransactionReceipt ok = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(3u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: offer2.OfferGeneration, requestSeq: 5ul, expectedCostDigest: 100ul, choicePayload: Encoding.UTF8.GetBytes("opt0")),
                escrow);
            Assert.That(ok.Status, Is.EqualTo(FacilityTransactionStatus.Committed));
            Assert.That(escrow.Balance, Is.EqualTo(100));
            Assert.That(escrow.CommittedCount, Is.EqualTo(1));
            Assert.That(handler.CommitCalls, Is.EqualTo(2));

            FacilityTransactionReceipt replay = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(3u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: offer2.OfferGeneration, requestSeq: 5ul, expectedCostDigest: 100ul),
                escrow);
            Assert.That(replay.Status, Is.EqualTo(FacilityTransactionStatus.DuplicateCommitted));
            Assert.That(escrow.Balance, Is.EqualTo(100));
            Assert.That(handler.CommitCalls, Is.EqualTo(2));
            Assert.That(authority.TryQueryReceipt(1, 5ul, out FacilityTransactionReceipt queried), Is.True);
            Assert.That(queried.Status, Is.EqualTo(FacilityTransactionStatus.Committed));
        }

        [Test]
        public void FacilityTransactionClientMirror_DrivesBackoffQueriesAndHardTimeout()
        {
            var policy = new FacilitySettlementQueryPolicy(
                initialDelaySeconds: 0.5,
                retryIntervalSeconds: 0.5,
                maxQueryAttempts: 2,
                hardTimeoutSeconds: 2.0);
            var mirror = new FacilityTransactionClientMirror(policy);
            ulong seq = mirror.AllocateRequestSeq();
            Assert.That(mirror.TryBeginPending(1u, "Forge/Main", seq, nowSeconds: 10.0), Is.True);
            Assert.That(mirror.TryBeginPending(1u, "Forge/Main", seq + 1ul, nowSeconds: 10.1), Is.False);

            Assert.That(mirror.Poll(10.3).Kind, Is.EqualTo(FacilitySettlementPollKind.None));
            FacilitySettlementPollAction q1 = mirror.Poll(10.5);
            Assert.That(q1.Kind, Is.EqualTo(FacilitySettlementPollKind.SendSettlementQuery));
            Assert.That(q1.AttemptNumber, Is.EqualTo(1));

            FacilitySettlementPollAction q2 = mirror.Poll(11.0);
            Assert.That(q2.Kind, Is.EqualTo(FacilitySettlementPollKind.SendSettlementQuery));
            Assert.That(q2.AttemptNumber, Is.EqualTo(2));

            Assert.That(mirror.Poll(11.6).Kind, Is.EqualTo(FacilitySettlementPollKind.None));
            FacilitySettlementPollAction timedOut = mirror.Poll(12.1);
            Assert.That(timedOut.Kind, Is.EqualTo(FacilitySettlementPollKind.TimedOut));
            Assert.That(mirror.HasPending, Is.False);

            // NaN / Infinity clocks never wedge the client mirror.
            Assert.That(mirror.TryBeginPending(1u, "Forge/Main", mirror.AllocateRequestSeq(), double.NaN), Is.False);
            Assert.That(mirror.TryBeginPending(1u, "Forge/Main", mirror.AllocateRequestSeq(), double.PositiveInfinity), Is.False);
            Assert.That(mirror.HasPending, Is.False);
        }

        private sealed class CheapHandler : IFacilityTransactionHandler
        {
            public string FacilityKind => "cheap.preview";
            public bool RequiresOpenOffer => true;
            public FacilityPreviewOffer BuildPreview(FacilityPreviewRequest request, uint nextOfferGeneration) =>
                new FacilityPreviewOffer(request.RoomEpoch, request.FacilityId, FacilityKind, request.SeatIndex, nextOfferGeneration, costDigest: 1ul, isAllowed: true);
            public FacilityTransactionReceipt ValidateAndCommit(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer) =>
                new FacilityTransactionReceipt(submission.RoomEpoch, submission.FacilityId, submission.SeatIndex, submission.RequestSeq, submission.OfferGeneration, FacilityTransactionStatus.Committed);
        }

        private sealed class CompensatableForgeHandler : ICompensatableFacilityTransactionHandler
        {
            public int GrantedCount;
            public int CompensatedCount;
            public string ThrowMessage;
            public string FacilityKind => "comp.forge";
            public bool RequiresOpenOffer => true;
            public FacilityPreviewOffer BuildPreview(FacilityPreviewRequest request, uint nextOfferGeneration) =>
                new FacilityPreviewOffer(request.RoomEpoch, request.FacilityId, FacilityKind, request.SeatIndex, nextOfferGeneration, costDigest: 100ul, isAllowed: true);
            public FacilityTransactionReceipt ValidateAndCommit(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer)
            {
                if (!string.IsNullOrEmpty(ThrowMessage))
                    throw new InvalidOperationException(ThrowMessage);
                GrantedCount++;
                return new FacilityTransactionReceipt(submission.RoomEpoch, submission.FacilityId, submission.SeatIndex, submission.RequestSeq, submission.OfferGeneration, FacilityTransactionStatus.Committed);
            }
            public bool TryCompensate(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer, FacilityTransactionReceipt committedReceipt)
            {
                GrantedCount--;
                CompensatedCount++;
                return true;
            }
        }

        [Test]
        public void FacilityTransactionAuthority_BlocksCrossHandlerSubstitution_EscrowSplits_AndCrossSeatEviction()
        {
            var authority = new FacilityTransactionAuthority(initialRoomEpoch: 1u, maxReceiptHistory: 32);
            var forge = new FakeForgeHandler();
            var cheap = new CheapHandler();
            var comp = new CompensatableForgeHandler();
            authority.RegisterHandler(forge);
            authority.RegisterHandler(cheap);
            authority.RegisterHandler(comp);

            // Critical #1: offer from 'cheap.preview' cannot be substituted into 'stat.forge'.
            FacilityPreviewOffer cheapOffer = authority.HandleOpenPreview(
                new FacilityPreviewRequest(1u, "Forge/Main", "cheap.preview", seatIndex: 1, requestSeq: 1ul));
            FacilityTransactionReceipt subAttempt = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: cheapOffer.OfferGeneration, requestSeq: 2ul, expectedCostDigest: 1ul));
            Assert.That(subAttempt.Status, Is.EqualTo(FacilityTransactionStatus.RejectedStaleOfferGeneration));
            Assert.That(forge.CommitCalls, Is.EqualTo(0));

            // Minor: ExpectedCostDigest == 0 cannot bypass non-zero CostDigest.
            FacilityPreviewOffer forgeOffer = authority.HandleOpenPreview(
                new FacilityPreviewRequest(1u, "Forge/Main", "stat.forge", seatIndex: 1, requestSeq: 3ul));
            FacilityTransactionReceipt zeroDigest = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: forgeOffer.OfferGeneration, requestSeq: 4ul, expectedCostDigest: 0ul));
            Assert.That(zeroDigest.Status, Is.EqualTo(FacilityTransactionStatus.RejectedCostMismatch));

            // Critical #2: Escrow commit failure compensates reward, releases funds, and consumes offer; long exception message is bounded.
            var failEscrow = new FakeEscrow { FailCommit = true };
            FacilityPreviewOffer compOffer = authority.HandleOpenPreview(
                new FacilityPreviewRequest(1u, "Comp/Main", "comp.forge", seatIndex: 2, requestSeq: 1ul));
            FacilityTransactionReceipt compFail = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Comp/Main", "comp.forge", seatIndex: 2, offerGeneration: compOffer.OfferGeneration, requestSeq: 2ul, expectedCostDigest: 100ul),
                failEscrow);
            Assert.That(compFail.Status, Is.EqualTo(FacilityTransactionStatus.RejectedHandlerFailed));
            Assert.That(comp.GrantedCount, Is.EqualTo(0));
            Assert.That(comp.CompensatedCount, Is.EqualTo(1));
            Assert.That(failEscrow.Balance, Is.EqualTo(200));

            // Reusing the same offer generation after escrow failure is rejected because offer was consumed.
            FacilityTransactionReceipt offerReuse = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Comp/Main", "comp.forge", seatIndex: 2, offerGeneration: compOffer.OfferGeneration, requestSeq: 3ul, expectedCostDigest: 100ul),
                new FakeEscrow());
            Assert.That(offerReuse.Status, Is.EqualTo(FacilityTransactionStatus.RejectedStaleOfferGeneration));

            // Non-compensatable handler + escrow failure does NOT refund free rewards and consumes offer.
            var nonCompEscrow = new FakeEscrow { FailCommit = true };
            FacilityTransactionReceipt nonCompFail = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Forge/Main", "stat.forge", seatIndex: 1, offerGeneration: forgeOffer.OfferGeneration, requestSeq: 5ul, expectedCostDigest: 100ul),
                nonCompEscrow);
            Assert.That(nonCompFail.Status, Is.EqualTo(FacilityTransactionStatus.RejectedHandlerFailed));
            Assert.That(nonCompEscrow.ReleasedCount, Is.EqualTo(0));

            // Oversized exception diagnostic is sanitized to <= MaxDiagnosticChars.
            comp.ThrowMessage = new string('X', 500);
            FacilityPreviewOffer compOffer2 = authority.HandleOpenPreview(
                new FacilityPreviewRequest(1u, "Comp/Main", "comp.forge", seatIndex: 2, requestSeq: 4ul));
            FacilityTransactionReceipt excReceipt = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Comp/Main", "comp.forge", seatIndex: 2, offerGeneration: compOffer2.OfferGeneration, requestSeq: 5ul, expectedCostDigest: 100ul));
            Assert.That(excReceipt.Diagnostic.Length, Is.LessThanOrEqualTo(FacilityTransactionAuthority.MaxDiagnosticChars));

            // Critical #3: Rejected probes from seat 3 cannot evict seat 0's committed receipt; cross-target seq reuse is rejected; _activeOffers is capped.
            FacilityPreviewOffer s0Offer = authority.HandleOpenPreview(
                new FacilityPreviewRequest(1u, "Forge/S0", "stat.forge", seatIndex: 0, requestSeq: 1ul));
            FacilityTransactionReceipt s0Ok = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Forge/S0", "stat.forge", seatIndex: 0, offerGeneration: s0Offer.OfferGeneration, requestSeq: 10ul, expectedCostDigest: 100ul));
            Assert.That(s0Ok.IsSuccess, Is.True);

            for (ulong i = 1; i <= 200; i++)
            {
                authority.HandleSubmitChoice(
                    new FacilityChoiceSubmission(1u, "Bogus/F", "unknown.kind", seatIndex: 3, offerGeneration: 0u, requestSeq: i));
            }
            Assert.That(authority.TryQueryReceipt(0, 10ul, out FacilityTransactionReceipt stillThere), Is.True);
            Assert.That(stillThere.IsSuccess, Is.True);

            FacilityTransactionReceipt crossTarget = authority.HandleSubmitChoice(
                new FacilityChoiceSubmission(1u, "Forge/Other", "stat.forge", seatIndex: 0, offerGeneration: 0u, requestSeq: 10ul));
            Assert.That(crossTarget.IsSuccess, Is.False);
            Assert.That(crossTarget.Status, Is.EqualTo(FacilityTransactionStatus.RejectedInvalidState));

            for (int i = 0; i < 60; i++)
            {
                authority.HandleOpenPreview(
                    new FacilityPreviewRequest(1u, $"Flood/{i}", "cheap.preview", seatIndex: 4, requestSeq: (ulong)(i + 1)));
            }
            Assert.That(authority.ActiveOfferCount, Is.LessThanOrEqualTo(FacilityTransactionAuthority.MaxTotalActiveOffers));

            // Round 2 regression: commit/re-open churn must never leak stale tombstones or prematurely evict re-opened offers.
            var churn = new FacilityTransactionAuthority(initialRoomEpoch: 1u);
            churn.RegisterHandler(cheap);
            FacilityPreviewOffer f0First = churn.HandleOpenPreview(new FacilityPreviewRequest(1u, "F0", "cheap.preview", seatIndex: 1, requestSeq: 1ul));
            Assert.That(churn.HandleSubmitChoice(new FacilityChoiceSubmission(1u, "F0", "cheap.preview", seatIndex: 1, offerGeneration: f0First.OfferGeneration, requestSeq: 2ul, expectedCostDigest: 1ul)).IsSuccess, Is.True);
            for (int i = 1; i <= 15; i++)
                churn.HandleOpenPreview(new FacilityPreviewRequest(1u, $"F{i}", "cheap.preview", seatIndex: 1, requestSeq: (ulong)(i + 10)));
            FacilityPreviewOffer f0Reopened = churn.HandleOpenPreview(new FacilityPreviewRequest(1u, "F0", "cheap.preview", seatIndex: 1, requestSeq: 100ul));
            churn.HandleOpenPreview(new FacilityPreviewRequest(1u, "F16", "cheap.preview", seatIndex: 1, requestSeq: 101ul));
            // F1 (oldest live) was evicted; freshly re-opened F0 MUST still commit cleanly!
            Assert.That(churn.HandleSubmitChoice(new FacilityChoiceSubmission(1u, "F0", "cheap.preview", seatIndex: 1, offerGeneration: f0Reopened.OfferGeneration, requestSeq: 102ul, expectedCostDigest: 1ul)).IsSuccess, Is.True);
            Assert.That(churn.ActiveOfferCount, Is.LessThanOrEqualTo(FacilityTransactionAuthority.MaxActiveOffersPerSeat));

            // Uncompensated escrow-commit failure on a RequiresOpenOffer==false handler is recorded so retries never double-execute.
            var directAuthority = new FacilityTransactionAuthority(initialRoomEpoch: 1u);
            var directHandler = new FakeForgeHandler(kind: "direct.forge", requiresOpenOffer: false);
            directAuthority.RegisterHandler(directHandler);
            var directEscrow = new FakeEscrow { Balance = 300, FailCommit = true };
            var directSub = new FacilityChoiceSubmission(1u, "Forge/Direct", "direct.forge", seatIndex: 1, offerGeneration: 0u, requestSeq: 7ul);
            FacilityTransactionReceipt firstTry = directAuthority.HandleSubmitChoice(directSub, directEscrow);
            FacilityTransactionReceipt secondTry = directAuthority.HandleSubmitChoice(directSub, directEscrow);
            Assert.That(firstTry.Status, Is.EqualTo(FacilityTransactionStatus.RejectedHandlerFailed));
            Assert.That(firstTry.Diagnostic, Is.EqualTo("escrow_commit_failed_compensation_required"));
            Assert.That(secondTry.Status, Is.EqualTo(FacilityTransactionStatus.RejectedHandlerFailed));
            Assert.That(secondTry.Diagnostic, Is.EqualTo("escrow_commit_failed_compensation_required"));
            Assert.That(directHandler.CommitCalls, Is.EqualTo(1));
            Assert.That(directEscrow.ReservedCount, Is.EqualTo(1));
            Assert.That(directAuthority.TryQueryReceipt(1, 7ul, out FacilityTransactionReceipt queried), Is.True);
            Assert.That(queried.Diagnostic, Is.EqualTo("escrow_commit_failed_compensation_required"));
        }
    }
}
