using NUnit.Framework;

namespace ZeroEngine.Combat.Tests
{
    public sealed class AttackBudgetTests
    {
        [Test]
        public void CooperationChargesTheGroupAndTargetOnceButClaimsEveryMember()
        {
            var budget = new AttackBudget<int, int, int>();
            var reserved = budget.TryReserve(1, 11, new[] { 100, 101 }, 2, 4, 2, out var cooperation);

            Assert.That(reserved, Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.GetUsage(1, 11), Is.EqualTo((2, 2)));
            Assert.That(budget.TryReserve(1, 12, new[] { 101 }, 1, 4, 2, out _), Is.EqualTo(AttackBudgetResult.ParticipantBusy));
            Assert.That(budget.GetUsage(1, 12), Is.EqualTo((2, 0)));
            Assert.That(budget.Release(cooperation), Is.True);
            Assert.That(budget.TryReserve(1, 12, new[] { 101 }, 1, 4, 2, out _), Is.EqualTo(AttackBudgetResult.Reserved));
        }

        [Test]
        public void GroupAndTargetLimitsAreIndependent()
        {
            var budget = new AttackBudget<int, int, int>();
            Assert.That(budget.TryReserve(1, 11, new[] { 100 }, 2, 4, 2, out _), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.TryReserve(1, 11, new[] { 101 }, 1, 4, 2, out _), Is.EqualTo(AttackBudgetResult.TargetLimit));
            Assert.That(budget.TryReserve(1, 12, new[] { 101 }, 2, 4, 2, out _), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.TryReserve(1, 13, new[] { 102 }, 1, 4, 2, out _), Is.EqualTo(AttackBudgetResult.GroupLimit));
            Assert.That(budget.GetUsage(1, 13), Is.EqualTo((4, 0)));
        }

        [Test]
        public void RefusedPreparationLeavesEveryMemberAndChargeAvailable()
        {
            var budget = new AttackBudget<string, int, int>();
            Assert.That(budget.TryReserve("group", 11, new[] { 100, 100 }, 2, 4, 2, out _), Is.EqualTo(AttackBudgetResult.InvalidRequest));
            Assert.That(budget.GetUsage("group", 11), Is.EqualTo((0, 0)));
            Assert.That(budget.TryReserve("group", 11, new[] { 100, 101 }, 2, 4, 2, out _), Is.EqualTo(AttackBudgetResult.Reserved));
        }

        [Test]
        public void OldAndForeignClaimsCannotReleaseANewerExecution()
        {
            var budget = new AttackBudget<int, int, (int, uint)>();
            var foreign = new AttackBudget<int, int, (int, uint)>();
            Assert.That(budget.TryReserve(1, 11, new[] { (100, 1u) }, 1, 2, 2, out var prior), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(foreign.Release(prior), Is.False);
            budget.Reset();
            Assert.That(budget.TryReserve(1, 11, new[] { (100, 2u) }, 1, 2, 2, out var current), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.Release(prior), Is.False);
            Assert.That(budget.GetUsage(1, 11), Is.EqualTo((1, 1)));
            Assert.That(budget.Release(current), Is.True);
            Assert.That(budget.Release(current), Is.False);
        }
    }
}