using System;
using System.Collections.Generic;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public sealed class ZEQuestAuditContext
    {
        public IZEQuestDescriptorProvider QuestProvider { get; set; }
        public IReadOnlyList<IZEQuestReferenceScanner> ReferenceScanners { get; set; } = Array.Empty<IZEQuestReferenceScanner>();
        public IZEQuestLocalizationBackend LocalizationBackend { get; set; }
        public IReadOnlyList<ZEQuestLocalizationKey> GlobalLocalizationKeys { get; set; } = Array.Empty<ZEQuestLocalizationKey>();
        public IZEQuestReleasePolicy ReleasePolicy { get; set; } = new ZEQuestDefaultReleasePolicy();
    }

    public interface IZEQuestDescriptorProvider
    {
        IReadOnlyList<ZEQuestDescriptor> GetQuests();
        IReadOnlyList<ZEQuestIssue> GetIssues(IReadOnlyList<ZEQuestDescriptor> descriptors);
    }

    public interface IZEQuestReferenceScanner
    {
        IReadOnlyList<ZEQuestReference> Scan(IReadOnlyList<ZEQuestDescriptor> descriptors);
        IReadOnlyList<ZEQuestIssue> GetIssues(
            IReadOnlyList<ZEQuestDescriptor> descriptors,
            IReadOnlyList<ZEQuestReference> references);
    }

    public interface IZEQuestReleasePolicy
    {
        ZEQuestIssue MapIssue(ZEQuestIssue issue);
    }

    public sealed class ZEQuestDefaultReleasePolicy : IZEQuestReleasePolicy
    {
        public ZEQuestIssue MapIssue(ZEQuestIssue issue)
        {
            return issue;
        }
    }
}
