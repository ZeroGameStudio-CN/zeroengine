using System;
using UnityEditor;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor.Dashboard
{
    internal enum DashboardExecutionStatus { Succeeded, Unavailable, Cancelled, MenuMissing, Failed }

    internal sealed class DashboardExecutionResult
    {
        internal DashboardExecutionResult(DashboardExecutionStatus status, string message, Exception exception = null, DashboardDiagnostic diagnostic = null)
        { Status = status; Message = message ?? string.Empty; Exception = exception; Diagnostic = diagnostic; }
        internal DashboardExecutionStatus Status { get; }
        internal string Message { get; }
        internal Exception Exception { get; }
        internal DashboardDiagnostic Diagnostic { get; }
    }

    internal interface IDashboardExecutionHost
    {
        bool IsPlaying { get; }
        bool Confirm(DashboardEntry entry);
        bool ExecuteMenuItem(string menuPath);
        void LogException(Exception exception);
    }

    internal static class DashboardEntryExecutor
    {
        internal static DashboardExecutionResult Execute(DashboardEntry entry) => Execute(entry, UnityDashboardExecutionHost.Instance);
        internal static DashboardExecutionResult Execute(DashboardEntry entry, DashboardActionRegistry registry, EditorWindow owner) =>
            Execute(entry, registry, owner, UnityDashboardExecutionHost.Instance);

        internal static DashboardExecutionResult Execute(DashboardEntry entry, IDashboardExecutionHost host)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (host == null) throw new ArgumentNullException(nameof(host));
            var avail = CheckAvailability(entry, host.IsPlaying);
            if (avail != null) return avail;
            if (entry.ExecutionKind != DashboardEntryExecutionKind.LegacyMenu)
                return new DashboardExecutionResult(DashboardExecutionStatus.Failed, "Provider action 必须通过工作台动作注册表执行。");
            if ((entry.Safety == DashboardEntrySafety.ProjectWrite || entry.Safety == DashboardEntrySafety.Destructive) && !host.Confirm(entry))
                return new DashboardExecutionResult(DashboardExecutionStatus.Cancelled, "已取消执行。");
            try
            {
                return host.ExecuteMenuItem(entry.MenuPath)
                    ? new DashboardExecutionResult(DashboardExecutionStatus.Succeeded, "执行成功。")
                    : new DashboardExecutionResult(DashboardExecutionStatus.MenuMissing, $"Unity 无法执行旧版菜单路径 '{entry.MenuPath}'。");
            }
            catch (Exception ex)
            {
                host.LogException(ex);
                return new DashboardExecutionResult(DashboardExecutionStatus.Failed, $"旧版菜单执行异常 {ex.GetType().Name}：{ex.Message}", ex);
            }
        }

        internal static DashboardExecutionResult Execute(DashboardEntry entry, DashboardActionRegistry registry, EditorWindow owner, IDashboardExecutionHost host)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (!owner) throw new ArgumentNullException(nameof(owner));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (entry.ExecutionKind == DashboardEntryExecutionKind.LegacyMenu) return Execute(entry, host);

            var avail = CheckAvailability(entry, host.IsPlaying);
            if (avail != null) return avail;
            if (!registry.TryGetState(entry, out var state, out var diag)) return new DashboardExecutionResult(DashboardExecutionStatus.Failed, diag.Message, diagnostic: diag);
            if (!state.Enabled) return new DashboardExecutionResult(DashboardExecutionStatus.Unavailable, state.DisabledReason);
            if ((entry.Safety == DashboardEntrySafety.ProjectWrite || entry.Safety == DashboardEntrySafety.Destructive) && !host.Confirm(entry))
                return new DashboardExecutionResult(DashboardExecutionStatus.Cancelled, "已取消执行。");
            if (!registry.TryGetState(entry, out state, out diag)) return new DashboardExecutionResult(DashboardExecutionStatus.Failed, diag.Message, diagnostic: diag);
            if (!state.Enabled) return new DashboardExecutionResult(DashboardExecutionStatus.Unavailable, state.DisabledReason);

            var ctx = new EditorToolActionContext(owner, entry.ModuleId, entry.Id);
            if (!registry.TryExecute(entry, ctx, out var res, out diag)) return new DashboardExecutionResult(DashboardExecutionStatus.Failed, diag.Message, diagnostic: diag);
            return new DashboardExecutionResult(res.Status == EditorToolActionStatus.Succeeded ? DashboardExecutionStatus.Succeeded : res.Status == EditorToolActionStatus.Cancelled ? DashboardExecutionStatus.Cancelled : DashboardExecutionStatus.Failed, res.Message);
        }

        private static DashboardExecutionResult CheckAvailability(DashboardEntry entry, bool isPlaying) =>
            entry.Availability == DashboardEntryAvailability.EditMode && isPlaying ? new DashboardExecutionResult(DashboardExecutionStatus.Unavailable, "该工具仅在编辑模式可用。") :
            entry.Availability == DashboardEntryAvailability.PlayMode && !isPlaying ? new DashboardExecutionResult(DashboardExecutionStatus.Unavailable, "该工具仅在运行模式可用。") : null;

        internal static bool InterpretConfirmationDialogResult(bool continueSelected) => continueSelected;

        private sealed class UnityDashboardExecutionHost : IDashboardExecutionHost
        {
            internal static readonly UnityDashboardExecutionHost Instance = new();
            public bool IsPlaying => EditorApplication.isPlaying;
            public bool Confirm(DashboardEntry entry) => InterpretConfirmationDialogResult(EditorUtility.DisplayDialog(entry.Safety == DashboardEntrySafety.Destructive ? "确认破坏性操作" : "确认项目写入", entry.Confirmation, "继续", "取消"));
            public bool ExecuteMenuItem(string menuPath) => EditorApplication.ExecuteMenuItem(menuPath);
            public void LogException(Exception exception) => UnityEngine.Debug.LogException(exception);
        }
    }
}
