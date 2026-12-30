using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Editor.Dashboard
{
    internal sealed class DashboardKnownPackage
    {
        internal DashboardKnownPackage(string name, string displayName, string description, bool automaticallyConnects, bool recommended, params string[] dependencies)
        {
            Name = name ?? string.Empty; DisplayName = displayName ?? Name; Description = description ?? string.Empty;
            AutomaticallyConnects = automaticallyConnects; Recommended = recommended; Dependencies = dependencies ?? Array.Empty<string>();
        }
        internal string Name { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal bool AutomaticallyConnects { get; }
        internal bool Recommended { get; }
        internal IReadOnlyList<string> Dependencies { get; }
    }

    internal sealed class DashboardPackageInstallPlan
    {
        internal DashboardPackageInstallPlan(string targetName, IReadOnlyList<string> packageUrls) { TargetName = targetName ?? string.Empty; PackageUrls = packageUrls ?? Array.Empty<string>(); }
        internal string TargetName { get; }
        internal IReadOnlyList<string> PackageUrls { get; }
    }

    internal static class DashboardPackageCatalog
    {
        private const string DashboardPkg = "com.zerogamestudio.zeroengine.authoring", UiPkg = "com.zerogamestudio.zeroengine.editor-ui", CorePkg = "com.zerogamestudio.zeroengine.core", PersistPkg = "com.zerogamestudio.zeroengine.persistence", GitPathMarker = "?path=";

        private static readonly DashboardKnownPackage[] KnownPackageArray =
        {
            new("com.zerogamestudio.analytics", "分析与线上服务", "玩家反馈、崩溃追踪、排行榜与玩家路由服务。", true, true, UiPkg),
            new("com.zerogamestudio.zeroengine.ai", "AI 决策", "FSM 工作台、行为树、GOAP 与 Utility AI 决策能力。", true, true, CorePkg, UiPkg),
            new("com.zerogamestudio.zeroengine.audio", "音频", "音频事件、音效池、音乐与混音支持。", false, true, CorePkg, PersistPkg),
            new(DashboardPkg, "创作与工程工具", "工作台、常用收藏、资源预算、数据工具箱、共享 Inspector、预览门控与资产目录。", true, true, UiPkg),
            new("com.zerogamestudio.zeroengine.character", "角色成长", "装备、天赋、队伍与职业成长能力。", false, true, CorePkg, "com.zerogamestudio.zeroengine.data", PersistPkg, "com.zerogamestudio.zeroengine.progression", "com.zerogamestudio.zeroengine.rules"),
            new("com.zerogamestudio.zeroengine.combat", "战斗与回合 RPG", "伤害、目标选择、2D 预制体检查与 ATB/回合战斗系统。", true, true, CorePkg, "com.zerogamestudio.zeroengine.data", UiPkg),
            new("com.zerogamestudio.zeroengine.config-pipeline", "配置管线", "Schema 优先的配置校验、生成与加载。", true, true, UiPkg),
            new("com.zerogamestudio.zeroengine.console", "开发者控制台", "核心命令解析、uGUI 控制台与 Quantum 适配。", false, true),
            new(CorePkg, "核心基础", "对象池、事件、日志与通用基础设施。", false, true),
            new("com.zerogamestudio.zeroengine.data", "数据与属性", "属性、修正器、约束与 Buff 数据能力。", false, true, "com.zerogamestudio.zeroengine.rules"),
            new("com.zerogamestudio.zeroengine.display", "展示与口型", "显示策略、桌面壁纸、动态描述与对话头像口型。", true, true, CorePkg, UiPkg),
            new(UiPkg, "编辑器界面基础", "ZeroEngine 编辑器工具的统一视觉与交互契约。", false, true),
            new("com.zerogamestudio.zeroengine.feedback", "玩家反馈", "队列化玩家反馈表单与状态展示。", true, true, "com.zerogamestudio.analytics", UiPkg, "com.zerogamestudio.zeroengine.ui"),
            new("com.zerogamestudio.zeroengine.game-modes", "独立玩法模式", "自动战斗、地牢探索、异步 PvP 与 DLC 权益基础。", false, true),
            new("com.zerogamestudio.zeroengine.gameplay", "通用玩法", "交互、教程与命令模式等通用玩法能力。", false, true, CorePkg, PersistPkg),
            new("com.zerogamestudio.zeroengine.input", "输入", "设备检测、按键重绑与输入上下文。", false, true, CorePkg),
            new("com.zerogamestudio.zeroengine.interaction", "交互与小玩法", "交互协议、活动周期、事件总线、QTE 与钓鱼核心。", false, true),
            new("com.zerogamestudio.zeroengine.localization", "本地化", "多语言文本与字体切换支持。", false, true, CorePkg),
            new("com.zerogamestudio.zeroengine.modsystem", "模组与创意工坊", "项目无关的 Mod、Steam Workshop 与导入编排。", false, true),
            new("com.zerogamestudio.zeroengine.multiplayer", "多人联机", "SDK 无关会话、复制、恢复与传输适配层。", false, true, UiPkg),
            new("com.zerogamestudio.zeroengine.narrative", "剧情与任务", "对话、任务、目标、奖励与成就内容系统。", false, true, CorePkg, "com.zerogamestudio.zeroengine.data", "com.zerogamestudio.zeroengine.gameplay", PersistPkg, "com.zerogamestudio.zeroengine.progression"),
            new(PersistPkg, "存档与持久化", "多存档、截图、设置与保存接口。", false, true, CorePkg),
            new("com.zerogamestudio.zeroengine.progression", "成长与经济", "经济物品、成就、社交与搜打撤核心能力。", false, true, CorePkg, PersistPkg),
            new("com.zerogamestudio.zeroengine.project-tools", "项目治理与功能导航", "开发内容治理、项目功能目录（Project Atlas）与试玩编排。", true, true, UiPkg),
            new("com.zerogamestudio.zeroengine.render", "渲染与手感反馈", "2D/3D 渲染基础、GameFeel 手感、触觉反馈与飘字。", false, true),
            new("com.zerogamestudio.zeroengine.rules", "规则与模拟", "公式引擎与工作台、TCE 规则图、可信时钟、节日与导演编排。", true, true, UiPkg),
            new("com.zerogamestudio.zeroengine.settings", "玩家设置", "事务化、版本化的游戏设置。", false, true, "com.zerogamestudio.zeroengine.audio", CorePkg, "com.zerogamestudio.zeroengine.display", "com.zerogamestudio.zeroengine.input", "com.zerogamestudio.zeroengine.localization", PersistPkg, "com.zerogamestudio.zeroengine.ui"),
            new("com.zerogamestudio.zeroengine.spatial", "二维空间与基地装饰", "二维寻路、战争迷雾与基地个人装饰。", true, true, UiPkg),
            new("com.zerogamestudio.zeroengine.tce.presentation", "TCE 表现与过场", "残影、灵魂、视觉快照与过场演出。", false, true, "com.zerogamestudio.zeroengine.rules"),
            new("com.zerogamestudio.zeroengine.ui", "用户界面", "界面层级、栈、遮罩与 MVVM 基础。", true, true, CorePkg, UiPkg),
            new("com.zerogamestudio.zeroengine.world", "世界环境", "天气、昼夜、日历与小地图能力。", false, true, CorePkg, PersistPkg),
            new("com.zerogamestudio.zeroengine", "旧版 ZeroEngine 合集", "历史聚合包，已由按需模块包替代。", true, false, "com.zerogamestudio.zeroengine.ai", "com.zerogamestudio.zeroengine.audio", "com.zerogamestudio.zeroengine.character", "com.zerogamestudio.zeroengine.combat", CorePkg, "com.zerogamestudio.zeroengine.data", UiPkg, "com.zerogamestudio.zeroengine.gameplay", "com.zerogamestudio.zeroengine.modsystem", "com.zerogamestudio.zeroengine.narrative", PersistPkg, "com.zerogamestudio.zeroengine.progression", "com.zerogamestudio.zeroengine.ui", "com.zerogamestudio.zeroengine.world")
        };

        private static readonly Dictionary<string, DashboardKnownPackage> KnownByName = KnownPackageArray.ToDictionary(p => p.Name, StringComparer.Ordinal);
        internal static IReadOnlyList<DashboardKnownPackage> KnownPackages => KnownPackageArray;
        internal static bool TryGet(string packageName, out DashboardKnownPackage package) => KnownByName.TryGetValue(packageName ?? string.Empty, out package);

        internal static bool TryCreateInstallPlan(string dashboardPackageId, string targetPackageName, IEnumerable<DashboardInstalledPackage> installedPackages, out DashboardPackageInstallPlan plan, out string reason)
        {
            plan = null; reason = string.Empty;
            if (!TryGet(targetPackageName, out var target)) { reason = "该包不在官方 ZeroEngine 目录中。"; return false; }
            if (!target.Recommended) { reason = "该历史聚合包已退役，请按需安装当前模块包。"; return false; }
            if (!TryParseGitAnchor(dashboardPackageId, out string repo, out string commit)) { reason = "当前工作台不是可验证的 ZeroEngine Git pin，不能安全生成安装计划。"; return false; }

            var installed = (installedPackages ?? Array.Empty<DashboardInstalledPackage>()).ToArray();
            if (installed.Any(p => p.IsDirectDependency && TryGet(p.Name, out _) && !string.IsNullOrWhiteSpace(p.PackageId) && !MatchesGitAnchor(p.PackageId, repo, commit)))
            { reason = "当前项目的 ZeroEngine 包没有统一到工作台使用的 Git 提交，请先统一 pin。"; return false; }

            var ordered = new List<string>();
            CollectClosure(target.Name, new HashSet<string>(StringComparer.Ordinal), ordered);
            var byName = installed.ToDictionary(p => p.Name, StringComparer.Ordinal);
            string[] urls = ordered.Where(n => !byName.TryGetValue(n, out var p) || !p.IsDirectDependency || !MatchesGitAnchor(p.PackageId, repo, commit))
                .Select(n => $"{repo}{GitPathMarker}{n}#{commit}").ToArray();
            if (urls.Length == 0) { reason = "该包及其 ZeroEngine 依赖已经以当前 Git pin 直接安装。"; return false; }
            plan = new(target.Name, urls);
            return true;
        }

        internal static bool CanRemove(DashboardInstalledPackage package, IEnumerable<DashboardInstalledPackage> installedPackages, out string reason)
        {
            reason = string.Empty;
            if (package == null) { reason = "未找到当前包。"; return false; }
            if (package.Name == DashboardPkg || package.Name == UiPkg) { reason = "工作台基础依赖不能在工作台自身中卸载。"; return false; }
            if (!package.IsDirectDependency) { reason = "该包由其他依赖间接引入，不能单独卸载。"; return false; }

            string[] deps = (installedPackages ?? Array.Empty<DashboardInstalledPackage>())
                .Where(c => c != null && c.Name != package.Name && c.Dependencies.Contains(package.Name, StringComparer.Ordinal))
                .Select(c => c.DisplayName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            if (deps.Length == 0) return true;
            reason = "仍被以下已安装包依赖：" + string.Join("、", deps) + "。";
            return false;
        }

        internal static bool TryParseGitAnchor(string packageId, out string repo, out string commit)
        {
            repo = commit = string.Empty;
            if (string.IsNullOrWhiteSpace(packageId)) return false;
            int pi = packageId.IndexOf(GitPathMarker, StringComparison.Ordinal), hi = packageId.LastIndexOf('#');
            if (pi <= 0 || hi <= pi + GitPathMarker.Length || hi >= packageId.Length - 1) return false;
            repo = packageId[..pi]; commit = packageId[(hi + 1)..];
            return repo.EndsWith("/zeroengine.git", StringComparison.OrdinalIgnoreCase) && commit.All(Uri.IsHexDigit);
        }

        private static bool MatchesGitAnchor(string id, string repo, string commit) =>
            TryParseGitAnchor(id, out string r, out string c) && string.Equals(r, repo, StringComparison.OrdinalIgnoreCase) && string.Equals(c, commit, StringComparison.OrdinalIgnoreCase);

        private static void CollectClosure(string name, ISet<string> visited, ICollection<string> ordered)
        {
            if (!visited.Add(name)) return;
            if (!TryGet(name, out var pkg)) throw new InvalidOperationException("官方包目录缺少依赖项：" + name);
            ordered.Add(pkg.Name);
            foreach (string dep in pkg.Dependencies) CollectClosure(dep, visited, ordered);
        }
    }
}
