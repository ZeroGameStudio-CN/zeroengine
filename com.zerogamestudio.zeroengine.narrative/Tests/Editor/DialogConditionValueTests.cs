using NUnit.Framework;

namespace ZeroEngine.Dialog.Tests
{
    public sealed class DialogConditionValueTests
    {
        [TestCase(true, "1", true)]
        [TestCase(false, "0", true)]
        [TestCase(true, "false", false)]
        [TestCase(42, "0042", true)]
        [TestCase(2f, "2", true)]
        [TestCase("merchant", "merchant", true)]
        [TestCase("merchant", "Merchant", false)]
        public void BothEntryPointsRespectVariableType(object current, string value, bool expected)
        {
            var variables = new DialogVariables();
            variables.SetLocal("v", current);
            var condition = new DialogConditionExpression { Variable = "v", Operator = ComparisonOperator.Equal, Value = value };
            Assert.That(condition.Evaluate(variables), Is.EqualTo(expected));
            Assert.That(DialogConditionParser.Evaluate("v == " + value, variables), Is.EqualTo(expected));
        }
    }
}
