#nullable enable

namespace ZeroEngine.Dlc
{
    public enum DlcEntitlementStatus
    {
        NotOwned = 0,
        OwnedNotInstalled = 1,
        Usable = 2,
        Expired = 3,
        ProviderUnavailable = 4,
        Unknown = 5,
        InvalidCatalog = 6
    }

    public readonly struct DlcEntitlement
    {
        private readonly DlcEntitlementStatus _explicitStatus;
        private readonly bool _hasExplicitStatus;

        public DlcEntitlement(bool owned, bool installed)
            : this(owned, installed, null, 0L)
        {
        }

        public DlcEntitlement(bool owned, bool installed, string? source, long expiresAtUnix = 0L)
        {
            Owned = owned;
            Installed = installed;
            Source = string.IsNullOrWhiteSpace(source) ? null : source;
            ExpiresAtUnix = expiresAtUnix;
            _explicitStatus = DlcEntitlementStatus.NotOwned;
            _hasExplicitStatus = false;
        }

        private DlcEntitlement(DlcEntitlementStatus status, string? source)
        {
            Owned = false;
            Installed = false;
            Source = string.IsNullOrWhiteSpace(source) ? null : source;
            ExpiresAtUnix = 0L;
            _explicitStatus = status;
            _hasExplicitStatus = true;
        }

        public bool Owned { get; }
        public bool Installed { get; }
        public string? Source { get; }
        public long ExpiresAtUnix { get; }
        public bool HasExpiration => ExpiresAtUnix > 0L;
        public bool IsProviderUnavailable => _hasExplicitStatus && _explicitStatus == DlcEntitlementStatus.ProviderUnavailable;
        public bool IsUnknown => _hasExplicitStatus && _explicitStatus == DlcEntitlementStatus.Unknown;
        public bool CanUse => !_hasExplicitStatus && Owned && Installed;

        public bool IsExpiredAt(long utcNowUnixSeconds) => HasExpiration && utcNowUnixSeconds >= ExpiresAtUnix;
        public bool IsOwnedAt(long utcNowUnixSeconds) => !_hasExplicitStatus && Owned && !IsExpiredAt(utcNowUnixSeconds);
        public bool CanUseAt(long utcNowUnixSeconds) => IsOwnedAt(utcNowUnixSeconds) && Installed;

        public DlcEntitlementStatus GetStatusAt(long utcNowUnixSeconds)
        {
            if (_hasExplicitStatus)
                return _explicitStatus;
            if (!Owned)
                return DlcEntitlementStatus.NotOwned;
            if (IsExpiredAt(utcNowUnixSeconds))
                return DlcEntitlementStatus.Expired;
            return Installed ? DlcEntitlementStatus.Usable : DlcEntitlementStatus.OwnedNotInstalled;
        }

        public static DlcEntitlement Unavailable => new(false, false);
        public static DlcEntitlement OwnedInstalled => new(true, true);
        public static DlcEntitlement OwnedNotInstalled => new(true, false);

        public static DlcEntitlement ProviderUnavailable(string? source = null) =>
            new(DlcEntitlementStatus.ProviderUnavailable, source);

        public static DlcEntitlement Unknown(string? source = null) =>
            new(DlcEntitlementStatus.Unknown, source);

        public static DlcEntitlement Grant(string? source, long expiresAtUnix = 0L, bool installed = true) =>
            new(true, installed, source, expiresAtUnix);
    }
}
