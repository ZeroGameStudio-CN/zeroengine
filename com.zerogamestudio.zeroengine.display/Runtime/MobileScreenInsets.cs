using System;
using System.Threading;
using UnityEngine;
using Screen = UnityEngine.Device.Screen;
using Application = UnityEngine.Device.Application;

namespace ZeroEngine.Display
{
    public enum DisplayScreenCorner
    {
        TopLeft = 0,
        TopRight = 1,
        BottomLeft = 2,
        BottomRight = 3
    }

    public enum ScreenInsetsSource
    {
        Desktop = 0,
        SafeAreaFallback = 1,
        AndroidRoundedCorners = 2
    }

    public readonly struct ScreenRoundedCorner
    {
        public ScreenRoundedCorner(Vector2 center, float radius)
        {
            Center = center;
            Radius = Mathf.Max(0f, radius);
        }

        public Vector2 Center { get; }
        public float Radius { get; }
        public bool IsValid => Radius > Mathf.Epsilon;
    }

    /// <summary>
    /// Current window safe-area rect and per-corner rounded-corner data in Unity bottom-left screen pixels.
    /// </summary>
    public readonly struct MobileScreenInsets
    {
        public MobileScreenInsets(
            Rect safeArea,
            Vector2 screenSize,
            ScreenRoundedCorner topLeft,
            ScreenRoundedCorner topRight,
            ScreenRoundedCorner bottomLeft,
            ScreenRoundedCorner bottomRight,
            float density,
            ScreenInsetsSource source,
            bool applyCornerComfort,
            bool shouldRetry = false)
        {
            SafeArea = safeArea;
            ScreenSize = screenSize;
            TopLeft = topLeft;
            TopRight = topRight;
            BottomLeft = bottomLeft;
            BottomRight = bottomRight;
            Density = density > 0f ? density : 1f;
            Source = source;
            ApplyCornerComfort = applyCornerComfort;
            ShouldRetry = shouldRetry;
        }

        public Rect SafeArea { get; }
        public Vector2 ScreenSize { get; }
        public ScreenRoundedCorner TopLeft { get; }
        public ScreenRoundedCorner TopRight { get; }
        public ScreenRoundedCorner BottomLeft { get; }
        public ScreenRoundedCorner BottomRight { get; }
        public float Density { get; }
        public ScreenInsetsSource Source { get; }
        public bool ApplyCornerComfort { get; }
        public bool ShouldRetry { get; }

        public ScreenRoundedCorner GetCorner(DisplayScreenCorner corner)
        {
            return corner switch
            {
                DisplayScreenCorner.TopLeft => TopLeft,
                DisplayScreenCorner.TopRight => TopRight,
                DisplayScreenCorner.BottomLeft => BottomLeft,
                DisplayScreenCorner.BottomRight => BottomRight,
                _ => default
            };
        }
    }

    /// <summary>
    /// Queries Android API 31+ per-corner rounded corners on the Android UI thread with bounded retries;
    /// falls back cleanly to Screen.safeArea on Android &lt; 31, iOS, Desktop, and Editor.
    /// </summary>
    public static class MobileScreenInsetsProvider
    {
        private const float RetryIntervalSeconds = 0.25f;
        private const int MaxConsecutiveRetries = 6;
        private const int AndroidUiThreadTimeoutMs = 50;

        private static MobileScreenInsets _cachedInsets;
        private static Rect _cachedSafeArea;
        private static Vector2Int _cachedScreenSize;
        private static ScreenOrientation _cachedOrientation;
        private static RuntimePlatform _cachedPlatform;
        private static int _cachedFrame = -1;
        private static float _nextRetryTime;
        private static int _retryCount;
        private static bool _hasCache;
        private static bool _loggedAndroidFailure;

        public static MobileScreenInsets GetCurrent()
        {
            Rect safeArea = Screen.safeArea;
            var screenSize = new Vector2Int(Screen.width, Screen.height);
            ScreenOrientation orientation = Screen.orientation;
            float realtime = Time.unscaledTime;
            bool windowUnchanged = _hasCache
                                   && _cachedSafeArea == safeArea
                                   && _cachedScreenSize == screenSize
                                   && _cachedOrientation == orientation
                                   && _cachedPlatform == Application.platform;

            if (!windowUnchanged)
                _retryCount = 0;

            if (!ShouldRefreshCache(
                    windowUnchanged,
                    _cachedInsets.ShouldRetry && _retryCount < MaxConsecutiveRetries,
                    _cachedFrame == Time.frameCount,
                    realtime,
                    _nextRetryTime))
            {
                return _cachedInsets;
            }

            if (windowUnchanged && _cachedInsets.ShouldRetry)
                _retryCount++;

            _cachedInsets = QueryCurrent(safeArea, screenSize);
            _cachedSafeArea = safeArea;
            _cachedScreenSize = screenSize;
            _cachedOrientation = orientation;
            _cachedPlatform = Application.platform;
            _cachedFrame = Time.frameCount;
            _nextRetryTime = realtime + RetryIntervalSeconds;
            _hasCache = true;
            return _cachedInsets;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void InvalidateCache()
        {
            _hasCache = false;
            _cachedFrame = -1;
            _nextRetryTime = 0f;
            _retryCount = 0;
            _loggedAndroidFailure = false;
        }

        internal static bool ShouldRefreshCache(
            bool windowUnchanged,
            bool shouldRetry,
            bool sameFrame,
            float realtime,
            float retryAt) =>
            !windowUnchanged || (shouldRetry && !sameFrame && realtime >= retryAt);

        public static MobileScreenInsets CreateFallback(
            Rect safeArea,
            Vector2 screenSize,
            RuntimePlatform platform,
            float density,
            bool shouldRetry = false)
        {
            bool mobile = platform == RuntimePlatform.Android || platform == RuntimePlatform.IPhonePlayer;
            return new MobileScreenInsets(
                safeArea,
                screenSize,
                default,
                default,
                default,
                default,
                density,
                mobile ? ScreenInsetsSource.SafeAreaFallback : ScreenInsetsSource.Desktop,
                applyCornerComfort: mobile,
                shouldRetry: shouldRetry);
        }

        private static MobileScreenInsets QueryCurrent(Rect safeArea, Vector2Int screenSize)
        {
            float fallbackDensity = Screen.dpi > 0f ? Screen.dpi / 160f : 1f;

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var version = new AndroidJavaClass("android.os.Build$VERSION");
                int sdkInt = version.GetStatic<int>("SDK_INT");
                if (sdkInt < 31)
                    return CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity);

                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity == null)
                    return CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity, shouldRetry: true);

