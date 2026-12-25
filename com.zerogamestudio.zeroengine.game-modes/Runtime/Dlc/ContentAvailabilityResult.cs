#nullable enable

namespace ZeroEngine.Dlc
{
    public readonly struct ContentAvailabilityResult
    {
        public ContentAvailabilityResult(
            string? contentPackId,
            string? requiredDlcId,
            ContentAvailabilityStatus status)
            : this(contentPackId, requiredDlcId, status, null, null)
        {
        }

        public ContentAvailabilityResult(
            string? contentPackId,
            string? requiredDlcId,
            ContentAvailabilityStatus status,
            string? grantedByEntitlementId,
            string? grantedBySource)
        {
            ContentPackId = contentPackId;
            RequiredDlcId = requiredDlcId;
            Status = status;
            GrantedByEntitlementId = grantedByEntitlementId;
            GrantedBySource = grantedBySource;
        }

        public string? ContentPackId { get; }
        public string? RequiredDlcId { get; }
        public ContentAvailabilityStatus Status { get; }
        public string? GrantedByEntitlementId { get; }
        public string? GrantedBySource { get; }
        public bool Available => Status == ContentAvailabilityStatus.Available;
    }
}
