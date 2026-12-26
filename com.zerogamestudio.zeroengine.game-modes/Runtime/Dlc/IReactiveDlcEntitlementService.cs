using System;

#nullable enable

namespace ZeroEngine.Dlc
{
    /// <summary>
    /// Reactive extension of <see cref="IDlcEntitlementService"/> for platform providers
    /// that can detect live entitlement/installation changes (e.g. Steam DlcInstalled_t or focus refresh).
    /// </summary>
    public interface IReactiveDlcEntitlementService : IDlcEntitlementService
    {
        event Action? EntitlementsChanged;

        /// <summary>
        /// Forces a synchronous cache/provider re-check and raises <see cref="EntitlementsChanged"/>
        /// when the observed entitlement state changes.
        /// </summary>
        void Refresh();
    }
}
