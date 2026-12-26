namespace ZeroEngine.Dlc
{
    public enum ContentAvailabilityStatus
    {
        Available = 0,
        MissingContentPack = 1,
        DlcNotOwned = 2,
        DlcNotInstalled = 3,
        InvalidContentPack = 4,
        ProviderUnavailable = 5,
        EntitlementExpired = 6,
        Unknown = 7
    }
}
