using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;

namespace ZeroEngine.Preview.Editor
{
    /// <summary>
    /// Zero-conflict Editor discovery for declarative feature gates declared via
    /// <see cref="FeatureGateAttribute"/>, <see cref="IFeatureGateProvider"/> and <see cref="FeatureGateAsset"/>.
    /// </summary>
    public static class FeatureGateDiscovery
    {
        public static IReadOnlyList<FeatureGateDescriptor> DiscoverAll(
            bool includeAssets = true,
            bool includeTestAssemblies = false)
        {
            var types = TypeCache.GetTypesWithAttribute<FeatureGateAttribute>()
                .Where(t => includeTestAssemblies || !IsTestAssembly(t.Assembly));
            var fields = TypeCache.GetFieldsWithAttribute<FeatureGateAttribute>()
                .Where(f => includeTestAssemblies || !IsTestAssembly(f.DeclaringType?.Assembly));

            var providers = new List<IFeatureGateProvider>();
            foreach (Type providerType in TypeCache.GetTypesDerivedFrom<IFeatureGateProvider>())
            {
                if (providerType == null || providerType.IsAbstract || providerType.IsInterface) continue;
                if (!includeTestAssemblies && IsTestAssembly(providerType.Assembly)) continue;
                if (providerType.GetConstructor(Type.EmptyTypes) == null) continue;
                if (Activator.CreateInstance(providerType) is IFeatureGateProvider instance)
                    providers.Add(instance);
            }

            var assets = new List<FeatureGateAsset>();
            if (includeAssets)
            {
                foreach (string guid in AssetDatabase.FindAssets("t:FeatureGateAsset"))
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(assetPath)) continue;
                    var asset = AssetDatabase.LoadAssetAtPath<FeatureGateAsset>(assetPath);
                    if (asset != null) assets.Add(asset);
                }
            }

            return DiscoverFromSources(types, fields, providers, assets);
        }

        public static IReadOnlyList<FeatureGateDescriptor> DiscoverFromSources(
            IEnumerable<Type> attributedTypes = null,
            IEnumerable<FieldInfo> attributedFields = null,
            IEnumerable<IFeatureGateProvider> providers = null,
            IEnumerable<FeatureGateAsset> assets = null)
        {
            var results = new Dictionary<string, FeatureGateDescriptor>(StringComparer.OrdinalIgnoreCase);

            void AddDescriptor(FeatureGateDescriptor descriptor, string sourceLabel)
            {
                if (descriptor == null)
                    throw new InvalidOperationException("Null feature gate descriptor produced by " + sourceLabel);
                if (results.TryGetValue(descriptor.Id, out var existing))
                {
                    if (!existing.Matches(descriptor))
                        throw new InvalidOperationException($"Duplicate or conflicting feature gate ID '{descriptor.Id}' from {sourceLabel}.");
                    return;
                }
                results.Add(descriptor.Id, descriptor);
            }

            foreach (Type type in attributedTypes ?? Array.Empty<Type>())
            {
                if (type == null) continue;
                foreach (FeatureGateAttribute attribute in type.GetCustomAttributes(typeof(FeatureGateAttribute), false).OfType<FeatureGateAttribute>())
                    AddDescriptor(attribute.ToDescriptor(), type.FullName);
            }

            foreach (FieldInfo field in attributedFields ?? Array.Empty<FieldInfo>())
            {
                if (field == null) continue;
                foreach (FeatureGateAttribute attribute in field.GetCustomAttributes(typeof(FeatureGateAttribute), false).OfType<FeatureGateAttribute>())
                    AddDescriptor(attribute.ToDescriptor(), $"{field.DeclaringType?.FullName}.{field.Name}");
            }

            foreach (IFeatureGateProvider provider in providers ?? Array.Empty<IFeatureGateProvider>())
            {
                if (provider == null) continue;
                foreach (FeatureGateDescriptor descriptor in provider.GetFeatureGates() ?? Array.Empty<FeatureGateDescriptor>())
                    AddDescriptor(descriptor, provider.GetType().FullName);
            }

            foreach (FeatureGateAsset asset in assets ?? Array.Empty<FeatureGateAsset>())
            {
                if (asset == null) continue;
                AddDescriptor(asset.ToDescriptor(), string.IsNullOrEmpty(asset.name) ? nameof(FeatureGateAsset) : asset.name);
            }

            return Array.AsReadOnly(results.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray());
        }

        public static IReadOnlyList<FeatureGateDescriptor> RegisterDiscovered(
            bool includeAssets = true,
            bool includeTestAssemblies = false)
        {
            var discovered = DiscoverAll(includeAssets, includeTestAssemblies);
            FeatureGateRuntime.RegisterRange(discovered);
            return discovered;
        }

        public static IReadOnlyList<PreviewRegistration> BuildRegistrations(
            IEnumerable<FeatureGateDescriptor> descriptors,
            IEnumerable<PreviewRegistration> customRegistrations = null,
            bool allowCustomOverride = false)
        {
            if (descriptors == null) throw new ArgumentNullException(nameof(descriptors));

            var ordered = new List<PreviewRegistration>();
            var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var descriptor in descriptors)
            {
                if (descriptor == null) throw new ArgumentException("Null feature gate descriptor.", nameof(descriptors));
                if (byId.ContainsKey(descriptor.Id))
                    throw new ArgumentException("Duplicate feature gate ID: " + descriptor.Id, nameof(descriptors));
                var registration = FeatureGateRuntime.CreateToggleRegistration(descriptor);
                byId.Add(descriptor.Id, ordered.Count);
                ordered.Add(registration);
            }

            foreach (var custom in customRegistrations ?? Array.Empty<PreviewRegistration>())
            {
                if (custom == null) throw new ArgumentException("Null custom preview registration.", nameof(customRegistrations));
                string id = custom.Definition.Id;
                if (byId.TryGetValue(id, out int existingIndex))
                {
                    if (!allowCustomOverride)
                        throw new ArgumentException("Duplicate preview ID between discovered gate and custom registration: " + id);
                    ordered[existingIndex] = custom;
                }
                else
                {
                    byId.Add(id, ordered.Count);
                    ordered.Add(custom);
                }
            }

            return Array.AsReadOnly(ordered.ToArray());
        }

        private static bool IsTestAssembly(Assembly assembly)
        {
            if (assembly == null) return false;
            string name = assembly.GetName().Name ?? string.Empty;
            if (name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".Tests.Editor", StringComparison.OrdinalIgnoreCase)
                || name.IndexOf(".Tests.", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return assembly.GetReferencedAssemblies()
                .Any(r => string.Equals(r.Name, "nunit.framework", StringComparison.OrdinalIgnoreCase));
        }
    }
}
