using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    public static class DisplayMath
    {
        public static DisplayCapabilities BuildCapabilities(
            DisplayPlatformFamily platform,
            DisplayPolicy policy,
            bool isHandheld)
        {
            policy ??= DisplayPolicy.CreateDefault();
            bool isMobile = platform == DisplayPlatformFamily.Android || platform == DisplayPlatformFamily.IOS;
            if (isMobile)
            {
                return new DisplayCapabilities(
                    platform,
                    supportsWindowModes: false,
                    supportsResolutionSwitching: false,
                    supportsExclusiveFullScreen: false,
                    supportsRefreshRateSelection: false,
                    supportsVSyncToggle: false,
                    supportsCursorConfinement: false,
                    supportsWindowedWorkArea: false,
                    isHandheld: true,
                    allowedFullScreenModes: new[] { FullScreenMode.FullScreenWindow });
            }

            var allowed = new List<FullScreenMode>();
            var configured = policy.allowedDesktopModes;
            if (configured != null)
            {
                for (int i = 0; i < configured.Count; i++)
                {
                    FullScreenMode candidate = configured[i];
                    if (candidate == FullScreenMode.ExclusiveFullScreen && platform == DisplayPlatformFamily.MacOS)
                        continue;
                    if (!allowed.Contains(candidate))
                        allowed.Add(candidate);
                }
            }

            if (allowed.Count == 0)
                allowed.Add(FullScreenMode.FullScreenWindow);

            bool supportsExclusive = allowed.Contains(FullScreenMode.ExclusiveFullScreen);
            return new DisplayCapabilities(
                platform,
                supportsWindowModes: allowed.Count > 1,
                supportsResolutionSwitching: true,
                supportsExclusiveFullScreen: supportsExclusive,
                supportsRefreshRateSelection: supportsExclusive,
                supportsVSyncToggle: true,
                supportsCursorConfinement: platform == DisplayPlatformFamily.Windows
                                           || platform == DisplayPlatformFamily.MacOS
                                           || platform == DisplayPlatformFamily.Linux,
                supportsWindowedWorkArea: platform == DisplayPlatformFamily.Windows
                                          || platform == DisplayPlatformFamily.MacOS
                                          || platform == DisplayPlatformFamily.Linux,
                isHandheld: isHandheld,
                allowedFullScreenModes: allowed);
        }

        public static FullScreenMode NormalizeFullScreenMode(
            FullScreenMode requested,
            DisplayCapabilities capabilities,
            DisplayPolicy policy)
        {
            policy ??= DisplayPolicy.CreateDefault();
            if (capabilities.IsMobile)
                return FullScreenMode.FullScreenWindow;

            if (requested == FullScreenMode.MaximizedWindow && !capabilities.IsModeAllowed(FullScreenMode.MaximizedWindow))
                requested = FullScreenMode.FullScreenWindow;

            if (capabilities.IsModeAllowed(requested))
                return requested;

            if (capabilities.IsModeAllowed(policy.defaultDesktopMode))
                return policy.defaultDesktopMode;

            return capabilities.AllowedFullScreenModes.Count > 0
                ? capabilities.AllowedFullScreenModes[0]
                : FullScreenMode.FullScreenWindow;
        }

        public static bool IsResolutionAllowedByAspect(
            int width,
            int height,
            DisplayPolicy policy,
            bool allowAlternateAspect)
        {
            policy ??= DisplayPolicy.CreateDefault();
            if (width < policy.minResolutionWidth || height < policy.minResolutionHeight)
                return false;

            if (policy.aspectMode == DisplayAspectPolicyMode.Free)
                return true;

            if (policy.primaryAspect.Matches(width, height))
                return true;

            if (policy.aspectMode == DisplayAspectPolicyMode.AspectSet && allowAlternateAspect && policy.alternateAspects != null)
            {
                for (int i = 0; i < policy.alternateAspects.Count; i++)
                {
                    if (policy.alternateAspects[i].Matches(width, height))
                        return true;
                }
            }

            return false;
        }

        public static bool IsAlternateAspect(int width, int height, DisplayPolicy policy)
        {
            if (policy == null || policy.aspectMode != DisplayAspectPolicyMode.AspectSet || policy.alternateAspects == null)
                return false;

            if (policy.primaryAspect.Matches(width, height))
                return false;

            for (int i = 0; i < policy.alternateAspects.Count; i++)
            {
                if (policy.alternateAspects[i].Matches(width, height))
                    return true;
            }
            return false;
        }

        public static Resolution NormalizeResolution(
            int requestedWidth,
            int requestedHeight,
            RefreshRate requestedRefresh,
            Resolution[] supportedModes,
            DisplayPolicy policy,
            bool allowAlternateAspect)
        {
            policy ??= DisplayPolicy.CreateDefault();
            int width = requestedWidth > 0 ? requestedWidth : policy.defaultFallbackWidth;
            int height = requestedHeight > 0 ? requestedHeight : policy.defaultFallbackHeight;

            if (IsResolutionAllowedByAspect(width, height, policy, allowAlternateAspect))
            {
                return new Resolution
                {
                    width = width,
                    height = height,
                    refreshRateRatio = requestedRefresh
                };
            }

            if (supportedModes != null && supportedModes.Length > 0)
            {
                bool found = false;
                Resolution best = default;
                long bestDist = long.MaxValue;
                long targetArea = (long)width * height;

                for (int i = 0; i < supportedModes.Length; i++)
                {
                    Resolution mode = supportedModes[i];
                    if (!IsResolutionAllowedByAspect(mode.width, mode.height, policy, allowAlternateAspect))
                        continue;

                    long dist = Math.Abs((long)mode.width * mode.height - targetArea);
                    if (!found || dist < bestDist)
                    {
                        found = true;
                        bestDist = dist;
                        best = new Resolution
                        {
                            width = mode.width,
                            height = mode.height,
                            refreshRateRatio = RefreshRateEquality.IsSpecified(requestedRefresh)
                                ? requestedRefresh
                                : mode.refreshRateRatio
                        };
                    }
                }

                if (found)
                    return best;

                // If aspect filtering eliminated every reported mode (for example notched/non-standard displays),
                // fall back to the closest real mode instead of fabricating a non-existent resolution.
                for (int i = 0; i < supportedModes.Length; i++)
                {
                    Resolution mode = supportedModes[i];
                    if (mode.width < policy.minResolutionWidth || mode.height < policy.minResolutionHeight)
                        continue;

                    long dist = Math.Abs((long)mode.width * mode.height - targetArea);
                    if (!found || dist < bestDist)
                    {
                        found = true;
                        bestDist = dist;
                        best = mode;
                    }
                }

                if (found)
                    return best;
            }

            if (policy.aspectMode != DisplayAspectPolicyMode.Free && policy.primaryAspect.width > 0 && policy.primaryAspect.height > 0)
            {
                int w = Mathf.Max(policy.minResolutionWidth, width);
                int h = Mathf.Max(policy.minResolutionHeight, Mathf.RoundToInt(w / policy.primaryAspect.Ratio));
                return new Resolution { width = w, height = h, refreshRateRatio = requestedRefresh };
            }

            return new Resolution
            {
                width = Mathf.Max(policy.minResolutionWidth, width),
                height = Mathf.Max(policy.minResolutionHeight, height),
                refreshRateRatio = requestedRefresh
            };
        }

        public static Resolution ResolveWindowedResolution(
            int requestedWidth,
            int requestedHeight,
            RefreshRate requestedRefresh,
            WindowedWorkAreaBounds workAreaBounds,
            Resolution[] supportedModes,
            DisplayPolicy policy,
            bool allowAlternateAspect)
        {
            policy ??= DisplayPolicy.CreateDefault();
            Resolution normalized = NormalizeResolution(
                requestedWidth, requestedHeight, requestedRefresh, supportedModes, policy, allowAlternateAspect);

            if (!policy.clampWindowedToWorkArea || !workAreaBounds.IsTrusted)
                return normalized;

            Vector2Int maxClient = workAreaBounds.MaxClientSize;
            if (normalized.width <= maxClient.x && normalized.height <= maxClient.y)
                return normalized;

            bool preferAlternate = allowAlternateAspect && IsAlternateAspect(normalized.width, normalized.height, policy);
            bool found = false;
            bool bestMatchesAspect = false;
            long bestArea = -1;
            int bestWidth = -1;
            Resolution best = normalized;

            void Consider(int candidateW, int candidateH)
            {
                if (candidateW <= 0 || candidateH <= 0 || candidateW > maxClient.x || candidateH > maxClient.y)
                    return;
                if (!IsResolutionAllowedByAspect(candidateW, candidateH, policy, allowAlternateAspect))
                    return;

                bool matchesAspect = IsAlternateAspect(candidateW, candidateH, policy) == preferAlternate;
                long area = (long)candidateW * candidateH;
                if (!found
                    || (matchesAspect && !bestMatchesAspect)
                    || (matchesAspect == bestMatchesAspect && (area > bestArea || (area == bestArea && candidateW > bestWidth))))
                {
                    found = true;
                    bestMatchesAspect = matchesAspect;
                    bestArea = area;
                    bestWidth = candidateW;
                    best = new Resolution
                    {
                        width = candidateW,
                        height = candidateH,
                        refreshRateRatio = normalized.refreshRateRatio
                    };
                }
            }

            if (supportedModes != null)
            {
                for (int i = 0; i < supportedModes.Length; i++)
                    Consider(supportedModes[i].width, supportedModes[i].height);
            }

            if (policy.standardWindowedResolutions != null)
            {
                for (int i = 0; i < policy.standardWindowedResolutions.Count; i++)
                {
                    Vector2Int std = policy.standardWindowedResolutions[i];
                    Consider(std.x, std.y);
                }
            }

            if (found)
                return best;

            if (policy.aspectMode == DisplayAspectPolicyMode.Free)
            {
                return new Resolution
                {
                    width = Mathf.Max(1, Mathf.Min(normalized.width, maxClient.x)),
                    height = Mathf.Max(1, Mathf.Min(normalized.height, maxClient.y)),
                    refreshRateRatio = normalized.refreshRateRatio
                };
            }

            AspectRatioSpec targetSpec = preferAlternate && policy.alternateAspects != null && policy.alternateAspects.Count > 0
                ? policy.alternateAspects[0]
                : policy.primaryAspect;
            int aw = Mathf.Max(1, targetSpec.width);
            int ah = Mathf.Max(1, targetSpec.height);
            int units = Mathf.Max(1, Mathf.Min(maxClient.x / aw, maxClient.y / ah));
            return new Resolution
            {
                width = units * aw,
                height = units * ah,
                refreshRateRatio = normalized.refreshRateRatio
            };
        }

        public static RefreshRate ResolveRefreshRate(
            int width,
            int height,
            RefreshRate requestedRefresh,
            int preferredRefreshHz,
            FullScreenMode mode,
            int vSyncCount,
            int frameRateLimit,
            Resolution[] supportedModes,
            RefreshRate currentDisplayRefresh)
        {
            if (mode != FullScreenMode.ExclusiveFullScreen)
                return RefreshRateEquality.IsSpecified(currentDisplayRefresh) ? currentDisplayRefresh : default;

            if (RefreshRateEquality.IsSpecified(requestedRefresh))
            {
                if (supportedModes != null && supportedModes.Length > 0)
                {
                    for (int i = 0; i < supportedModes.Length; i++)
                    {
                        if (supportedModes[i].width == width
                            && supportedModes[i].height == height
                            && RefreshRateEquality.AreEqual(supportedModes[i].refreshRateRatio, requestedRefresh))
                        {
                            return supportedModes[i].refreshRateRatio;
                        }
                    }
                }
                return requestedRefresh;
            }

            int targetHz = preferredRefreshHz > 0
                ? preferredRefreshHz
                : (vSyncCount == 0 && frameRateLimit > 0 ? frameRateLimit : 0);

            if (targetHz <= 0)
                return RefreshRateEquality.IsSpecified(currentDisplayRefresh) ? currentDisplayRefresh : default;

            if (supportedModes != null && supportedModes.Length > 0)
            {
                bool found = false;
                RefreshRate best = default;
                double bestDiff = double.MaxValue;
                for (int i = 0; i < supportedModes.Length; i++)
                {
                    if (supportedModes[i].width != width || supportedModes[i].height != height)
                        continue;

                    double hz = RefreshRateEquality.ToHertz(supportedModes[i].refreshRateRatio);
                    double diff = Math.Abs(hz - targetHz);
                    if (!found || diff < bestDiff)
                    {
                        found = true;
                        bestDiff = diff;
                        best = supportedModes[i].refreshRateRatio;
                    }
                }

                if (found)
                    return best;
            }

            return RefreshRateEquality.FromHz(targetHz);
        }

        public static int ResolveEffectiveFrameRate(
            DisplayPlatformFamily platform,
            int vSyncCount,
            int preferredFrameRateLimit,
            double displayRefreshHz,
            DisplayPolicy policy)
        {
            policy ??= DisplayPolicy.CreateDefault();
            bool isMobile = platform == DisplayPlatformFamily.Android || platform == DisplayPlatformFamily.IOS;
            if (!isMobile)
                return vSyncCount > 0 ? -1 : (preferredFrameRateLimit > 0 ? preferredFrameRateLimit : -1);

            int requested = preferredFrameRateLimit > 0 ? preferredFrameRateLimit : policy.mobileDefaultFrameRate;
            if (requested <= 0)
                requested = 60;

            if (displayRefreshHz > 15d)
            {
                int maxHz = Mathf.Max(30, Mathf.RoundToInt((float)displayRefreshHz));
                requested = Mathf.Min(requested, maxHz);

                // Pick the closest reachable integer divisor of the display refresh rate when within 2 Hz or snapping cleanly.
                int bestDivisorRate = requested;
                double bestGap = double.MaxValue;
                for (int divisor = 1; divisor <= 4; divisor++)
                {
                    int candidate = Mathf.RoundToInt((float)(displayRefreshHz / divisor));
                    if (candidate < 20) continue;
                    double gap = Math.Abs(candidate - requested);
                    if (gap < bestGap)
                    {
                        bestGap = gap;
                        bestDivisorRate = candidate;
                    }
                }

                if (bestGap <= 5d)
                    return bestDivisorRate;
            }

            return requested;
        }

        public static bool ShouldCallSetResolution(
            bool hasCommittedDisplay,
            int lastWidth,
            int lastHeight,
            FullScreenMode lastMode,
            RefreshRate lastRefresh,
            int nextWidth,
            int nextHeight,
            FullScreenMode nextMode,
            RefreshRate nextRefresh)
        {
            if (!hasCommittedDisplay)
                return true;

            if (lastWidth != nextWidth || lastHeight != nextHeight || lastMode != nextMode)
                return true;

            if (nextMode == FullScreenMode.ExclusiveFullScreen)
                return !RefreshRateEquality.AreEqual(lastRefresh, nextRefresh);

            return false;
        }

        public static bool HasWindowedClientMismatch(
            RectInt clientRect,
            Vector2Int screenSize,
            int tolerancePixels = 4)
        {
            if (clientRect.width <= 0 || clientRect.height <= 0 || screenSize.x <= 0 || screenSize.y <= 0)
                return false;

            int tol = Mathf.Max(0, tolerancePixels);
            return Math.Abs(clientRect.width - screenSize.x) > tol
                || Math.Abs(clientRect.height - screenSize.y) > tol;
        }

        public static bool IsWindowOutsideWorkArea(
            RectInt windowRect,
            RectInt workArea,
            int tolerancePixels = 4)
        {
            if (windowRect.width <= 0 || windowRect.height <= 0 || workArea.width <= 0 || workArea.height <= 0)
                return false;

            int tol = Mathf.Max(0, tolerancePixels);
            return windowRect.xMin < workArea.xMin - tol
                || windowRect.yMin < workArea.yMin - tol
                || windowRect.xMax > workArea.xMax + tol
                || windowRect.yMax > workArea.yMax + tol;
        }

        public static Vector2Int ComputeWorkAreaClampPosition(RectInt windowRect, RectInt workArea)
        {
            if (windowRect.width <= 0 || windowRect.height <= 0 || workArea.width <= 0 || workArea.height <= 0)
                return windowRect.position;

            int maxX = Math.Max(workArea.xMin, workArea.xMax - windowRect.width);
            int maxY = Math.Max(workArea.yMin, workArea.yMax - windowRect.height);
            int x = Mathf.Clamp(windowRect.xMin, workArea.xMin, maxX);
            int y = Mathf.Clamp(windowRect.yMin, workArea.yMin, maxY);
            return new Vector2Int(x, y);
        }

        public static IReadOnlyList<Resolution> FilterSupportedResolutions(
            Resolution[] reportedModes,
            FullScreenMode targetMode,
            WindowedWorkAreaBounds workAreaBounds,
            DisplayPolicy policy,
            bool allowAlternateAspect)
        {
            policy ??= DisplayPolicy.CreateDefault();
            var unique = new Dictionary<(int w, int h), Resolution>();

            void AddCandidate(Resolution res)
            {
                if (!IsResolutionAllowedByAspect(res.width, res.height, policy, allowAlternateAspect))
                    return;
                if (targetMode == FullScreenMode.Windowed && policy.clampWindowedToWorkArea && workAreaBounds.IsTrusted)
                {
                    if (res.width > workAreaBounds.MaxClientSize.x || res.height > workAreaBounds.MaxClientSize.y)
                        return;
                }

                var key = (res.width, res.height);
                if (!unique.TryGetValue(key, out Resolution existing)
                    || RefreshRateEquality.ToHertz(res.refreshRateRatio) > RefreshRateEquality.ToHertz(existing.refreshRateRatio))
                {
                    unique[key] = res;
                }
            }

            if (reportedModes != null)
            {
                for (int i = 0; i < reportedModes.Length; i++)
                    AddCandidate(reportedModes[i]);
            }

            if (targetMode == FullScreenMode.Windowed && policy.standardWindowedResolutions != null)
            {
                for (int i = 0; i < policy.standardWindowedResolutions.Count; i++)
                {
                    Vector2Int std = policy.standardWindowedResolutions[i];
                    AddCandidate(new Resolution { width = std.x, height = std.y });
                }
            }

            var list = new List<Resolution>(unique.Values);
            list.Sort((a, b) =>
            {
                int wCmp = b.width.CompareTo(a.width);
                return wCmp != 0 ? wCmp : b.height.CompareTo(a.height);
            });
            return list;
        }
    }
}
