using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.HubDecoration;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.Editor
{
    public enum HubValidationSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public readonly struct HubValidationIssue
    {
        public readonly UnityEngine.Object Context;
        public readonly HubValidationSeverity Severity;
        public readonly string Message;

        public HubValidationIssue(UnityEngine.Object context, HubValidationSeverity severity, string message)
        {
            Context = context;
            Severity = severity;
            Message = message ?? string.Empty;
        }
    }

    /// <summary>
    /// Validates <see cref="HubDecorationCatalogAsset"/> definitions and scene/prefab
    /// <see cref="IHubRoomBinding"/> configurations.
    /// </summary>
    public static class HubDecorationValidator
    {
        public static void ValidateCatalog(HubDecorationCatalogAsset catalog, List<HubValidationIssue> issues)
        {
            if (issues == null) return;
            if (catalog == null)
            {
                issues.Add(new HubValidationIssue(null, HubValidationSeverity.Warning, "未找到 HubDecorationCatalogAsset。"));
                return;
            }

            if (catalog.Definitions == null || catalog.Definitions.Count == 0)
            {
                issues.Add(new HubValidationIssue(catalog, HubValidationSeverity.Warning, $"目录 {catalog.name} 未登记任何装饰定义。"));
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < catalog.Definitions.Count; i++)
            {
                var def = catalog.Definitions[i];
                if (def == null)
                {
                    issues.Add(new HubValidationIssue(catalog, HubValidationSeverity.Error, $"目录 {catalog.name} 第 {i + 1} 项为空引用。"));
                    continue;
                }

                if (!seen.Add(def.DecorationId))
                    issues.Add(new HubValidationIssue(def, HubValidationSeverity.Error, $"重复的 decorationId：{def.DecorationId}"));

                if (def.DirectPrefab == null && string.IsNullOrWhiteSpace(def.AssetKey))
                    issues.Add(new HubValidationIssue(def, HubValidationSeverity.Error, $"装饰 {def.DecorationId} 既未配置 directPrefab 也未配置 assetKey。"));
            }
        }

        public static void ValidateRoomBinding(MonoBehaviour bindingBehaviour, HubDecorationCatalogAsset catalog, List<HubValidationIssue> issues)
        {
            if (issues == null || bindingBehaviour == null) return;
            if (!(bindingBehaviour is IHubRoomBinding binding)) return;

            HubRoomDescriptor desc = binding.BuildRoomDescriptor();
            if (desc.Slots.Count == 0 && desc.Tracks.Count == 0 && desc.Zones.Count == 0)
            {
                issues.Add(new HubValidationIssue(bindingBehaviour, HubValidationSeverity.Info, $"房间 {desc.RoomBindingId} 尚未配置装饰槽位、轨道或自由区。"));
                return;
            }

            for (int i = 0; i < desc.Slots.Count; i++)
            {
                var slot = desc.Slots[i];
                if (!string.IsNullOrEmpty(slot.DefaultDecorationId) && catalog != null && !catalog.TryGetDefinition(slot.DefaultDecorationId, out _))
                {
                    issues.Add(new HubValidationIssue(bindingBehaviour, HubValidationSeverity.Warning,
                        $"房间 {desc.RoomBindingId} 槽位 {slot.SlotId} 的默认装饰 {slot.DefaultDecorationId} 不在目录中。"));
                }
            }
        }
    }
}
