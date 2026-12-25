using System.Linq;
using UnityEditor;
using ZeroEngine.Localization;
using ZeroEngine.Localization.Editor;

namespace ZeroEngine.Description.Localization.Editor
{
    /// <summary>
    /// Zero-glue Editor bootstrap automatically wiring Description's single-source linguistics,
    /// Gate 6 template validator, and Gate 4 label contract into <see cref="LocalizationAuditService"/>.
    /// </summary>
    [InitializeOnLoad]
    internal static class DescriptionLocalizationAutoWire
    {
        static DescriptionLocalizationAutoWire()
        {
            DescriptionLocalizationRuntimeBridge.EnsureSingleSourceLinguistics();
            var entryValidator = new DescriptionLocalizationEntryValidator(
                registry: null,
                tableFilter: (_, role) => role == LocalizationTableRole.GameplayDescription);

            LocalizationAuditService.RegisterAutoContributor(contrib =>
            {
                contrib.EntryValidators.Add(entryValidator);
                bool hasDescTable = contrib.Manifest != null &&
                    contrib.Manifest.ResolveAllTableBindings(contrib.ProjectRootPath).Any(b => b.Role == LocalizationTableRole.GameplayDescription);
                if (hasDescTable && contrib.RuntimeCatalog != null &&
                    contrib.RuntimeCatalog.TryGetTable(DescriptionLabelKeys.DefaultHostTableId, out _))
                {
                    contrib.RequiredKeys.AddRange(DescriptionRequiredKeysContract.GetRequiredKeys());
                }
            });
        }
    }
}
