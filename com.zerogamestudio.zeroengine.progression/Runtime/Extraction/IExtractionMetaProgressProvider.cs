namespace POB.Extraction
{
    public interface IExtractionMetaProgressProvider
    {
        int GetSharedUnlockLevel(string unlockId);
        bool HasSharedTalent(string talentId);
    }

    internal static class ExtractionMetaRequirements
    {
        // Providers may change the definition during a lookup. Read level and talent after that call.
        internal static bool AreMet(IExtractionMetaProgressProvider progress, string unlockId, in int level, in string talentId)
        {
            if (!string.IsNullOrEmpty(unlockId) &&
                (level <= 0 || progress == null || progress.GetSharedUnlockLevel(unlockId) < level))
                return false;

            return string.IsNullOrEmpty(talentId) || (progress != null && progress.HasSharedTalent(talentId));
        }
    }

    public sealed class ExtractionNoOpMetaProgressProvider : IExtractionMetaProgressProvider
    {
        public int GetSharedUnlockLevel(string unlockId)
        {
            return 0;
        }

        public bool HasSharedTalent(string talentId)
        {
            return false;
        }
    }
}
