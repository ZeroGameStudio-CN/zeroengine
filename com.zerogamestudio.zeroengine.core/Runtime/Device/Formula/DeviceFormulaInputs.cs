using System;
using ZeroEngine.Formula;

namespace ZeroEngine.Device.Formula
{
    /// <summary>Exposes a caller-owned rating to formulas through their evaluation context.</summary>
    public static class DeviceFormulaInputs
    {
        public const string CpuScore = "device.cpuScore";
        public const string GpuScore = "device.gpuScore";
        public const string MemoryScore = "device.memoryScore";
        public const string PerformanceScore = "device.performanceScore";
        public const string PerformanceFactor = "device.performanceFactor";

        private const string RatingKey = "zeroengine.device.rating";

        public static void Register(FormulaProviderRegistry registry)
        {
            if (registry == null)
                throw new ArgumentNullException(nameof(registry));

            registry.Register(new RatingProvider(CpuScore, rating => rating.CpuScore));
            registry.Register(new RatingProvider(GpuScore, rating => rating.GpuScore));
            registry.Register(new RatingProvider(MemoryScore, rating => rating.MemoryScore));
            registry.Register(new RatingProvider(PerformanceScore, rating => rating.Score));
            registry.Register(new RatingProvider(PerformanceFactor, rating => rating.Factor));
        }

        public static void SetRating(FormulaDictionaryEvaluationContext context, DevicePerformanceRating rating)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            if (rating == null)
                throw new ArgumentNullException(nameof(rating));

            context.SetObject(RatingKey, rating);
        }

        private sealed class RatingProvider : IFormulaValueProvider
        {
            private readonly Func<DevicePerformanceRating, float> read;

            public RatingProvider(string id, Func<DevicePerformanceRating, float> read)
            {
                Id = id;
                this.read = read;
            }

            public string Id { get; }

            public bool TryGetValue(
                FormulaProviderRequest request,
                IFormulaEvaluationContext context,
                out float value,
                FormulaDiagnosticSink diagnostics)
            {
                if (context != null && context.TryGetObject<DevicePerformanceRating>(RatingKey, out var rating))
                {
                    value = read(rating);
                    return true;
                }

                value = 0f;
                diagnostics.Add(FormulaDiagnosticSeverity.Error, FormulaDiagnosticCode.MissingContext,
                    $"Formula provider '{Id}' requires a device performance rating.");
                return false;
            }
        }
    }
}
