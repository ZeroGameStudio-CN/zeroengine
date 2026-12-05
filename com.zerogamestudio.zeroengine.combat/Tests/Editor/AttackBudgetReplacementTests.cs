using NUnit.Framework;

namespace ZeroEngine.Combat.Tests
{
    public sealed class AttackBudgetReplacementTests
    {
        [Test]
        public void AOrdinaryFollowupHoldsParticipantsAndTransfersTargetPressure()
        {
            var budget = new AttackBudget<int, int, int>();
            Assert.That(budget.TryReserve(1, 2, new[] { 3 }, 2, 3, 3, out var original), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.TryReplace(original, 5, 3, 3, 3, out var replacement), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.GetUsage(1, 2), Is.EqualTo((3, 0)));
            Assert.That(budget.GetUsage(1, 5), Is.EqualTo((3, 3)));
            Assert.That(budget.Release(original), Is.False);
            Assert.That(budget.TryReserve(1, 2, new[] { 3 }, 1, 8, 8, out _), Is.EqualTo(AttackBudgetResult.ParticipantBusy));
            Assert.That(budget.Release(replacement), Is.True);
            Assert.That(budget.GetUsage(1, 5), Is.EqualTo((0, 0)));
        }

        [Test]
        public void ARejectedReplacementPreservesTheExactExistingOwner()
        {
            var budget = new AttackBudget<int, int, int>();
            Assert.That(budget.TryReserve(1, 2, new[] { 6 }, 1, 4, 4, out var original), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.TryReserve(1, 3, new[] { 7 }, 2, 4, 4, out var other), Is.EqualTo(AttackBudgetResult.Reserved));
            Assert.That(budget.TryReplace(original, 3, 2, 4, 3, out var rejected), Is.EqualTo(AttackBudgetResult.TargetLimit));
            Assert.That(budget.Release(rejected), Is.False);
            Assert.That(budget.GetUsage(1, 2), Is.EqualTo((3, 1)));
            Assert.That(budget.GetUsage(1, 3), Is.EqualTo((3, 2)));
            Assert.That(budget.Release(original), Is.True);
            Assert.That(budget.Release(other), Is.True);
        }
    }
}