                MobileScreenInsets result = CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity, shouldRetry: true);
                Exception uiException = null;
                using var done = new ManualResetEventSlim(false);

                activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
                {
                    try
                    {
                        using var window = activity.Call<AndroidJavaObject>("getWindow");
                        using var decorView = window?.Call<AndroidJavaObject>("getDecorView");
                        using var rootInsets = decorView?.Call<AndroidJavaObject>("getRootWindowInsets");
                        if (rootInsets == null)
                        {
                            result = CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity, shouldRetry: true);
                            return;
                        }

                        float density = ReadAndroidDensity(activity, fallbackDensity);
                        using var roundedCornerClass = new AndroidJavaClass("android.view.RoundedCorner");
                        ScreenRoundedCorner topLeft = ReadAndroidCorner(rootInsets, roundedCornerClass.GetStatic<int>("POSITION_TOP_LEFT"), screenSize.y);
                        ScreenRoundedCorner topRight = ReadAndroidCorner(rootInsets, roundedCornerClass.GetStatic<int>("POSITION_TOP_RIGHT"), screenSize.y);
                        ScreenRoundedCorner bottomLeft = ReadAndroidCorner(rootInsets, roundedCornerClass.GetStatic<int>("POSITION_BOTTOM_LEFT"), screenSize.y);
                        ScreenRoundedCorner bottomRight = ReadAndroidCorner(rootInsets, roundedCornerClass.GetStatic<int>("POSITION_BOTTOM_RIGHT"), screenSize.y);

                        result = new MobileScreenInsets(
                            safeArea,
                            screenSize,
                            topLeft,
                            topRight,
                            bottomLeft,
                            bottomRight,
                            density,
                            ScreenInsetsSource.AndroidRoundedCorners,
                            applyCornerComfort: true,
                            shouldRetry: false);
                    }
                    catch (Exception ex)
                    {
                        uiException = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                }));

                if (!done.Wait(AndroidUiThreadTimeoutMs))
                    return CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity, shouldRetry: true);

                if (uiException != null)
                {
                    LogAndroidFailureOnce(uiException);
                    return CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity);
                }

                return result;
            }
            catch (Exception exception)
            {
                LogAndroidFailureOnce(exception);
                return CreateFallback(safeArea, screenSize, RuntimePlatform.Android, fallbackDensity);
            }
#else
            return CreateFallback(safeArea, screenSize, Application.platform, fallbackDensity);
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static ScreenRoundedCorner ReadAndroidCorner(
            AndroidJavaObject rootInsets,
            int position,
            float screenHeight)
        {
            using var roundedCorner = rootInsets.Call<AndroidJavaObject>("getRoundedCorner", position);
            if (roundedCorner == null)
                return default;

            using var center = roundedCorner.Call<AndroidJavaObject>("getCenter");
            if (center == null)
                return default;

            float x = center.Get<int>("x");
            float androidY = center.Get<int>("y");
            float radius = roundedCorner.Call<int>("getRadius");
            return new ScreenRoundedCorner(new Vector2(x, screenHeight - androidY), radius);
        }

        private static float ReadAndroidDensity(AndroidJavaObject activity, float fallback)
        {
            using var resources = activity?.Call<AndroidJavaObject>("getResources");
            using var metrics = resources?.Call<AndroidJavaObject>("getDisplayMetrics");
            float density = metrics != null ? metrics.Get<float>("density") : fallback;
            return density > 0f ? density : fallback;
        }

        private static void LogAndroidFailureOnce(Exception exception)
        {
#if DEVELOPMENT_BUILD
            if (_loggedAndroidFailure)
                return;

            _loggedAndroidFailure = true;
            Debug.LogWarning($"[MobileScreenInsets] Rounded-corner query failed; using Screen.safeArea fallback. {exception.Message}");
#endif
        }
#endif
    }
}
