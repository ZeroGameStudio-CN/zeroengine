namespace ZeroEngine.Editor
{
    internal static class DashboardText
    {
        internal const string WindowTitle = "ZGS 工作台";
        internal const string HeaderSubtitle = "从左侧工作区进入项目面板；按需查看当前面板的说明和资料。";
        internal const string Home = "首页", HomeTooltip = "在左侧工作区切换项目面板。";
        internal const string System = "系统", SystemTooltip = "查看工作台健康、已安装包、可接入模块和项目适配器。";
        internal const string RefreshTooltip = "重新扫描模块描述符和项目适配器。";
        internal const string SearchPlaceholder = "筛选工作区面板…";
        internal const string Context = "说明", ContextTooltip = "查看当前所选工具或面板的用途、状态、用法和相关资料。";
        internal const string WorkspaceNavigation = "工作区";
        internal const string LoadingCatalog = "正在载入工作台模块；窗口已可操作。";
        internal const string LoadingPanel = "正在恢复上次面板…";
        internal const string ReorderWorkspaceModulesTooltip = "拖动此处调整左侧模块分组顺序；关闭工作台后仍会保留。";
        internal const string ReorderWorkspacePanelsTooltip = "拖动此处调整当前分组内的面板顺序；关闭工作台后仍会保留。";
        internal const string ResizeWorkspaceNavigationTooltip = "拖动分隔线调整左侧工作区宽度；关闭工作台后仍会保留。";
        internal const string ExpandAllGroups = "全展", ExpandAllGroupsTooltip = "展开当前工作区的全部分组。";
        internal const string CollapseAllGroups = "全收", CollapseAllGroupsTooltip = "折叠当前工作区的全部分组。";
        internal const string ResetOrderTooltip = "恢复描述符提供的默认分组和面板顺序；折叠状态保持不变。";
        internal const string PinnedSection = "置顶面板", RecentSection = "最近使用";
        internal const string PinPanel = "置顶", UnpinPanel = "已置顶";
        internal const string PinPanelTooltip = "将此面板置顶到侧边栏顶部，方便一键直达。";
        internal const string UnpinPanelTooltip = "取消侧边栏顶部置顶。";
        internal const string EmptyPinnedHint = "点击任意面板右侧 ☆ 或顶栏「置顶」按钮，即可将高频模块固定在此。";
        internal const string ScopeAll = "全部", ScopePinned = "★ 置顶", ScopeZeroEngine = "ZE";
        internal const string CurrentState = "当前状态", Ready = "当前可用。", SafetyAndImpact = "安全与影响", DeveloperInfo = "开发信息";
        internal const string GoToDiagnostics = "前往系统诊断", GoToDiagnosticsTooltip = "打开系统页查看该问题的完整诊断。";
        internal const string PanelLoadFailed = "面板加载失败；其他工作流仍可使用。";
        internal const string Documentation = "文档", Website = "网页", Close = "关闭", Purpose = "用途", Usage = "使用方法";
        internal const string NoWorkspacePanels = "当前没有可用的工作区面板。安装带 panels 描述符和 provider 的模块后会自动显示。";
        internal const string NoWorkspaceSearchResults = "没有工作区面板符合当前搜索条件。";
        internal const string Retry = "重试加载", ConfirmAction = "确认操作", Continue = "继续", Cancel = "取消";
        internal const string SystemSubtitle = "工作台健康、已安装组件与可接入 ZeroEngine 模块。";
        internal const string Healthy = "健康 · 无诊断", HealthyDescription = "所有已发现的工作台描述符与 provider 均有效。";
        internal const string InstalledDescriptorIssue = "已安装 · 工作台配置异常";
        internal const string InstalledWithoutWorkspaceEntry = "已安装 · 基础能力（无工作台面板）";
        internal const string AvailableWithWorkspaceEntry = "可安装 · 安装后自动接入工作台";
        internal const string AvailableWithoutWorkspaceEntry = "可安装 · 基础能力（无工作台面板）";
        internal const string RetiredPackage = "已退役 · 不推荐安装", NotInstalled = "未安装";
        internal const string InstallAndConnect = "安装并接入", InstallWithoutWorkspaceEntry = "安装（无面板）";
        internal const string Install = "安装", Uninstall = "卸载";
        internal const string InstallPackageTitle = "安装 ZeroEngine 模块", UninstallPackageTitle = "卸载 ZeroEngine 模块";
        internal const string ExternalPackageActionUnavailable = "项目或外部包不由官方 ZeroEngine 目录管理。";
        internal const string ExternalPackageDescription = "项目或外部适配器提供的工作台内容。";
        internal const string ReadOnly = "只读", ReadOnlyTooltip = "只读取项目或编辑器数据，不写入项目文件。";
        internal const string ProjectWrite = "写入项目", ProjectWriteTooltip = "该动作可能修改当前项目；执行前会保留原确认流程。";
        internal const string Destructive = "破坏性操作", DestructiveTooltip = "该动作可能产生难以恢复的修改；执行前必须确认。";
        internal const string Navigation = "导航", NavigationTooltip = "仅打开或切换编辑器窗口。";
        internal const string Error = "错误", Warning = "警告";

        internal static string ModuleCount(int c) => c + " 个模块";
        internal static string ToolCount(int c) => c + " 个工具";
        internal static string PanelCount(int c) => c + " 个面板";
        internal static string IssuesRequireAttention(int c) => c + " 个问题需要处理";
        internal static string InstalledCount(int c) => c + " 个已安装";
        internal static string PackageIssues(int c) => "需要处理（" + c + "）";
        internal static string ConnectedPackages(int c) => "已接入工作台（" + c + "）";
        internal static string PackagesWithoutWorkspaceEntry(int c) => "已安装 · 基础能力（" + c + "）";
        internal static string AvailablePackages(int c) => "可添加模块（" + c + "）";
        internal static string ProjectAdapters(int c) => "项目适配器（" + c + "）";
        internal static string ContributedTools(int c) => "提供工具：" + c;
        internal static string InstalledWorkspaceContent(int tools, int panels, int refs)
        {
            string s = tools > 0 ? tools + " 个工具" : string.Empty;
            if (panels > 0) s += (s.Length == 0 ? "" : " · ") + panels + " 个面板";
            if (refs > 0) s += (s.Length == 0 ? "" : " · ") + refs + " 份资料";
            return s.Length == 0 ? "已安装 · 已接入工作台" : "已安装 · " + s;
        }
        internal static string PackageVersion(string v) => string.IsNullOrWhiteSpace(v) ? "版本未知" : "v" + v;
        internal static string PackageOperationRunning(string l) => "正在" + l + "；Unity 正在解析 Packages，请等待完成。";
        internal static string InstallPackageOperation(string n) => "安装“" + n + "”";
        internal static string UninstallPackageOperation(string n) => "卸载“" + n + "”";
        internal static string PackageOperationSucceeded(string l) => l + "完成，正在刷新工作台目录。";
        internal static string PackageOperationFailed(string l, string r) => l + "失败：" + (string.IsNullOrWhiteSpace(r) ? "Unity Package Manager 未返回详细原因。" : r);
        internal static string ConfirmInstallPackage(string n, int count, bool auto) =>
            $"将以当前工作台相同的完整 Git pin 安装“{n}”及 {count} 个 ZeroEngine 依赖。\n\n" +
            (auto ? "该模块的有效工作台描述符会在安装后自动发现。" : "该模块是基础或运行时能力，安装后不会新增虚假的工作台面板。") +
            "\n\n此操作会修改 Packages/manifest.json 与 packages-lock.json。";
        internal static string ConfirmUninstallPackage(string n) =>
            $"将从当前项目的直接 UPM 依赖中移除“{n}”。\n\nUnity 会重新解析 Packages；若项目代码仍依赖它，后续编译会提示需要处理的引用。";
        internal static string WorkspaceGroupTooltip(string desc, bool searchActive)
        {
            string a = searchActive ? "搜索期间匹配分组会临时展开；清空搜索后恢复原折叠状态。" : "点击展开或折叠此分组；关闭工作台后仍会保留。";
            return string.IsNullOrWhiteSpace(desc) ? a : desc + "\n" + a;
        }
        internal static string EditModeOnly(string n) => n + " 仅在编辑模式可用。";
        internal static string PlayModeOnly(string n) => n + " 仅在运行模式可用。";
        internal static string DocumentationMissing(string p) => "文档路径不存在：" + p;
    }
}
