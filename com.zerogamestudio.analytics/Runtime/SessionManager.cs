using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// Session 管理器 - 跟踪会话生命周期（幂等订阅、支持显式停止、移动暂停刷新与冷启动后台 session_end 补发）
    /// </summary>
    public class SessionManager
    {
        private const int FocusFlushPersistenceBudgetMs = 250;
        private const string PendingSessionEndFileName = "pending-session-end.v1.json";
        private const long MinValidUnixMs = 1577836800000L; // 2020-01-01T00:00:00Z
        private const long MaxFutureToleranceMs = 86_400_000L; // 1 day
        private const long MaxPendingAgeMs = 7L * 24L * 60L * 60L * 1000L; // 7 days
        private const int MaxPendingFileBytes = 16 * 1024;
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private static SessionManager _instance;
        public static SessionManager Instance => _instance ??= new SessionManager();

        internal static string PendingSessionEndDirectoryOverrideForTests { get; set; }

        private ZGSServerProvider _serverProvider;
        private bool _subscribed;

        internal bool IsSubscribed => _subscribed;

        [Serializable]
        private sealed class PendingBackgroundSessionEnd
        {
            public int schema = 1;
            public string appId;
            public string sessionId;
            public int sessionNumber;
            public int durationSeconds;
            public long pausedAtUtcMs;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            _instance?.StopSession();
            _instance = null;
            PendingSessionEndDirectoryOverrideForTests = null;
        }

        /// <summary>
        /// 开始会话（重复调用不会重复注册应用生命周期回调）
        /// </summary>
        public void StartSession(ZGSServerProvider provider)
        {
            _serverProvider = provider;
            if (provider == null)
            {
                StopSession();
                return;
            }

            if (!_subscribed)
            {
                Application.quitting += OnApplicationQuit;
                Application.focusChanged += OnFocusChanged;
                _subscribed = true;
            }
        }

        /// <summary>
        /// 停止会话监听并解除生命周期回调
        /// </summary>
        public void StopSession()
        {
            if (_subscribed)
            {
                Application.quitting -= OnApplicationQuit;
                Application.focusChanged -= OnFocusChanged;
                _subscribed = false;
            }

            _serverProvider = null;
        }

        /// <summary>
        /// 移动端/主机切后台暂停时由生命周期宿主触发有界持久化刷新与后台 session_end 快照维护
        /// </summary>
        internal void HandleApplicationPause(bool paused)
        {
            HandleApplicationPause(paused, Application.isMobilePlatform, flushProvider: true, nowUtcMsOverride: null);
        }

        internal void HandleApplicationPause(
            bool paused,
            bool isMobilePlatform,
            bool flushProvider = true,
            long? nowUtcMsOverride = null)
        {
            ZGSServerProvider provider = _serverProvider;
            if (provider == null)
                return;

            if (paused)
            {
                if (isMobilePlatform)
                    TryPersistPendingBackgroundSessionEnd(provider, nowUtcMsOverride);

                if (flushProvider)
                {
                    provider.FlushPersistence(FocusFlushPersistenceBudgetMs);
                    provider.Flush();
                }

                return;
            }

            TryClearPendingBackgroundSessionEnd(provider, SessionInfo.SessionId);
        }

        /// <summary>
        /// 冷启动时补发上一移动会话切后台被系统回收前落盘的 session_end（确定性 event_id，幂等去重）
        /// </summary>
        internal bool TryBackfillPendingBackgroundSessionEnd(
            ZGSServerProvider provider,
            long? nowUtcMsOverride = null)
        {
            if (provider == null || !provider.HasDurableEventStore)
                return false;

            if (!TryResolvePendingFilePath(provider, out string path, out string trustRoot))
                return false;

            if (CrashSentinelSanitizer.HasUnsafePath(path, trustRoot) || !File.Exists(path))
                return false;

            if (!TryReadPendingSnapshot(path, out PendingBackgroundSessionEnd snapshot))
            {
                TryDeleteFileQuietly(path);
                return false;
            }

            long nowUtcMs = nowUtcMsOverride ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (snapshot.schema != 1 ||
                string.IsNullOrWhiteSpace(snapshot.sessionId) ||
                !string.Equals(snapshot.appId, provider.CanonicalAppId, StringComparison.OrdinalIgnoreCase) ||
                snapshot.pausedAtUtcMs < MinValidUnixMs ||
                snapshot.pausedAtUtcMs > nowUtcMs + MaxFutureToleranceMs ||
                nowUtcMs - snapshot.pausedAtUtcMs > MaxPendingAgeMs)
            {
                TryDeleteFileQuietly(path);
                return false;
            }

            if (string.Equals(snapshot.sessionId, SessionInfo.SessionId, StringComparison.Ordinal))
                return false;

            string safePreviousSessionId = CrashSentinelSanitizer.SanitizeIdentifier(snapshot.sessionId, 64, string.Empty);
            if (string.IsNullOrEmpty(safePreviousSessionId))
            {
                TryDeleteFileQuietly(path);
                return false;
            }

            string eventId = BuildPendingSessionEndEventId(safePreviousSessionId, snapshot.pausedAtUtcMs);
            var props = new Dictionary<string, object>
            {
                ["duration_seconds"] = Math.Max(0, snapshot.durationSeconds),
                ["session_number"] = Math.Max(0, snapshot.sessionNumber),
                ["ended_in_background"] = true,
                ["previous_session_id"] = safePreviousSessionId
            };

            bool accepted = provider.TryLogEvent(
                "session_end",
                props,
                new AnalyticsEventOptions(eventId, snapshot.pausedAtUtcMs, durable: true),
                sessionIdOverride: safePreviousSessionId,
                sequenceOverride: 0L);
            if (!accepted)
                return false;

            TryDeleteFileQuietly(path);
            return true;
        }

        /// <summary>
        /// 获取当前会话时长（秒）- 使用 SessionInfo.SessionDurationSeconds
        /// </summary>
        public int GetSessionDurationSeconds() => SessionInfo.SessionDurationSeconds;

        private void OnApplicationQuit()
        {
            ZGSServerProvider provider = _serverProvider;
            TryClearPendingBackgroundSessionEnd(provider, SessionInfo.SessionId);
            StopSession();
            provider?.EndSession(GetSessionDurationSeconds());
        }

        private void OnFocusChanged(bool hasFocus)
        {
            if (!hasFocus && _serverProvider != null)
            {
                _serverProvider.FlushPersistence(FocusFlushPersistenceBudgetMs);
                _serverProvider.Flush();
            }
        }

        internal static string BuildPendingSessionEndEventId(string previousSessionId, long pausedAtUtcMs)
        {
            string seed = (previousSessionId ?? string.Empty) + "|" + pausedAtUtcMs.ToString(CultureInfo.InvariantCulture);
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(seed));
            var hex = new StringBuilder(32);
            for (int i = 0; i < 16; i++)
                hex.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));
            return "zgs.session_end." + hex;
        }

        private static bool TryResolvePendingFilePath(
            ZGSServerProvider provider,
            out string filePath,
            out string trustRoot)
        {
            filePath = null;
            trustRoot = null;
            if (provider == null)
                return false;

            string dir = !string.IsNullOrEmpty(PendingSessionEndDirectoryOverrideForTests)
                ? PendingSessionEndDirectoryOverrideForTests
                : provider.SessionStateDirectory;
            if (string.IsNullOrWhiteSpace(dir))
                return false;

            try
            {
                string fullDir = Path.GetFullPath(dir);
                trustRoot = Path.GetDirectoryName(fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(trustRoot))
                    return false;
                filePath = Path.Combine(fullDir, PendingSessionEndFileName);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void TryPersistPendingBackgroundSessionEnd(ZGSServerProvider provider, long? nowUtcMsOverride)
        {
            if (provider == null || !provider.HasDurableEventStore)
                return;
            if (string.IsNullOrWhiteSpace(SessionInfo.SessionId))
                return;
            if (!TryResolvePendingFilePath(provider, out string path, out string trustRoot))
                return;
            if (CrashSentinelSanitizer.HasUnsafePath(path, trustRoot))
                return;

            string tempPath = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                    if (CrashSentinelSanitizer.HasUnsafePath(dir, trustRoot))
                        return;
                }

                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return;

                var payload = new PendingBackgroundSessionEnd
                {
                    schema = 1,
                    appId = provider.CanonicalAppId,
                    sessionId = SessionInfo.SessionId,
                    sessionNumber = SessionInfo.SessionNumber,
                    durationSeconds = Math.Max(0, GetSessionDurationSeconds()),
                    pausedAtUtcMs = nowUtcMsOverride ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };

                string json = JsonUtility.ToJson(payload);
                tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json, Utf8NoBom);
                if (File.Exists(path))
                    File.Replace(tempPath, path, null);
                else
                    File.Move(tempPath, path);
                tempPath = null;
            }
            catch
            {
                if (!string.IsNullOrEmpty(tempPath))
                    TryDeleteFileQuietly(tempPath);
            }
        }

        private static void TryClearPendingBackgroundSessionEnd(ZGSServerProvider provider, string expectedSessionId)
        {
            if (provider == null || string.IsNullOrWhiteSpace(expectedSessionId))
                return;
            if (!TryResolvePendingFilePath(provider, out string path, out string trustRoot))
                return;
            if (CrashSentinelSanitizer.HasUnsafePath(path, trustRoot) || !File.Exists(path))
                return;

            if (!TryReadPendingSnapshot(path, out PendingBackgroundSessionEnd existing) ||
                string.Equals(existing.sessionId, expectedSessionId, StringComparison.Ordinal))
            {
                TryDeleteFileQuietly(path);
            }
        }

        private static bool TryReadPendingSnapshot(string path, out PendingBackgroundSessionEnd snapshot)
        {
            snapshot = null;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return false;

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[MaxPendingFileBytes + 1];
                int totalRead = 0;
                while (totalRead < buffer.Length)
                {
                    int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                    if (read <= 0)
                        break;
                    totalRead += read;
                }

                if (totalRead <= 0 || totalRead > MaxPendingFileBytes)
                    return false;

                int offset = totalRead >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
                string json = Encoding.UTF8.GetString(buffer, offset, totalRead - offset);
                if (string.IsNullOrWhiteSpace(json))
                    return false;

                snapshot = JsonUtility.FromJson<PendingBackgroundSessionEnd>(json);
                return snapshot != null;
            }
            catch
            {
                return false;
            }
        }

        private static void TryDeleteFileQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }
    }
}
