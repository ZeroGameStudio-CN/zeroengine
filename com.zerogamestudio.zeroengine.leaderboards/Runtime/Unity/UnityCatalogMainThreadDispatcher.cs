using System;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.Leaderboards.Unity
{
    /// <summary>
    /// Backwards-compatible facade forwarding main-thread dispatch and teardown registration
    /// to the shared ZeroEngine.PlayerRouting.Unity dispatcher.
    /// </summary>
    public static class UnityCatalogMainThreadDispatcher
    {
        public static void EnsureInitializedOnMainThread() =>
            PlayerRoutingMainThreadDispatcher.EnsureInitializedOnMainThread();

        public static bool IsMainThread => PlayerRoutingMainThreadDispatcher.IsMainThread;

        public static bool IsShuttingDown => PlayerRoutingMainThreadDispatcher.IsShuttingDown;

        public static bool TryPostToMainThread(Action action) =>
            PlayerRoutingMainThreadDispatcher.TryPostToMainThread(action);

        internal static bool RegisterTeardown(Action callback) =>
            PlayerRoutingMainThreadDispatcher.RegisterTeardown(callback);

        internal static void UnregisterTeardown(Action callback) =>
            PlayerRoutingMainThreadDispatcher.UnregisterTeardown(callback);
    }
}
