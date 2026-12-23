using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    public sealed class CompositeAssetInspector : IAssetInspector
    {
        private readonly IAssetInspector nativeInspector = new UnityFallbackAssetInspector();
        private readonly IAssetInspector odinInspector = new OdinReflectionAssetInspector();
        private readonly Dictionary<IDataToolkitAssetInspectorProvider, IAssetInspector> customInspectors = new();
        private IReadOnlyList<IDataToolkitAssetInspectorProvider> customInspectorProviders = Array.Empty<IDataToolkitAssetInspectorProvider>();
        private IDataToolkitAssetInspectorProvider activeInspectorProvider;
        private DataToolkitContext context;
        private IAssetInspector activeInspector;

        public bool CanInspect(Object asset)
        {
            return asset != null;
        }

        public void SetCustomInspectors(
            DataToolkitContext context,
            IEnumerable<IDataToolkitAssetInspectorProvider> providers)
        {
            foreach (var customInspector in customInspectors.Values)
            {
                customInspector?.Dispose();
            }

            customInspectors.Clear();
            activeInspectorProvider = null;
            activeInspector = null;
            this.context = context;
            customInspectorProviders = (providers ?? Array.Empty<IDataToolkitAssetInspectorProvider>())
                .Where(provider => provider != null)
                .OrderBy(provider => provider.Order)
                .ToArray();
        }

        public bool HasCustomInspectorFor(Object asset)
        {
            return TryGetCustomInspectorProvider(asset, out _);
        }

        public void SetTarget(Object asset)
        {
            var nextInspectorProvider = TryGetCustomInspectorProvider(asset, out var provider) ? provider : null;
            IAssetInspector nextInspector;
            try
            {
                nextInspector = nextInspectorProvider != null
                    ? GetOrCreateCustomInspector(nextInspectorProvider)
                    : nativeInspector.CanInspect(asset)
                        ? nativeInspector
                        : odinInspector.CanInspect(asset)
                            ? odinInspector
                            : null;
            }
            catch
            {
                ClearActiveInspector();
                throw;
            }

            if (activeInspector != nextInspector)
            {
                ClearActiveInspector();
                activeInspector = nextInspector;
                activeInspectorProvider = nextInspectorProvider;
            }

            if (activeInspector == null)
                return;

            try
            {
                activeInspector.SetTarget(asset);
            }
            catch
            {
                ClearActiveInspector();
                throw;
            }
        }

        private void ClearActiveInspector()
        {
            if (activeInspector != null)
            {
                if (activeInspectorProvider == null)
                {
                    activeInspector.Dispose();
                }
                else
                {
                    try
                    {
                        activeInspector.SetTarget(null);
                    }
                    catch
                    {
                        // Swallow teardown errors so stale custom inspectors never remain active.
                    }
                }
            }

            activeInspector = null;
            activeInspectorProvider = null;
        }

        public void Draw()
        {
            activeInspector?.Draw();
        }

        public void Dispose()
        {
            nativeInspector.Dispose();
            odinInspector.Dispose();
            foreach (var customInspector in customInspectors.Values)
            {
                customInspector?.Dispose();
            }

            customInspectors.Clear();
            activeInspectorProvider = null;
            activeInspector = null;
        }

        private IAssetInspector GetOrCreateCustomInspector(IDataToolkitAssetInspectorProvider provider)
        {
            if (customInspectors.TryGetValue(provider, out var inspector))
            {
                return inspector ?? nativeInspector;
            }

            inspector = provider.CreateInspector(context);
            customInspectors[provider] = inspector;
            return inspector ?? nativeInspector;
        }

        private bool TryGetCustomInspectorProvider(Object asset, out IDataToolkitAssetInspectorProvider provider)
        {
            provider = null;
            if (asset == null)
            {
                return false;
            }

            foreach (var candidate in customInspectorProviders)
            {
                try
                {
                    if (candidate.CanInspect(context, asset))
                    {
                        provider = candidate;
                        return true;
                    }
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    Debug.LogException(exception);
                }
            }

            return false;
        }
    }
}
