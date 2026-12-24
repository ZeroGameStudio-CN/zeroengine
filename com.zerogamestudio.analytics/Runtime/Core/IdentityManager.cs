using System;
using System.Collections.Generic;

namespace ZGS.Analytics
{
    /// <summary>
    /// 身份管理器 - 管理多平台用户身份（线程安全，支持按平台解绑与冻结快照）
    /// </summary>
    public static class IdentityManager
    {
        private static readonly object SyncRoot = new();
        private static readonly Dictionary<string, UserIdentity> _identities =
            new Dictionary<string, UserIdentity>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 设置/更新平台身份（存储防御性副本，且日志不输出原始平台用户 ID）
        /// </summary>
        public static void SetIdentity(UserIdentity identity)
        {
            if (identity == null || string.IsNullOrWhiteSpace(identity.Platform))
            {
                AnalyticsLog.LogWarning("[ZGS.Analytics] SetIdentity: identity or platform is null");
                return;
            }

            UserIdentity copy = CloneIdentity(identity);
            lock (SyncRoot)
            {
                _identities[copy.Platform] = copy;
            }

            AnalyticsLog.Log(
                $"[ZGS.Analytics] Identity set: platform={copy.Platform}, has_uid={!string.IsNullOrEmpty(copy.PlatformUserId)}");
        }

        /// <summary>
        /// 获取指定平台的身份副本
        /// </summary>
        public static UserIdentity GetIdentity(string platform)
        {
            if (string.IsNullOrWhiteSpace(platform))
                return null;

            lock (SyncRoot)
            {
                return _identities.TryGetValue(platform.Trim(), out UserIdentity identity)
                    ? CloneIdentity(identity)
                    : null;
            }
        }

        /// <summary>
        /// 移除单个平台的身份（用于单平台登出/切号）
        /// </summary>
        public static bool RemoveIdentity(string platform)
        {
            if (string.IsNullOrWhiteSpace(platform))
                return false;

            string key = platform.Trim();
            bool removed;
            lock (SyncRoot)
            {
                removed = _identities.Remove(key);
            }

            if (removed)
                AnalyticsLog.Log($"[ZGS.Analytics] Identity removed: platform={key}");
            return removed;
        }

        /// <summary>
        /// 获取当前所有身份的冻结深拷贝快照（后续切号/解绑不影响已采集快照）
        /// </summary>
        public static List<UserIdentity> SnapshotIdentities()
        {
            lock (SyncRoot)
            {
                var snapshot = new List<UserIdentity>(_identities.Count);
                foreach (UserIdentity identity in _identities.Values)
                    snapshot.Add(CloneIdentity(identity));
                return snapshot;
            }
        }

        /// <summary>
        /// 获取所有已设置的身份（返回隔离快照，枚举期间安全）
        /// </summary>
        public static IEnumerable<UserIdentity> GetAllIdentities()
        {
            return SnapshotIdentities();
        }

        /// <summary>
        /// 检查是否有任何平台身份
        /// </summary>
        public static bool HasAnyIdentity
        {
            get
            {
                lock (SyncRoot)
                    return _identities.Count > 0;
            }
        }

        /// <summary>
        /// 清除所有身份
        /// </summary>
        public static void ClearAll()
        {
            lock (SyncRoot)
            {
                _identities.Clear();
            }
        }

        /// <summary>
        /// 将所有身份转换为列表 (用于事件附加)
        /// </summary>
        public static List<Dictionary<string, object>> ToList()
        {
            List<UserIdentity> snapshot = SnapshotIdentities();
            var list = new List<Dictionary<string, object>>(snapshot.Count);
            foreach (UserIdentity identity in snapshot)
                list.Add(identity.ToDictionary());
            return list;
        }

        private static UserIdentity CloneIdentity(UserIdentity source)
        {
            var clone = new UserIdentity
            {
                Platform = source.Platform?.Trim(),
                PlatformUserId = source.PlatformUserId?.Trim(),
                DisplayName = source.DisplayName,
                Country = source.Country,
                CustomProperties = source.CustomProperties != null
                    ? new Dictionary<string, object>(source.CustomProperties)
                    : new Dictionary<string, object>()
            };
            return clone;
        }
    }
}
