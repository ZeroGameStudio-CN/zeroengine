#nullable enable

namespace ZeroEngine.Dlc
{
    public readonly struct DlcEntitlement
    {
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
        }

        public bool Owned { get; }
        public bool Installed { get; }
        public string? Source { get; }
        public long ExpiresAtUnix { get; }
        public bool HasExpiration => ExpiresAtUnix > 0L;
        public bool CanUse => Owned && Installed;

        public bool IsExpiredAt(long utcNowUnixSeconds) => HasExpiration && utcNowUnixSeconds >= ExpiresAtUnix;
        public bool IsOwnedAt(long utcNowUnixSeconds) => Owned && !IsExpiredAt(utcNowUnixSeconds);
        public bool CanUseAt(long utcNowUnixSeconds) => IsOwnedAt(utcNowUnixSeconds) && Installed;

        public static DlcEntitlement Unavailable => new(false, false);
        public static DlcEntitlement OwnedInstalled => new(true, true);
        public static DlcEntitlement OwnedNotInstalled => new(true, false);

        public static DlcEntitlement Grant(string? source, long expiresAtUnix = 0L, bool installed = true) =>
            new(true, installed, source, expiresAtUnix);
    }
}
