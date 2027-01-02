using System;
using System.Collections.Generic;

namespace ZeroEngine.Interaction.Multiplayer
{
    public enum FacilityTransactionStatus : byte
    {
        Committed = 0,
        DuplicateCommitted = 1,
        RejectedInvalidState = 2,
        RejectedStaleEpoch = 3,
        RejectedStaleOfferGeneration = 4,
        RejectedUnauthorized = 5,
        RejectedInsufficientFunds = 6,
        RejectedCostMismatch = 7,
        RejectedHandlerFailed = 8,
        RejectedBusy = 9,
        RejectedUnsupported = 10
    }

    public sealed class FacilityPreviewRequest
    {
        public const int MaxPayloadBytes = 16 * 1024;

        internal static void ValidateRequestEnvelope(
            uint roomEpoch,
            string facilityId,
            string facilityKind,
            int seatIndex,
            ulong requestSeq,
            byte[] payload)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (string.IsNullOrWhiteSpace(facilityId))
                throw new ArgumentException("Facility id is required.", nameof(facilityId));
            if (string.IsNullOrWhiteSpace(facilityKind))
                throw new ArgumentException("Facility kind is required.", nameof(facilityKind));
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));
            if (requestSeq == 0ul)
                throw new ArgumentOutOfRangeException(nameof(requestSeq));
            if (payload != null && payload.Length > MaxPayloadBytes)
                throw new ArgumentOutOfRangeException(nameof(payload));
        }

        public FacilityPreviewRequest(
            uint roomEpoch,
            string facilityId,
            string facilityKind,
            int seatIndex,
            ulong requestSeq,
            byte[] contextPayload = null)
        {
            ValidateRequestEnvelope(roomEpoch, facilityId, facilityKind, seatIndex, requestSeq, contextPayload);

            RoomEpoch = roomEpoch;
            FacilityId = facilityId.Trim();
            FacilityKind = facilityKind.Trim();
            SeatIndex = seatIndex;
            RequestSeq = requestSeq;
            _contextPayload = contextPayload == null || contextPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])contextPayload.Clone();
        }

        private readonly byte[] _contextPayload;

        public uint RoomEpoch { get; }
        public string FacilityId { get; }
        public string FacilityKind { get; }
        public int SeatIndex { get; }
        public ulong RequestSeq { get; }
        public byte[] CopyContextPayload() => _contextPayload.Length == 0 ? Array.Empty<byte>() : (byte[])_contextPayload.Clone();
    }

    public sealed class FacilityPreviewOffer
    {
        private readonly byte[] _opaqueOfferPayload;

        public FacilityPreviewOffer(
            uint roomEpoch,
            string facilityId,
            string facilityKind,
            int seatIndex,
            uint offerGeneration,
            ulong costDigest,
            bool isAllowed,
            string rejectReason = "",
            byte[] opaqueOfferPayload = null)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (string.IsNullOrWhiteSpace(facilityId))
                throw new ArgumentException("Facility id is required.", nameof(facilityId));
            if (string.IsNullOrWhiteSpace(facilityKind))
                throw new ArgumentException("Facility kind is required.", nameof(facilityKind));
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));
            if (opaqueOfferPayload != null && opaqueOfferPayload.Length > FacilityPreviewRequest.MaxPayloadBytes)
                throw new ArgumentOutOfRangeException(nameof(opaqueOfferPayload));

            RoomEpoch = roomEpoch;
            FacilityId = facilityId.Trim();
            FacilityKind = facilityKind.Trim();
            SeatIndex = seatIndex;
            OfferGeneration = offerGeneration;
            CostDigest = costDigest;
            IsAllowed = isAllowed;
            RejectReason = rejectReason ?? string.Empty;
            _opaqueOfferPayload = opaqueOfferPayload == null || opaqueOfferPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])opaqueOfferPayload.Clone();
        }

        public uint RoomEpoch { get; }
        public string FacilityId { get; }
        public string FacilityKind { get; }
        public int SeatIndex { get; }
        public uint OfferGeneration { get; }
        public ulong CostDigest { get; }
        public bool IsAllowed { get; }
        public string RejectReason { get; }
        public byte[] CopyOfferPayload() => _opaqueOfferPayload.Length == 0 ? Array.Empty<byte>() : (byte[])_opaqueOfferPayload.Clone();
    }

    public sealed class FacilityChoiceSubmission
    {
        private readonly byte[] _choicePayload;

        public FacilityChoiceSubmission(
            uint roomEpoch,
            string facilityId,
            string facilityKind,
            int seatIndex,
            uint offerGeneration,
            ulong requestSeq,
            ulong expectedCostDigest = 0ul,
            byte[] choicePayload = null)
        {
            FacilityPreviewRequest.ValidateRequestEnvelope(roomEpoch, facilityId, facilityKind, seatIndex, requestSeq, choicePayload);

            RoomEpoch = roomEpoch;
            FacilityId = facilityId.Trim();
            FacilityKind = facilityKind.Trim();
            SeatIndex = seatIndex;
            OfferGeneration = offerGeneration;
            RequestSeq = requestSeq;
            ExpectedCostDigest = expectedCostDigest;
            _choicePayload = choicePayload == null || choicePayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])choicePayload.Clone();
        }

        public uint RoomEpoch { get; }
        public string FacilityId { get; }
        public string FacilityKind { get; }
        public int SeatIndex { get; }
        public uint OfferGeneration { get; }
        public ulong RequestSeq { get; }
        public ulong ExpectedCostDigest { get; }
        public byte[] CopyChoicePayload() => _choicePayload.Length == 0 ? Array.Empty<byte>() : (byte[])_choicePayload.Clone();
    }

    public sealed class FacilityTransactionReceipt
    {
        private readonly byte[] _resultPayload;

        public FacilityTransactionReceipt(
            uint roomEpoch,
            string facilityId,
            int seatIndex,
            ulong requestSeq,
            uint offerGeneration,
            FacilityTransactionStatus status,
            string diagnostic = "",
            byte[] resultPayload = null)
        {
            RoomEpoch = roomEpoch;
            FacilityId = facilityId ?? string.Empty;
            SeatIndex = seatIndex;
            RequestSeq = requestSeq;
            OfferGeneration = offerGeneration;
            Status = status;
            Diagnostic = diagnostic ?? string.Empty;
            _resultPayload = resultPayload == null || resultPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])resultPayload.Clone();
        }

        public uint RoomEpoch { get; }
        public string FacilityId { get; }
        public int SeatIndex { get; }
        public ulong RequestSeq { get; }
        public uint OfferGeneration { get; }
        public FacilityTransactionStatus Status { get; }
        public string Diagnostic { get; }
        public bool IsSuccess =>
            Status == FacilityTransactionStatus.Committed ||
            Status == FacilityTransactionStatus.DuplicateCommitted;

        public byte[] CopyResultPayload() => _resultPayload.Length == 0 ? Array.Empty<byte>() : (byte[])_resultPayload.Clone();
    }

    /// <summary>
    /// Optional 2-phase escrow adapter for facilities that deduct currency, health, or items.
    /// <see cref="FacilityTransactionAuthority"/> guarantees <see cref="Release"/> on any handler failure.
    /// </summary>
    public interface IFacilityEscrowAdapter
    {
        bool TryReserve(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer, out string reservationId, out string rejectReason);
        bool TryCommit(string reservationId, out string error);
        void Release(string reservationId);
    }

    /// <summary>
    /// Domain handler implementing preview generation and authoritative choice execution
    /// for one facility kind (e.g. stat forge, weapon reroll, card bar, weapon mod, gacha, onsen).
    /// </summary>
    public interface IFacilityTransactionHandler
    {
        string FacilityKind { get; }
        bool RequiresOpenOffer { get; }
        FacilityPreviewOffer BuildPreview(FacilityPreviewRequest request, uint nextOfferGeneration);
        FacilityTransactionReceipt ValidateAndCommit(FacilityChoiceSubmission submission, FacilityPreviewOffer activeOffer);
    }

    /// <summary>
    /// Optional compensation hook for <see cref="IFacilityTransactionHandler"/> implementations
    /// that mutate external state inside <see cref="IFacilityTransactionHandler.ValidateAndCommit"/>
    /// and can roll back that mutation if <see cref="IFacilityEscrowAdapter.TryCommit"/> fails.
    /// </summary>
    public interface ICompensatableFacilityTransactionHandler : IFacilityTransactionHandler
    {
        bool TryCompensate(
            FacilityChoiceSubmission submission,
            FacilityPreviewOffer activeOffer,
            FacilityTransactionReceipt committedReceipt);
    }

    /// <summary>
    /// Host-authoritative 4-stage modal facility transaction coordinator:
    /// OpenPreview -> SubmitChoice -> AuthorityValidateCommit (with Reserve/Commit/Release escrow
    /// &amp; offer-generation staleness guards) -> Idempotent Receipt Ledger.
    /// </summary>
    public sealed class FacilityTransactionAuthority
    {
        public const int MaxDiagnosticChars = 256;
        public const int MaxActiveOffersPerSeat = 16;
        public const int MaxTotalActiveOffers = 256;

        private sealed class SeatReceiptLedger
        {
            public readonly Dictionary<ulong, (string FacilityId, string FacilityKind, FacilityTransactionReceipt Receipt)> Receipts =
                new Dictionary<ulong, (string, string, FacilityTransactionReceipt)>();
            public readonly Queue<ulong> Order = new Queue<ulong>();
        }

        private sealed class ActiveOfferEntry
        {
            public FacilityPreviewOffer Offer;
            public LinkedListNode<(string FacilityId, string FacilityKind, int SeatIndex)> SeatNode;
            public LinkedListNode<(string FacilityId, string FacilityKind, int SeatIndex)> GlobalNode;
        }

        private readonly Dictionary<string, IFacilityTransactionHandler> _handlers =
            new Dictionary<string, IFacilityTransactionHandler>(StringComparer.Ordinal);
        private readonly Dictionary<(string FacilityId, string FacilityKind, int SeatIndex), ActiveOfferEntry> _activeOffers =
            new Dictionary<(string FacilityId, string FacilityKind, int SeatIndex), ActiveOfferEntry>();
        private readonly Dictionary<int, LinkedList<(string FacilityId, string FacilityKind, int SeatIndex)>> _activeOfferOrderBySeat =
            new Dictionary<int, LinkedList<(string FacilityId, string FacilityKind, int SeatIndex)>>();
        private readonly LinkedList<(string FacilityId, string FacilityKind, int SeatIndex)> _activeOfferGlobalOrder =
            new LinkedList<(string FacilityId, string FacilityKind, int SeatIndex)>();
        private readonly Dictionary<string, uint> _facilityMinGenerations =
            new Dictionary<string, uint>(StringComparer.Ordinal);
        private readonly Dictionary<int, SeatReceiptLedger> _receiptsBySeat =
            new Dictionary<int, SeatReceiptLedger>();
        private readonly int _maxReceiptsPerSeat;
        private uint _offerGenerationCounter;

        public FacilityTransactionAuthority(uint initialRoomEpoch = 1u, int maxReceiptHistory = 1024)
        {
            if (initialRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(initialRoomEpoch));
            if (maxReceiptHistory < 16)
                throw new ArgumentOutOfRangeException(nameof(maxReceiptHistory));

            RoomEpoch = initialRoomEpoch;
            _maxReceiptsPerSeat = Math.Max(16, Math.Min(maxReceiptHistory, 256));
        }

        public uint RoomEpoch { get; private set; }
        public int RegisteredHandlerCount => _handlers.Count;
        public int ActiveOfferCount => _activeOffers.Count;
        internal int TrackedOfferNodeCount => _activeOfferGlobalOrder.Count;

        public void BeginRoom(uint nextRoomEpoch)
        {
            if (nextRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(nextRoomEpoch));

            RoomEpoch = nextRoomEpoch;
            _activeOffers.Clear();
            _activeOfferOrderBySeat.Clear();
            _activeOfferGlobalOrder.Clear();
            _facilityMinGenerations.Clear();
            _receiptsBySeat.Clear();
        }

        public void RegisterHandler(IFacilityTransactionHandler handler)
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));
            if (string.IsNullOrWhiteSpace(handler.FacilityKind))
                throw new ArgumentException("Handler facility kind is required.", nameof(handler));

            _handlers[handler.FacilityKind.Trim()] = handler;
        }

        public bool UnregisterHandler(string facilityKind)
        {
            if (string.IsNullOrWhiteSpace(facilityKind))
                return false;
            return _handlers.Remove(facilityKind.Trim());
        }

        /// <summary>
        /// Invalidates all open previews for a facility (e.g. after a shared shop refresh),
        /// causing stale client choice submissions to fail cleanly with
        /// <see cref="FacilityTransactionStatus.RejectedStaleOfferGeneration"/>.
        /// </summary>
        public uint InvalidateFacilityOffers(string facilityId)
        {
            if (string.IsNullOrWhiteSpace(facilityId))
                return 0u;

            string key = facilityId.Trim();
            uint nextMin = NextGeneration();
            _facilityMinGenerations[key] = nextMin;

            var toRemove = new List<(string FacilityId, string FacilityKind, int SeatIndex)>();
            foreach ((string FacilityId, string FacilityKind, int SeatIndex) offerKey in _activeOffers.Keys)
            {
                if (string.Equals(offerKey.FacilityId, key, StringComparison.Ordinal))
                    toRemove.Add(offerKey);
            }
            for (int i = 0; i < toRemove.Count; i++)
                RemoveActiveOffer(toRemove[i]);

            return nextMin;
        }

        public FacilityPreviewOffer HandleOpenPreview(FacilityPreviewRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            if (request.RoomEpoch != RoomEpoch)
            {
                return new FacilityPreviewOffer(
                    RoomEpoch,
                    request.FacilityId,
                    request.FacilityKind,
                    request.SeatIndex,
                    0u,
                    0ul,
                    isAllowed: false,
                    rejectReason: "stale_epoch");
            }

            if (!_handlers.TryGetValue(request.FacilityKind, out IFacilityTransactionHandler handler))
            {
                return new FacilityPreviewOffer(
                    RoomEpoch,
                    request.FacilityId,
                    request.FacilityKind,
                    request.SeatIndex,
                    0u,
                    0ul,
                    isAllowed: false,
                    rejectReason: "unsupported_facility");
            }

            uint nextGen = NextGeneration();
            FacilityPreviewOffer offer;
            try
            {
                offer = handler.BuildPreview(request, nextGen);
            }
            catch (Exception ex)
            {
                return new FacilityPreviewOffer(
                    RoomEpoch,
                    request.FacilityId,
                    request.FacilityKind,
                    request.SeatIndex,
                    0u,
                    0ul,
                    isAllowed: false,
                    rejectReason: SanitizeDiagnostic($"preview_exception:{ex.GetType().Name}"));
            }

            if (offer == null ||
                offer.RoomEpoch != RoomEpoch ||
                offer.SeatIndex != request.SeatIndex ||
                !string.Equals(offer.FacilityId, request.FacilityId, StringComparison.Ordinal) ||
                !string.Equals(offer.FacilityKind, request.FacilityKind, StringComparison.Ordinal) ||
                (offer.IsAllowed && offer.OfferGeneration != nextGen))
            {
                return new FacilityPreviewOffer(
                    RoomEpoch,
                    request.FacilityId,
                    request.FacilityKind,
                    request.SeatIndex,
                    0u,
                    0ul,
                    isAllowed: false,
                    rejectReason: offer == null ? "handler_returned_null_offer" : "handler_offer_identity_mismatch");
            }

            if (offer.IsAllowed)
                StoreActiveOffer((request.FacilityId, request.FacilityKind, request.SeatIndex), offer);

            return offer;
        }

        public FacilityTransactionReceipt HandleSubmitChoice(
            FacilityChoiceSubmission submission,
            IFacilityEscrowAdapter escrow = null)
        {
            if (submission == null)
                throw new ArgumentNullException(nameof(submission));

            if (submission.RoomEpoch != RoomEpoch)
                return CreateRejection(submission, FacilityTransactionStatus.RejectedStaleEpoch, "stale_epoch");

            if (TryGetReplayReceipt(submission, out FacilityTransactionReceipt replay))
                return replay;

            if (!TryValidateSubmission(submission, out IFacilityTransactionHandler handler, out FacilityPreviewOffer activeOffer, out FacilityTransactionReceipt rejection))
                return rejection;

            FacilityTransactionReceipt receipt = ExecuteWithEscrow(submission, handler, activeOffer, escrow, out bool handlerCommitted, out bool uncompensatedCommit);
            if (handlerCommitted || receipt.IsSuccess)
                RemoveActiveOffer((submission.FacilityId, submission.FacilityKind, submission.SeatIndex));

            if (receipt.IsSuccess || uncompensatedCommit)
                RecordCommittedReceipt(submission, receipt);

            return receipt;
        }

        private bool TryGetReplayReceipt(
            FacilityChoiceSubmission submission,
            out FacilityTransactionReceipt replay)
        {
            replay = null;
            if (!_receiptsBySeat.TryGetValue(submission.SeatIndex, out SeatReceiptLedger ledger) ||
                !ledger.Receipts.TryGetValue(submission.RequestSeq, out var entry))
            {
                return false;
            }

            FacilityTransactionReceipt prior = entry.Receipt;
            if (!string.Equals(entry.FacilityId, submission.FacilityId, StringComparison.Ordinal) ||
                !string.Equals(entry.FacilityKind, submission.FacilityKind, StringComparison.Ordinal))
            {
                replay = CreateRejection(submission, FacilityTransactionStatus.RejectedInvalidState, "request_seq_target_mismatch");
                return true;
            }

            if (prior.IsSuccess)
            {
                replay = new FacilityTransactionReceipt(
                    prior.RoomEpoch,
                    prior.FacilityId,
                    prior.SeatIndex,
                    prior.RequestSeq,
                    prior.OfferGeneration,
                    FacilityTransactionStatus.DuplicateCommitted,
                    prior.Diagnostic,
                    prior.CopyResultPayload());
                return true;
            }

            replay = prior;
            return true;
        }

        private bool TryValidateSubmission(
            FacilityChoiceSubmission submission,
            out IFacilityTransactionHandler handler,
            out FacilityPreviewOffer activeOffer,
            out FacilityTransactionReceipt rejection)
        {
            activeOffer = null;
            rejection = null;
            if (!_handlers.TryGetValue(submission.FacilityKind, out handler))
            {
                rejection = CreateRejection(submission, FacilityTransactionStatus.RejectedUnsupported, "unsupported_facility");
                return false;
            }

            if (_facilityMinGenerations.TryGetValue(submission.FacilityId, out uint minGen) &&
                submission.OfferGeneration != 0u &&
                submission.OfferGeneration < minGen)
            {
                rejection = CreateRejection(submission, FacilityTransactionStatus.RejectedStaleOfferGeneration, "offer_invalidated");
                return false;
            }

            if (_activeOffers.TryGetValue((submission.FacilityId, submission.FacilityKind, submission.SeatIndex), out ActiveOfferEntry activeEntry))
                activeOffer = activeEntry.Offer;
            if (!handler.RequiresOpenOffer)
                return true;

            if (activeOffer == null ||
                !activeOffer.IsAllowed ||
                activeOffer.RoomEpoch != RoomEpoch ||
                activeOffer.SeatIndex != submission.SeatIndex ||
                !string.Equals(activeOffer.FacilityKind, submission.FacilityKind, StringComparison.Ordinal) ||
                activeOffer.OfferGeneration != submission.OfferGeneration)
            {
                rejection = CreateRejection(submission, FacilityTransactionStatus.RejectedStaleOfferGeneration, "stale_or_missing_offer");
                return false;
            }

            if (activeOffer.CostDigest != 0ul &&
                submission.ExpectedCostDigest != activeOffer.CostDigest)
            {
                rejection = CreateRejection(submission, FacilityTransactionStatus.RejectedCostMismatch, "cost_digest_mismatch");
                return false;
            }

            return true;
        }

        private FacilityTransactionReceipt ExecuteWithEscrow(
            FacilityChoiceSubmission submission,
            IFacilityTransactionHandler handler,
            FacilityPreviewOffer activeOffer,
            IFacilityEscrowAdapter escrow,
            out bool handlerCommitted,
            out bool uncompensatedCommit)
        {
            handlerCommitted = false;
            uncompensatedCommit = false;
            string reservationId = null;
            if (escrow != null)
            {
                bool reserved;
                string reserveReject;
                try
                {
                    reserved = escrow.TryReserve(submission, activeOffer, out reservationId, out reserveReject);
                }
                catch (Exception ex)
                {
                    return CreateRejection(
                        submission,
                        FacilityTransactionStatus.RejectedHandlerFailed,
                        SanitizeDiagnostic($"escrow_reserve_exception:{ex.GetType().Name}"));
                }

                if (!reserved)
                {
                    return CreateRejection(
                        submission,
                        FacilityTransactionStatus.RejectedInsufficientFunds,
                        SanitizeDiagnostic(string.IsNullOrWhiteSpace(reserveReject) ? "insufficient_funds" : reserveReject));
                }

                if (string.IsNullOrWhiteSpace(reservationId))
                {
                    return CreateRejection(
                        submission,
                        FacilityTransactionStatus.RejectedHandlerFailed,
                        "escrow_invalid_reservation_id");
                }
            }

            FacilityTransactionReceipt receipt;
            try
            {
                receipt = handler.ValidateAndCommit(submission, activeOffer) ??
                          CreateRejection(submission, FacilityTransactionStatus.RejectedHandlerFailed, "handler_returned_null_receipt");
            }
            catch (Exception ex)
            {
                SafeReleaseEscrow(escrow, reservationId);
                return CreateRejection(
                    submission,
                    FacilityTransactionStatus.RejectedHandlerFailed,
                    SanitizeDiagnostic($"handler_exception:{ex.GetType().Name}"));
            }

            if (!receipt.IsSuccess)
            {
                SafeReleaseEscrow(escrow, reservationId);
                return new FacilityTransactionReceipt(
                    receipt.RoomEpoch,
                    receipt.FacilityId,
                    receipt.SeatIndex,
                    receipt.RequestSeq,
                    receipt.OfferGeneration,
                    receipt.Status,
                    SanitizeDiagnostic(receipt.Diagnostic),
                    receipt.CopyResultPayload());
            }

            handlerCommitted = true;

            if (escrow != null)
            {
                bool committed;
                string commitErr;
                try
                {
                    committed = escrow.TryCommit(reservationId, out commitErr);
                }
                catch (Exception ex)
                {
                    committed = false;
                    commitErr = $"escrow_commit_exception:{ex.GetType().Name}";
                }

                if (!committed)
                {
                    bool compensated = TryCompensateHandler(handler, submission, activeOffer, receipt);
                    if (compensated)
                        SafeReleaseEscrow(escrow, reservationId);
                    else
                        uncompensatedCommit = true;

                    string fallbackDiag = compensated
                        ? "escrow_commit_failed_compensated"
                        : "escrow_commit_failed_compensation_required";
                    return CreateRejection(
                        submission,
                        FacilityTransactionStatus.RejectedHandlerFailed,
                        SanitizeDiagnostic(compensated && !string.IsNullOrWhiteSpace(commitErr) ? commitErr : fallbackDiag));
                }
            }

            return new FacilityTransactionReceipt(
                receipt.RoomEpoch,
                receipt.FacilityId,
                receipt.SeatIndex,
                receipt.RequestSeq,
                receipt.OfferGeneration,
                receipt.Status,
                SanitizeDiagnostic(receipt.Diagnostic),
                receipt.CopyResultPayload());
        }

        private static bool TryCompensateHandler(
            IFacilityTransactionHandler handler,
            FacilityChoiceSubmission submission,
            FacilityPreviewOffer activeOffer,
            FacilityTransactionReceipt committedReceipt)
        {
            if (!(handler is ICompensatableFacilityTransactionHandler compensatable))
                return false;
            try
            {
                return compensatable.TryCompensate(submission, activeOffer, committedReceipt);
            }
            catch
            {
                return false;
            }
        }

        private static void SafeReleaseEscrow(IFacilityEscrowAdapter escrow, string reservationId)
        {
            if (escrow == null || string.IsNullOrWhiteSpace(reservationId))
                return;
            try
            {
                escrow.Release(reservationId);
            }
            catch
            {
            }
        }

        private FacilityTransactionReceipt CreateRejection(
            FacilityChoiceSubmission submission,
            FacilityTransactionStatus status,
            string diagnostic)
        {
            return new FacilityTransactionReceipt(
                RoomEpoch,
                submission.FacilityId,
                submission.SeatIndex,
                submission.RequestSeq,
                submission.OfferGeneration,
                status,
                SanitizeDiagnostic(diagnostic));
        }

        public bool TryQueryReceipt(int seatIndex, ulong requestSeq, out FacilityTransactionReceipt receipt)
        {
            receipt = null;
            if (_receiptsBySeat.TryGetValue(seatIndex, out SeatReceiptLedger ledger) &&
                ledger.Receipts.TryGetValue(requestSeq, out var entry))
            {
                receipt = entry.Receipt;
                return true;
            }
            return false;
        }

        private void StoreActiveOffer((string FacilityId, string FacilityKind, int SeatIndex) key, FacilityPreviewOffer offer)
        {
            if (_activeOffers.ContainsKey(key))
                RemoveActiveOffer(key);

            if (!_activeOfferOrderBySeat.TryGetValue(key.SeatIndex, out var seatList))
            {
                seatList = new LinkedList<(string, string, int)>();
                _activeOfferOrderBySeat[key.SeatIndex] = seatList;
            }

            var seatNode = seatList.AddLast(key);
            var globalNode = _activeOfferGlobalOrder.AddLast(key);
            _activeOffers[key] = new ActiveOfferEntry
            {
                Offer = offer,
                SeatNode = seatNode,
                GlobalNode = globalNode
            };

            while (seatList.Count > MaxActiveOffersPerSeat && seatList.First != null)
                RemoveActiveOffer(seatList.First.Value);

            while (_activeOffers.Count > MaxTotalActiveOffers && _activeOfferGlobalOrder.First != null)
                RemoveActiveOffer(_activeOfferGlobalOrder.First.Value);
        }

        private bool RemoveActiveOffer((string FacilityId, string FacilityKind, int SeatIndex) key)
        {
            if (!_activeOffers.TryGetValue(key, out ActiveOfferEntry entry))
                return false;

            _activeOffers.Remove(key);
            if (entry.SeatNode != null && entry.SeatNode.List != null)
                entry.SeatNode.List.Remove(entry.SeatNode);
            if (entry.GlobalNode != null && entry.GlobalNode.List != null)
                entry.GlobalNode.List.Remove(entry.GlobalNode);
            if (_activeOfferOrderBySeat.TryGetValue(key.SeatIndex, out var seatList) && seatList.Count == 0)
                _activeOfferOrderBySeat.Remove(key.SeatIndex);
            return true;
        }

        private void RecordCommittedReceipt(FacilityChoiceSubmission submission, FacilityTransactionReceipt receipt)
        {
            if (!_receiptsBySeat.TryGetValue(submission.SeatIndex, out SeatReceiptLedger ledger))
            {
                ledger = new SeatReceiptLedger();
                _receiptsBySeat[submission.SeatIndex] = ledger;
            }

            if (!ledger.Receipts.ContainsKey(submission.RequestSeq))
            {
                while (ledger.Receipts.Count >= _maxReceiptsPerSeat && ledger.Order.Count > 0)
                    ledger.Receipts.Remove(ledger.Order.Dequeue());
                ledger.Order.Enqueue(submission.RequestSeq);
            }

            ledger.Receipts[submission.RequestSeq] = (submission.FacilityId, submission.FacilityKind, receipt);
        }

        internal static string SanitizeDiagnostic(string diagnostic)
        {
            if (string.IsNullOrEmpty(diagnostic))
                return string.Empty;
            string trimmed = diagnostic.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return trimmed.Length <= MaxDiagnosticChars ? trimmed : trimmed.Substring(0, MaxDiagnosticChars);
        }

        private uint NextGeneration()
        {
            _offerGenerationCounter = _offerGenerationCounter == uint.MaxValue ? 1u : _offerGenerationCounter + 1u;
            return _offerGenerationCounter;
        }
    }

    public readonly struct FacilitySettlementQueryPolicy
    {
        public FacilitySettlementQueryPolicy(
            double initialDelaySeconds = 0.6,
            double retryIntervalSeconds = 0.8,
            int maxQueryAttempts = 5,
            double hardTimeoutSeconds = 6.0)
        {
            InitialDelaySeconds = IsFinitePositive(initialDelaySeconds) ? initialDelaySeconds : 0.6;
            RetryIntervalSeconds = IsFinitePositive(retryIntervalSeconds) ? retryIntervalSeconds : 0.8;
            MaxQueryAttempts = maxQueryAttempts >= 0 ? maxQueryAttempts : 5;
            HardTimeoutSeconds = IsFinitePositive(hardTimeoutSeconds) ? hardTimeoutSeconds : 6.0;
        }

        private static bool IsFinitePositive(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v > 0d;

        public double InitialDelaySeconds { get; }
        public double RetryIntervalSeconds { get; }
        public int MaxQueryAttempts { get; }
        public double HardTimeoutSeconds { get; }

        public static FacilitySettlementQueryPolicy Default => new FacilitySettlementQueryPolicy(0.6, 0.8, 5, 6.0);
    }

    public enum FacilitySettlementPollKind : byte
    {
        None = 0,
        SendSettlementQuery = 1,
        TimedOut = 2
    }

    public readonly struct FacilitySettlementPollAction
    {
        public FacilitySettlementPollAction(
            FacilitySettlementPollKind kind,
            uint roomEpoch,
            string facilityId,
            ulong requestSeq,
            int attemptNumber)
        {
            Kind = kind;
            RoomEpoch = roomEpoch;
            FacilityId = facilityId ?? string.Empty;
            RequestSeq = requestSeq;
            AttemptNumber = attemptNumber;
        }

        public FacilitySettlementPollKind Kind { get; }
        public uint RoomEpoch { get; }
        public string FacilityId { get; }
        public ulong RequestSeq { get; }
        public int AttemptNumber { get; }
    }

    /// <summary>
    /// Standardized client-side in-flight submission tracker and settlement-query backoff state
    /// machine. Replaces ad-hoc per-pickup retry timers across modal facilities and pickups.
    /// </summary>
    public sealed class FacilityTransactionClientMirror
    {
        private readonly FacilitySettlementQueryPolicy _policy;
        private ulong _nextRequestSeq;
        private bool _hasPending;
        private uint _pendingRoomEpoch;
        private string _pendingFacilityId;
        private ulong _pendingRequestSeq;
        private double _submittedAtSeconds;
        private double _nextQueryAtSeconds;
        private int _queryAttemptsSent;

        public FacilityTransactionClientMirror(FacilitySettlementQueryPolicy? policy = null)
        {
            _policy = policy ?? FacilitySettlementQueryPolicy.Default;
        }

        public bool HasPending => _hasPending;
        public string PendingFacilityId => _hasPending ? _pendingFacilityId : string.Empty;
        public ulong PendingRequestSeq => _hasPending ? _pendingRequestSeq : 0ul;
        public int QueryAttemptsSent => _hasPending ? _queryAttemptsSent : 0;

        public ulong AllocateRequestSeq()
        {
            _nextRequestSeq = _nextRequestSeq == ulong.MaxValue ? 1ul : _nextRequestSeq + 1ul;
            return _nextRequestSeq;
        }

        public bool TryBeginPending(uint roomEpoch, string facilityId, ulong requestSeq, double nowSeconds)
        {
            if (_hasPending || roomEpoch == 0u || string.IsNullOrWhiteSpace(facilityId) || requestSeq == 0ul ||
                double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds))
                return false;

            _hasPending = true;
            _pendingRoomEpoch = roomEpoch;
            _pendingFacilityId = facilityId.Trim();
            _pendingRequestSeq = requestSeq;
            _submittedAtSeconds = nowSeconds;
            _nextQueryAtSeconds = nowSeconds + _policy.InitialDelaySeconds;
            _queryAttemptsSent = 0;
            return true;
        }

        public FacilitySettlementPollAction Poll(double nowSeconds)
        {
            if (!_hasPending || double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds))
                return new FacilitySettlementPollAction(FacilitySettlementPollKind.None, 0u, string.Empty, 0ul, 0);

            if (nowSeconds - _submittedAtSeconds >= _policy.HardTimeoutSeconds)
            {
                var timeout = new FacilitySettlementPollAction(
                    FacilitySettlementPollKind.TimedOut,
                    _pendingRoomEpoch,
                    _pendingFacilityId,
                    _pendingRequestSeq,
                    _queryAttemptsSent);
                ClearPending();
                return timeout;
            }

            if (nowSeconds >= _nextQueryAtSeconds && _queryAttemptsSent < _policy.MaxQueryAttempts)
            {
                _queryAttemptsSent++;
                _nextQueryAtSeconds = nowSeconds + _policy.RetryIntervalSeconds;
                return new FacilitySettlementPollAction(
                    FacilitySettlementPollKind.SendSettlementQuery,
                    _pendingRoomEpoch,
                    _pendingFacilityId,
                    _pendingRequestSeq,
                    _queryAttemptsSent);
            }

            return new FacilitySettlementPollAction(FacilitySettlementPollKind.None, 0u, string.Empty, 0ul, _queryAttemptsSent);
        }

        public bool TryAcceptReceipt(FacilityTransactionReceipt receipt)
        {
            if (!_hasPending || receipt == null)
                return false;
            if (receipt.RoomEpoch != _pendingRoomEpoch ||
                receipt.RequestSeq != _pendingRequestSeq ||
                !string.Equals(receipt.FacilityId, _pendingFacilityId, StringComparison.Ordinal))
            {
                return false;
            }

            ClearPending();
            return true;
        }

        public void ClearPending()
        {
            _hasPending = false;
            _pendingRoomEpoch = 0u;
            _pendingFacilityId = string.Empty;
            _pendingRequestSeq = 0ul;
            _submittedAtSeconds = 0d;
            _nextQueryAtSeconds = 0d;
            _queryAttemptsSent = 0;
        }
    }
}
