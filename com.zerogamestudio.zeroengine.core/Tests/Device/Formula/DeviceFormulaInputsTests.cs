using System.Linq;
using NUnit.Framework;
using ZeroEngine.Device.Formula;
using ZeroEngine.Formula;

namespace ZeroEngine.Device.Tests
{
    public class DeviceFormulaInputsTests
    {
        [TestCase(0f, 0.20f)]
        [TestCase(0.5f, 0.25f)]
        [TestCase(1f, 0.30f)]
        public void EvaluatesTheCallerOwnedFactor(float factor, float expected)
        {
            var profile = new DevicePerformanceProfile { UnknownScore = factor };
            var rating = profile.Evaluate(new DeviceCapabilities());
            var registry = FormulaProviderRegistry.Empty;
            DeviceFormulaInputs.Register(registry);
            var context = FormulaDictionaryEvaluationContext.Empty;
            DeviceFormulaInputs.SetRating(context, rating);
            var definition = new FormulaRuntimeDefinition("device-damage", 0f, new[]
            {
                FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Provider(DeviceFormulaInputs.PerformanceFactor)),
                FormulaStep.Create(FormulaOperationType.Multiply, FormulaValueSource.Constant(0.10f)),
                FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Constant(0.20f))
            });

            profile.UnknownScore = 1f - factor;
            Assert.That(FormulaEvaluator.TryEvaluate(definition, context, registry, out float value, out var report),
                Is.True, string.Join("\n", report.Diagnostics));
            Assert.That(value, Is.EqualTo(expected).Within(0.0001f));
        }

        [Test]
        public void MissingRatingReportsContextFailure()
        {
            var registry = FormulaProviderRegistry.Empty;
            DeviceFormulaInputs.Register(registry);
            var definition = new FormulaRuntimeDefinition("device-score", 0f, new[]
            {
                FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Provider(DeviceFormulaInputs.CpuScore))
            });

            bool success = FormulaEvaluator.TryEvaluate(
                definition, FormulaDictionaryEvaluationContext.Empty, registry, out _, out var report);

            Assert.That(success, Is.False);
            Assert.That(report.Diagnostics.Any(item => item.Code == FormulaDiagnosticCode.MissingContext), Is.True);
        }
    }
}
