using System;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Explicit handheld detector contract. Handheld classification must be injected or derived
    /// from platform/launcher signals (such as SteamDeck / SteamTenfoot), never guessed from aspect ratio.
    /// </summary>
    public interface IHandheldPlatformDetector
    {
        bool IsHandheld { get; }
    }

    public sealed class FixedHandheldPlatformDetector : IHandheldPlatformDetector
    {
        public FixedHandheldPlatformDetector(bool isHandheld) => IsHandheld = isHandheld;
        public bool IsHandheld { get; }
    }

    public sealed class DefaultHandheldPlatformDetector : IHandheldPlatformDetector
    {
        private readonly Func<string, string> _getEnvironmentVariable;

        public DefaultHandheldPlatformDetector(Func<string, string> getEnvironmentVariable = null)
        {
            _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        }

        public bool IsHandheld =>
            IsTruthy(_getEnvironmentVariable("SteamDeck")) ||
            IsTruthy(_getEnvironmentVariable("SteamTenfoot"));

        private static bool IsTruthy(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return string.Equals(value.Trim(), "1", StringComparison.Ordinal)
                || string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
