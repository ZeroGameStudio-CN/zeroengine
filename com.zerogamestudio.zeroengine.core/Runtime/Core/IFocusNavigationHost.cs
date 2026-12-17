using System;

namespace ZeroEngine.Core
{
    /// <summary>
    /// Minimal navigation-hold contract implemented by UI focus scopes so input capture controllers
    /// can suspend and restore panel focus without adding a package dependency on ZeroEngine.UI.
    /// </summary>
    public interface IFocusNavigationHost
    {
        bool Active { get; }
        bool NavigationVisible { get; }
        int Revision { get; }
        UnityEngine.Object EventSystemObject { get; }
        IDisposable HoldNavigation();
        bool Restore();
    }
}
