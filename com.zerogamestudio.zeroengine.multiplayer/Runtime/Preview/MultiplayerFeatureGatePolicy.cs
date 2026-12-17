#if ZE_MULTIPLAYER_HAS_PREVIEW
using System;
using ZeroEngine.Preview;

namespace ZeroEngine.Multiplayer.Preview
{
    /// <summary>
    /// Fail-closed policy bridging <see cref="FeatureGateRuntime"/> with multiplayer runtime availability.
    /// Ensures unreleased multiplayer entries or experimental shared-world presentations remain off by
    /// default in Release builds while supporting Editor and Development Build preview overrides.
    /// </summary>
    public sealed class MultiplayerFeatureGatePolicy
    {
        private readonly PreviewFeature _entryFeature;
        private readonly PreviewFeature _sharedWorldFeature;

        public MultiplayerFeatureGatePolicy(
            FeatureGateDescriptor entryDescriptor,
            FeatureGateDescriptor sharedWorldDescriptor = null)
        {
            if (entryDescriptor == null)
            {
                throw new ArgumentNullException(nameof(entryDescriptor));
            }

            EntryDescriptor = entryDescriptor;
            SharedWorldDescriptor = sharedWorldDescriptor;
            _entryFeature = FeatureGateRuntime.Register(entryDescriptor);
            _sharedWorldFeature = sharedWorldDescriptor != null
                ? FeatureGateRuntime.Register(sharedWorldDescriptor)
                : null;
        }

        public FeatureGateDescriptor EntryDescriptor { get; }
        public FeatureGateDescriptor SharedWorldDescriptor { get; }

        public bool IsEntryEnabled => _entryFeature.IsEnabled;
        public bool IsSharedWorldEnabled => IsEntryEnabled && (_sharedWorldFeature == null || _sharedWorldFeature.IsEnabled);

        public void SetEntryPreviewEnabled(bool enabled)
        {
            _entryFeature.SetEnabled(enabled);
        }

        public void SetSharedWorldPreviewEnabled(bool enabled)
        {
            if (_sharedWorldFeature == null)
            {
                return;
            }

            _sharedWorldFeature.SetEnabled(enabled);
        }
    }
}
#endif
