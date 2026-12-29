#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    /// <summary>
    /// Opt-in Steam text filtering wrapper sharing the single <see cref="SteamRuntimeOwner"/>.
    /// </summary>
    public interface ISteamTextFilterApi
    {
        bool IsInitialized { get; }
        bool EnsureInitialized();
        bool TryFilterText(
            ETextFilteringContext context,
            ulong sourceSteamId,
            string input,
            out string filteredText,
            out int filteredCharacterCount);
    }

    public sealed class SteamworksTextFilterApi : ISteamTextFilterApi
    {
        private const int MaximumOutputBufferBytes = 4096;

        private readonly ISteamRuntime _runtime;
        private bool _initialized;

        public SteamworksTextFilterApi(ISteamRuntime runtime)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        }

        public bool IsInitialized => _initialized && _runtime.IsAvailable;

        public bool EnsureInitialized()
        {
            if (!_runtime.IsAvailable)
            {
                _initialized = false;
                return false;
            }

            if (_initialized)
            {
                return true;
            }

            try
            {
                _initialized = SteamUtils.InitFilterText(0);
                return _initialized;
            }
            catch (Exception)
            {
                _initialized = false;
                return false;
            }
        }

        public bool TryFilterText(
            ETextFilteringContext context,
            ulong sourceSteamId,
            string input,
            out string filteredText,
            out int filteredCharacterCount)
        {
            filteredText = string.Empty;
            filteredCharacterCount = 0;
            if (!_runtime.IsAvailable || !EnsureInitialized())
            {
                return false;
            }

            if (string.IsNullOrEmpty(input))
            {
                filteredText = string.Empty;
                return true;
            }

            try
            {
                int utf8Bytes = Encoding.UTF8.GetByteCount(input);
                int bufferSize = Math.Min(MaximumOutputBufferBytes, Math.Max(64, utf8Bytes * 2 + 16));
                if (bufferSize <= utf8Bytes)
                {
                    bufferSize = utf8Bytes + 1;
                }

                CSteamID source = sourceSteamId == 0 ? CSteamID.Nil : new CSteamID(sourceSteamId);
                int count = SteamUtils.FilterText(context, source, input, out string output, (uint)bufferSize);
                if (count < 0 || output == null)
                {
                    return false;
                }

                filteredText = output;
                filteredCharacterCount = count;
                return true;
            }
            catch (Exception)
            {
                filteredText = string.Empty;
                filteredCharacterCount = 0;
                return false;
            }
        }
    }

    /// <summary>
    /// <see cref="ITextModerationFilter"/> adapter over <see cref="ISteamTextFilterApi"/>.
    /// Defaults to fail-closed (<see cref="TextModerationOutcome.Unavailable"/>) when Steam or
    /// its language dictionary is unavailable or throws, unless explicitly configured otherwise.
    /// </summary>
    public sealed class SteamTextModerationFilter : ITextModerationFilter
    {
        private readonly ISteamRuntime _runtime;
        private readonly ISteamTextFilterApi _filterApi;
        private readonly bool _failClosedWhenUnavailable;

        public SteamTextModerationFilter(
            ISteamRuntime runtime,
            ISteamTextFilterApi filterApi,
            bool failClosedWhenUnavailable = true)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _filterApi = filterApi ?? throw new ArgumentNullException(nameof(filterApi));
            _failClosedWhenUnavailable = failClosedWhenUnavailable;
        }

        public bool FailClosedWhenUnavailable => _failClosedWhenUnavailable;
        public bool IsAvailable
        {
            get
            {
                if (!_runtime.IsAvailable)
                {
                    return false;
                }

                return _filterApi.IsInitialized || _filterApi.EnsureInitialized();
            }
        }

        public Task<TextModerationResult> FilterAsync(
            string text,
            UserIdentityKey sender,
            CommunicationChannelKind channel,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(TextModerationResult.Unavailable("multiplayer.error.cancelled"));
            }

            if (string.IsNullOrEmpty(text))
            {
                return Task.FromResult(TextModerationResult.Allow(string.Empty));
            }

            if (!_runtime.IsAvailable || !_filterApi.EnsureInitialized())
            {
                return Task.FromResult(_failClosedWhenUnavailable
                    ? TextModerationResult.Unavailable("multiplayer.steam.text_filter_unavailable")
                    : TextModerationResult.Allow(text));
            }

            ETextFilteringContext context = channel == CommunicationChannelKind.System
                ? ETextFilteringContext.k_ETextFilteringContextGameContent
                : ETextFilteringContext.k_ETextFilteringContextChat;

            ulong sourceSteamId = 0;
            if (!sender.IsEmpty)
            {
                ulong.TryParse(sender.UserId.Value, NumberStyles.None, CultureInfo.InvariantCulture, out sourceSteamId);
            }

            try
            {
                if (!_filterApi.TryFilterText(context, sourceSteamId, text, out string filtered, out int filteredCount))
                {
                    return Task.FromResult(_failClosedWhenUnavailable
                        ? TextModerationResult.Unavailable("multiplayer.steam.text_filter_failed")
                        : TextModerationResult.Allow(text));
                }

                if (filteredCount > 0 || !string.Equals(filtered, text, StringComparison.Ordinal))
                {
                    return Task.FromResult(TextModerationResult.Filter(filtered, "multiplayer.steam.text_filtered"));
                }

                return Task.FromResult(TextModerationResult.Allow(filtered));
            }
            catch (Exception)
            {
                return Task.FromResult(_failClosedWhenUnavailable
                    ? TextModerationResult.Unavailable("multiplayer.steam.text_filter_failed")
                    : TextModerationResult.Allow(text));
            }
        }
    }
}
#endif
