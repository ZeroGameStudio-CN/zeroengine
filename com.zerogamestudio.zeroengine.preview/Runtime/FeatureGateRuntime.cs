using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ZeroEngine.Preview
{
    /// <summary>
    /// Fail-closed runtime registry for declarative feature gates backed by <see cref="PreviewRuntime"/>.
    /// Any unregistered gate or non-Released stage stays strictly off in Release Player builds.
    /// </summary>
    public static class FeatureGateRuntime
    {
        private static readonly Dictionary<string, FeatureGateDescriptor> descriptors = new(StringComparer.Ordinal);

        public static IReadOnlyList<FeatureGateDescriptor> Descriptors =>
            Array.AsReadOnly(descriptors.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray());

        public static PreviewFeature Register(FeatureGateDescriptor descriptor)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            if (descriptors.TryGetValue(descriptor.Id, out var existing))
            {
                if (!existing.Matches(descriptor))
                    throw new InvalidOperationException("Conflicting feature gate declaration for ID: " + descriptor.Id);
                return PreviewRuntime.Feature(descriptor.Id, descriptor.ProductionEnabled);
            }

            PreviewFeature feature = PreviewRuntime.Feature(descriptor.Id, descriptor.ProductionEnabled);
            descriptors.Add(descriptor.Id, descriptor);
            return feature;
        }

        public static PreviewFeature Gate(FeatureGateDescriptor descriptor) => Register(descriptor);

        public static void RegisterRange(IEnumerable<FeatureGateDescriptor> items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            var staged = new List<FeatureGateDescriptor>();
            var batchIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var descriptor in items)
            {
                if (descriptor == null) throw new ArgumentException("Null feature gate descriptor.", nameof(items));
                if (!batchIds.Add(descriptor.Id))
                    throw new InvalidOperationException("Duplicate feature gate ID in batch: " + descriptor.Id);
                if (descriptors.TryGetValue(descriptor.Id, out var existing) && !existing.Matches(descriptor))
                    throw new InvalidOperationException("Conflicting feature gate declaration for ID: " + descriptor.Id);
                staged.Add(descriptor);
            }

            foreach (var descriptor in staged)
                Register(descriptor);
        }

        public static bool TryGet(string id, out FeatureGateDescriptor descriptor)
        {
            if (string.IsNullOrEmpty(id))
            {
                descriptor = null;
                return false;
            }
            return descriptors.TryGetValue(id, out descriptor);
        }

        /// <summary>
        /// Fail-closed read: returns false when the gate has not been registered, without mutating runtime defaults.
        /// </summary>
        public static bool IsEnabled(string id)
        {
            PreviewDefinition.ValidateId(id);
            if (PreviewRuntime.TryGetFeature(id, out var feature))
                return feature.IsEnabled;
            return false;
        }

        public static PreviewRegistration CreateToggleRegistration(
            FeatureGateDescriptor descriptor,
            Func<bool> canToggle = null,
            Action<bool> onChanged = null)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            PreviewFeature feature = Register(descriptor);

            string ReadStatus()
            {
                string current = feature.IsEnabled ? "开启" : "关闭";
                string production = descriptor.ProductionEnabled ? "开启" : "关闭";
                return $"{descriptor.StageLabel} | 当前：{current}（正式默认：{production}）";
            }

            var adapter = new DelegatePreviewAdapter(
                status: ReadStatus,
                execute: (request, context) =>
                {
                    if (request.Action == "on")
                    {
                        feature.SetEnabled(true);
                    }
                    else if (request.Action == "off")
                    {
                        if (!descriptor.ProductionEnabled)
                            feature.ClearOverride();
                        else
                            feature.SetEnabled(false);
                    }
                    onChanged?.Invoke(feature.IsEnabled);
                    return Task.FromResult(ReadStatus());
                },
                availability: (PreviewRequest request, PreviewContext context, out string reason) =>
                {
                    if (!context.IsDevelopment)
                    {
                        reason = "正式运行环境禁止修改开发期功能开关。";
                        return false;
                    }
                    if (canToggle != null && !canToggle())
                    {
                        reason = "当前上下文不允许切换此功能开关。";
                        return false;
                    }
                    reason = null;
                    return true;
                },
                reset: _ =>
                {
                    bool before = feature.IsEnabled;
                    feature.ClearOverride();
                    if (before != feature.IsEnabled)
                        onChanged?.Invoke(feature.IsEnabled);
                });

            return new PreviewRegistration(descriptor.ToPreviewDefinition(PreviewMode.Toggle), adapter);
        }

        internal static void UnregisterForTests(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            descriptors.Remove(id);
            PreviewRuntime.RemoveForTests(id);
        }
    }
}
