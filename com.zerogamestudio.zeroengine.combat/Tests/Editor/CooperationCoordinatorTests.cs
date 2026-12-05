using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.Combat.Tests
{
    public sealed class CooperationCoordinatorTests
    {
        private sealed class Host : ICooperationHost<int, string, string>
        {
            public bool HasAuthority { get; set; } = true;
            public double GameTime { get; set; }
            public int RejectParticipant { get; set; }
            public Action<int, long, long> Requested;
            public readonly List<int> Releases = new();
            public readonly List<int> Cancels = new();
            public readonly List<CooperationCancelReason> CancelReasons = new();

            public bool IsTargetValid(string target) => target == "target";
            public bool IsParticipantAvailable(int participant, bool waitingForRelease) => participant > 0;
            public bool RequestState(int participant, string state, long session, long request)
            {
                Requested?.Invoke(participant, session, request);
                return participant != RejectParticipant;
            }
            public void ReleaseState(int participant, long session, long request) => Releases.Add(participant);
            public void CancelState(int participant, long session, long request, CooperationCancelReason reason)
            {
                Cancels.Add(participant);
                CancelReasons.Add(reason);
            }
        }

        private static CooperationRole<int, string>[] Roles() => new[]
        {
            new CooperationRole<int, string>(10, "lead"),
            new CooperationRole<int, string>(20, "follow")
        };

        [Test]
        public void PartnerRefusalReleasesTheEntireReservationAndDisarmsIssuedRequests()
        {
            var host = new Host { RejectParticipant = 20 };
            var budget = new AttackBudget<ulong, string, int>();
            var coordinator = new CooperationCoordinator<int, string, string>(host, budget);
            var result = coordinator.TryPrepare(7, "target", CooperationMode.Synchronized, 10,
                Roles(), 2, 4, 2, 6, 3, out long id, out var budgetResult);

            Assert.That(result, Is.EqualTo(CooperationPreparationResult.StateRequestDenied));
            Assert.That(budgetResult, Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(id, Is.Zero);
            Assert.That(budget.GetUsage(7, "target"), Is.EqualTo((0, 0)));
            CollectionAssert.AreEqual(new[] { 10, 20 }, host.Cancels);
            Assert.That(host.Releases, Is.Empty);
        }

        [Test]
        public void InlineReadinessWaitsForTheFullRequestTransactionAndCompletesOnce()
        {
            var host = new Host();
            var budget = new AttackBudget<ulong, string, int>();
            var coordinator = new CooperationCoordinator<int, string, string>(host, budget);
            host.Requested = (participant, sessionId, requestId) =>
            {
                Assert.That(coordinator.TryGetSession(sessionId, out _), Is.True);
                Assert.That(coordinator.ReportEntered(sessionId, participant, requestId, participant * 10, 1), Is.EqualTo(CooperationResult.Accepted));
                Assert.That(coordinator.ReportReady(sessionId, participant, participant * 10, 2), Is.EqualTo(CooperationResult.Accepted));
                coordinator.Advance();
                Assert.That(host.Releases, Is.Empty);
            };

            Assert.That(coordinator.TryPrepare(7, "target", CooperationMode.Synchronized, 10,
                Roles(), 2, 4, 2, 6, 3, out long id, out _), Is.EqualTo(CooperationPreparationResult.Prepared));
            Assert.That(budget.GetUsage(7, "target"), Is.EqualTo((2, 2)));
            coordinator.Advance();
            coordinator.Advance();
            CollectionAssert.AreEqual(new[] { 10, 20 }, host.Releases);
            Assert.That(coordinator.TryGetSession(id, out var execution), Is.True);
            Assert.That(execution.Phase, Is.EqualTo(CooperationPhase.Executing));
            Assert.That(coordinator.ReportFinished(id, 10, 100, 3), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(coordinator.ReportFinished(id, 20, 200, 3), Is.EqualTo(CooperationResult.Accepted));
            coordinator.Advance();
            Assert.That(coordinator.TryGetSession(id, out _), Is.False);
            Assert.That(budget.GetUsage(7, "target"), Is.EqualTo((0, 0)));
            Assert.That(host.Cancels, Is.Empty);
        }

        [Test]
        public void BudgetResetRejectsOldFeedbackAndCancelsOldRequestsBeforeNewPreparation()
        {
            var host = new Host();
            var budget = new AttackBudget<ulong, string, int>();
            var coordinator = new CooperationCoordinator<int, string, string>(host, budget);
            Assert.That(coordinator.TryPrepare(7, "target", CooperationMode.Synchronized, 10,
                Roles(), 2, 4, 2, 6, 3, out long old, out _), Is.EqualTo(CooperationPreparationResult.Prepared));
            Assert.That(coordinator.TryGetSession(old, out var snapshot), Is.True);

            budget.Reset();

            Assert.That(snapshot.Phase, Is.EqualTo(CooperationPhase.Preparing));
            Assert.That(coordinator.TryGetSession(old, out _), Is.False);
            Assert.That(coordinator.ReportReady(old, 10, 100, 2), Is.EqualTo(CooperationResult.WrongSession));
            Assert.That(coordinator.TryPrepare(7, "target", CooperationMode.Synchronized, 10,
                Roles(), 2, 4, 2, 6, 3, out long replacement, out _), Is.EqualTo(CooperationPreparationResult.Prepared));
            Assert.That(replacement, Is.GreaterThan(old));
            Assert.That(host.Cancels, Is.EqualTo(new[] { 10, 20 }));
            Assert.That(host.CancelReasons, Is.EqualTo(new[] { CooperationCancelReason.BudgetRevoked, CooperationCancelReason.BudgetRevoked }));
            coordinator.Advance();
            Assert.That(host.Releases, Is.Empty);
            Assert.That(coordinator.TryGetSession(replacement, out _), Is.True);
            Assert.That(budget.GetUsage(7, "target"), Is.EqualTo((2, 2)));
        }

        [Test]
        public void ResetDuringRequestDispatchStopsBeforeIssuingTheNextRole()
        {
            var host = new Host();
            var budget = new AttackBudget<ulong, string, int>();
            var coordinator = new CooperationCoordinator<int, string, string>(host, budget);
            var issued = new List<int>();
            host.Requested = (member, _, __) =>
            {
                issued.Add(member);
                budget.Reset();
            };

            Assert.That(coordinator.TryPrepare(7, "target", CooperationMode.Synchronized, 10,
                Roles(), 2, 4, 2, 6, 3, out long id, out _), Is.EqualTo(CooperationPreparationResult.StateRequestDenied));
            Assert.That(id, Is.Zero);
            Assert.That(issued, Is.EqualTo(new[] { 10 }));
            Assert.That(host.Cancels, Is.EqualTo(issued));
            Assert.That(host.CancelReasons, Is.EqualTo(new[] { CooperationCancelReason.BudgetRevoked }));
            Assert.That(budget.GetUsage(7, "target"), Is.EqualTo((0, 0)));
        }

        [Test]
        public void HostLossCancelsPreparingStatesAndReturnsTheirCapacity()
        {
            var host = new Host();
            var budget = new AttackBudget<ulong, string, int>();
            var coordinator = new CooperationCoordinator<int, string, string>(host, budget);
            Assert.That(coordinator.TryPrepare(7, "target", CooperationMode.FollowUp, 10,
                Roles(), 2, 4, 2, 6, 3, out long id, out _), Is.EqualTo(CooperationPreparationResult.Prepared));
            host.HasAuthority = false;
            coordinator.Advance();
            coordinator.Advance();

            CollectionAssert.AreEqual(new[] { 10, 20 }, host.Cancels);
            Assert.That(coordinator.TryGetSession(id, out _), Is.False);
            Assert.That(budget.GetUsage(7, "target"), Is.EqualTo((0, 0)));
        }
    }
}