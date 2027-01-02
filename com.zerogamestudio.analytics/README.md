# ZeroEngine Analytics & Services

Consolidated online telemetry and player services suite: Analytics, Leaderboards, and Player Routing.

---

<!-- Consolidated module: com.zerogamestudio.analytics -->

# ZGS Analytics SDK

ZeroGameStudio 游戏分析 SDK，支持自建 ClickHouse 数据平台。

**版本**: 4.3.0
**Unity**: 6000.6+

4.3.0 在 `ExceptionReporter` 与 `CoroutineRunner` 内置跨项目通用异常捕获能力：默认自动订阅 `TaskScheduler.UnobservedTaskException`（CLR 终结器线程安全有界队列，每帧零分配 `Volatile.Read` 快速路径在主线程自动排空，跳过纯取消异常并保留非取消外层超时异常与深层嵌套 fail-open），并新增 `ExceptionReporter.ReportResourceLoadFailure(...)`（按规范资源键去重折叠链式加载失败、拒绝本机路径/查询串/`..` 且避免短用户名误伤、产出对齐 Zero OS `_FRAME` 的稳定自有帧并遵守 `X-ZGS-Exception-Policy` 静默策略）。

4.1.0 新增跨项目共享托管异常采集与服务端驱动旧版静默机制：`AnalyticsBootstrap.ConfigureCodeRevision` 与 `EnableExceptionReporting`、`ExceptionReporter`（统一堆栈脱敏/深层自有帧保留/指纹去重/复发升级/Worker 线程有界落盘及保留原始 `app_version`+`code_revision` 的跨版本重放）、`ExceptionPolicyStore` 与 `POST /events/v2/batch` 能力协商头 `X-ZGS-Exception-Policy-Capabilities: 1` / `X-ZGS-Client-Revision` 及响应策略头 `X-ZGS-Exception-Policy`（支持精准退役构建短 TTL 软静默、显式 `allow` 回滚恢复与逐项 `422 obsolete_exception_build` 终态清理），并统一 `ZGSServerProvider.LogError` 的规范 `app_exception` 字段。

4.0.1 加固反馈上传与持久队列可靠性：修复 Windows 256 KiB 日志压缩更新顺序、epoch 写入保护、断尾换行修复与空身份校验；截图重编码改为内存字节并返回后恢复 `RenderTexture.active`；收严 V2 预签票据与回执宽限期有界计时、对齐 legacy fallback 回执校验、规范化队列路径冲突检查并线程安全地自动桥接 `UploadSucceeded` / `UploadFailed` 公开回调。

3.5.1 修复 `bug_report` 在空冻结身份快照下被实时 `IdentityManager` 回填的边界问题、新增 `AnalyticsBootstrap.ConfigureStoreChannel` 统一 Events v2 与反馈上下文的渠道解析（避免 Editor/Steam 分流），并收紧 `UploadManifest.json` 64 KiB 裁剪保护为精确规范路径以杜绝嵌套同名文件绕过上限。

3.5.0 新增标准反馈上下文快照 `Diagnostics/FeedbackContext.json`（`schema_version=1`，`<=16 KiB`，提交瞬间冻结应用/平台/渠道/设备/会话与脱敏多平台身份，不含昵称等 PII，未初始化 Analytics 时不主动创建用户标识），并支持游戏适配层通过 `FeedbackSubmissionService.ContextSupplementProvider` 或 `FeedbackSubmissionRequest.ContextSupplement` 提供平台与构建补充信号（SDK 保持平台中立）。同时对齐 `UploadManifest.json` 64 KiB 预算并保护保留文件名，新增 `DeviceInfo.DeviceIdCollectionPolicy`（`Disabled` 不静默回退硬件哈希）、`IdentityManager.RemoveIdentity` / `SnapshotIdentities`（日志脱敏）、`SessionManager.StopSession` 幂等解绑，以及 `bug_report` 保留字段防覆盖保护。

事件和诊断各用独立的写线程。队列空闲时仍保留目录独占锁，只有写线程真正结束才释放等待对象和目录锁。写线程已退出时拒绝新写入，调用方可以保留事件待重试。

Events v2 批量上报将 HTTP 2xx 中的 HTML 页面或明确的挑战标记视为拦截。启用双线且预算足够时，原批次最多换线一次，保留原事件编号与请求体。收到有效的 `Retry-After` 等待指示时先退避。只有通过逐项校验的业务回执才能确认对应事件。鉴权失败、限流和来源不明的 502/503 不会因本规则换线。

3.0.0 全面升级为规范 Events v2 客户端架构：彻底移除基于 `PlayerPrefs` 的 `OfflineQueue`，改用可插拔 `IAnalyticsEventStore`（默认单写者分段 CRC32 持久化 `FileEventQueueStore` + 显式有损 `MemoryOnlyEventStore`）与 `BatchEventTransport`（gzip 批量发送至 `POST /events/v2/batch`、`X-Analytics-Secret` Header 鉴权、稀疏逐项 ACK、HTML 安全 `401/403` 暂停与 `413` 拆分、遵循 `Retry-After` 下限的 Full Jitter 退避、批量永久隔离与主线程静态设备快照）。保留 `AnalyticsRouteAdapter` 双线路由。

2.7.0 接入 `com.zerogamestudio.zeroengine.player-routing@0.1.0`，支持在 `ZGSAnalyticsConfig` 中配置可选双线入口（`zgsDirectOrigin` / `zgsEdgeOrigin`），保持逻辑 `zgsServerUrl` 与 COS v2 预签名上传地址不变，在事件上报、反馈/v2 预签提交与回执查询路径提供地区初选、60 秒单调冷却与有界单次切线。

2.6.0 新增可选的事件字段声明、对局上下文、启动节点与帧耗时统计。由项目显式调用，升级后原有事件照常上报。

2.0.1 的 Editor 面板使用 `com.zerogamestudio.zeroengine.editor-ui@1.3.0`。通过 Git URL 安装时，消费工程必须把 Analytics 与 editor-ui 直接 pin 到同一 ZeroEngine commit；Git UPM 依赖不会自动解析同仓 sibling package。

2.0.1 将 Dashboard 模块名称、说明和入口 tooltip 统一为简体中文，不改现有菜单路径。

2.1.2 让旧上传接口复用同一尝试分类，并在入队后保留失败冷却、尝试次数和幂等编号。
其回归仅使用隔离队列与合成传输结果，不访问本机正式反馈队列。

2.1.1 修正后台退避循环的局部变量作用域冲突，保持原重试与冷却行为。

2.1.0 增加失败可重试分类、队列校验和稳定幂等提交标识。临时网络/服务端错误自动重试，
鉴权、请求格式和附件完整性错误进入长冷却并保留队列；反馈 ZIP 先写临时文件并完成结构校验，再原子落盘。
上传请求同时发送 `Idempotency-Key`、`X-Feedback-Submission-Id` 和 `submission_id`，服务端可按提交编号去重。
F403 记录 `server_forbidden`、提交编号、HTTP 状态和请求编号，并写入脱敏的持久诊断事件。

2.0.2 增加 `FeedbackSubmissionResult.FailureCode` 和
`FeedbackSubmissionService.UploadFailed`（`FeedbackUploadFailure`）。失败事件只描述一次尝试，
传输失败仍保留持久队列，失败事件也不代替成功事件。回调异常相互隔离；后台首次尝试延后一帧，保证调用方先收到本地接受结果。

反馈失败诊断在正式 Player 中也写入日志，仅包含短码、提交编号、HTTP 状态、服务端请求编号和原因类别，
不记录请求 URL、密钥、正文、联系方式或文件路径。`F001` 为无效输入，`F002` 为未配置，
`F101` 为打包失败，`F102` 为队列保存失败，`F103` 为附件读取失败；`F201` 为连接失败，
`F202` 为超时，`F203` 为证书/TLS，`F204` 为响应处理失败，`F299` 为未分类失败。
HTTP 4xx/5xx 保留实际状态，例如 `F403`、`F413`、`F429`、`F503`。
完整码表、F203 排查步骤和重试规则见 [玩家反馈手册：反馈报错码与排查](../com.zerogamestudio.zeroengine.feedback/README.md#反馈报错码与排查)；安装 Feedback 包后也可从 Dashboard「玩家反馈」的文档入口打开。
正式版也记录本地入队和 HTTP 确认节点，用提交编号区分“仍未送达”和“服务器收到但界面未提示”。

上传失败日志和原有 `feedback_upload_failure` 事件额外记录 `diagnostic_schema`、`observed_utc`、
`transport_result`、`curl_error`、`unity_version`、`app_version`、`platform`、`os_version`。
Windows 的 `os_version` 是系统 API 报告的数字版本，可能受兼容模式影响；其他平台不采集此字段的实际版本。
`curl_error=0` 表示传输错误文本中没有可提取的有效编号，并不表示没有底层错误。
证书错误的 `reason` 按客户端返回文本细分为有效期、域名不匹配、信任校验、握手或通用 TLS 提示，
这些提示不等于已核实根因。完整错误文本、URL、证书内容和本机路径均不写入该日志或事件。
这些新增字段仅在升级后的客户端产生；旧包历史现场无法补采，Unity 仅返回通用 TLS 错误时仍需进一步调查。

## 特性

- **零代码初始化** - `[RuntimeInitializeOnLoadMethod]` 自动启动
- **离线队列** - 断网自动缓存，联网后重传
- **可靠事件信封** - 支持顶层 `event_id`、逻辑发生时间和返回前持久化
- **多 Provider** - 可同时向多个后端发送
- **崩溃/Bug 报告** - 自动采集上下文 + 附件上传
- **Timeline 日志** - 本地流水账，支持存档/还原
- **多平台身份** - Steam/Epic/自定义平台绑定

## 安装

在 `Packages/manifest.json` 中添加：

```json
{
  "dependencies": {
    "com.zerogamestudio.analytics": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.analytics#<tested-commit>"
  }
}
```

生产项目使用测试过的 commit，不要依赖浮动分支。

## 配置

1. 菜单 `Create > ZeroEngine > Services > Analytics > Analytics Config`
2. 放到 `Assets/Resources/ZGSAnalyticsConfig.asset`
3. 填写配置：
   - `App ID` - 游戏标识 (如 POB, LLS)
   - `ZGS Server URL` - FastAPI 服务器地址
   - `ZGS Secret` - **仅遗留兼容**（新项目请勿在资产中填写任何密钥；正式包事件凭据统一由构建机 `~/.config/zerogamestudio/<appId>/analytics-v2.key` 经 `Build-purpose gating` 自动注入）
   - `Store Channel` - 可选分发渠道（`steam`/`epic`/`appstore`/`googleplay`/`taptap`/`nintendo`/`psn`/`xbox`/`direct`/`editor`/`other`，留空自动推导）
   - `Batch Flush Interval Seconds` - 批量上报刷新周期（默认 10 秒）
   - `Use Memory Only Event Store` - 显式有损内存存储开关（仅用于禁止本地缓存写入的主机受限环境，进程退出将丢失未发事件）
   - `ZGS Upload Secret` - 独立反馈上传凭据。升级前为使用反馈的项目单独配置，留空将禁用附件上传。
   - `Debug Mode` - 编辑器日志开关

运行期静态策略（通过 `AnalyticsConfig` 代码配置，非资产字段）：
- `AnalyticsConfig.CellularBackgroundUploadMaxBytes` / `AllowLargeBackgroundUploadsOnCellular` - 蜂窝网络下静默后台大附件补传上限（默认 `5 MiB`，仅推迟后台补传；显式提交与手动 `RetrySubmission` 立即尝试一次，切回 Wi-Fi 后自动续传）。

### 事件启动与队列隔离

普通编辑器默认只允许本地调试。玩家包继续使用项目提供的 v2 事件凭据。需要在编辑器联调、给非开发构建指定测试分区或由构建系统提供凭据时，可在 `BeforeSplashScreen` 调用一次 `AnalyticsBootstrap.ConfigureEventDelivery(credential, development: true)`。传入空值即关闭远端事件。不要在源码中存储凭据。原有自动化隔离和全局关闭优先。

编辑器和开发包在 `zgs_analytics` 下分别使用 `editor`、`development` 子目录。正式包沿用原事件和诊断目录。旧文件中标记为编辑器的记录原样保留，正式包跳过这些记录。SDK 不读取、改写或删除 v1 的 PlayerPrefs 离线队列，也不会把旧记录换编号重发。

事件与反馈独立。事件配置缺失或队列目录被占用时，仍初始化崩溃日志和已配置的反馈上传。连续两次收到明确的 `401 unauthorized` 且没有有效等待指示时，当前发送器保留队列并暂停到下次初始化。普通 403、拦截页、网络故障和服务端等待指示继续走原有重试策略。

## 自动采集

SDK 自动收集以下数据（无需写代码）：

| 数据 | 说明 |
|------|------|
| `session_start` | 每次启动，含完整设备信息 |
| `session_end` | 退出时，含会话时长 |
| 设备信息 | CPU/GPU/内存/分辨率/系统 |
| 崩溃日志 | 自动捕获 Unity 异常 |

## API 使用

### 项目诊断自动上报

`AnalyticsService.TryReportDiagnostic` 是各项目复用的诊断入口。项目负责发现异常并生成
允许上传的 JSON 现场；SDK 不扫描日志、存档、目录或游戏对象。必须在 Unity 主线程调用。

```csharp
var incidentId = System.Guid.NewGuid().ToString("N");
var result = AnalyticsService.TryReportDiagnostic(new DiagnosticReport
{
    IncidentId = incidentId,
    Kind = "asset-load",
    Fingerprint = "asset-load.failed",
    Revision = 0,
    SnapshotJson = "{\"schema\":1,\"state\":\"load-failed\"}",
    Context = new Dictionary<string, object> { ["content_key"] = "enemy-example" }
});
```

- `AcceptedLocally` 只表示持久入队，不能显示为服务端收到。调用方检查 `Failure`；失败不能
  当作成功。项目应保留本地现场作为反馈补证，不能在每帧重复生成故障。
- 事件名称固定为 `diagnostic_incident`，事件编号为 `diag.<IncidentId>.<Revision>`。
  资源核对等后续结果用同一个 `IncidentId`、递增 `Revision`，不要覆盖原事件或复用编号发送不同内容。
- 摘要、`snapshot_data`、UTF-8 字节数和 SHA-256 同处一个事件信封，断网重启后补传原信封。
  `snapshot_encoding=gzip-base64`；`TryDecodeSnapshot` 有界解压并核对 SHA-256。Analytics 按项目、
  版本、事件名和会话查询，使用结果中的 `diagnostic_id` 关联各阶段。搜索框只匹配事件名。
- JSON 现场最大 128 KiB，Context 最多 32 个标量字段，字符串值最大 1024 UTF-8 字节。
  Context 的键值合计最多 512 UTF-8 字节且不能有控制字符。压缩现场最多 7 KiB，确保普通
  Analytics 16,000 字符的详情响应可容纳诊断。超限明确拒绝；由项目缩减现场并说明省略内容，
  SDK 不静默截断 JSON。
- 诊断事件沿用匿名 user/session 关联，不附加平台账号 identity 列表；整个事件信封最大
  15,000 UTF-8 字节。Provider 在持久化前拒绝超限信封，避免后台详情静默截断。
- 每个会话最多接受 16 个诊断事件。相同编号、相同内容在会话内去重；修改内容返回
  `IdentityConflict`。诊断队列按项目独立保存，最多 32 个待发送事件，不被普通事件队首失败阻塞。
- 已配置的运行时每 5 秒检查发送队列，网络失败保留事件并指数退避，最长 5 分钟。
  只有 `QueueRejected` 适合用原输入重试；无效输入、超限、编号冲突须修正或保存本地现场，
  `RateLimited` 是本会话预算耗尽，不能靠循环重试恢复。
- HTTP 400/409/413/415/422 表示单条事件永久拒收，隔离后继续发送后续事件；网络、鉴权、
  路由、限流和服务端失败仍保留待发送记录。隔离区为原队列键的 `.rejected.v1`，最多保留
  最近 8 条、合计 128 KiB；单条正文超过 64 KiB，或转义后超过隔离区上限时，只保留 SHA-256、HTTP 状态和省略标记。
  正常成功收到才清除待发送记录；离线、队列满、未配置及未触发诊断均不能解释为没有故障。
- 通用字段仅描述观测事实。文件差异、加载失败、引用释放和业务恢复分别记录，不能从一个释放
  事件自动推断根因。不要自动上传个人信息、完整路径、密钥、存档或未经筛选的日志。

包内 `DiagnosticReporterTests` 使用独立队列；连接拒绝后重载队列，再用本地 HTTP 接收端核对
补传字节和清队结果，不修改系统网络或正式反馈队列。

调查时用已授权 Analytics 事件详情查询读取 `diagnostic_incident`，筛选项目、版本和会话，
将响应保存为 JSON 后执行 `python Tools~/diagnostic_snapshot.py response.json --incident <故障编号>`。
工具不访问网络、不读取凭据；会拒绝截断、哈希不一致和解压超限的现场。

```csharp
using ZGS.Analytics;

// 记录事件
AnalyticsService.LogEvent("level_complete", new Dictionary<string, object>
{
    ["level_id"] = "boss_001",
    ["time_spent"] = 120
});

// 需要幂等重试和本地持久化的生命周期事件
bool accepted = AnalyticsService.TryLogEvent(
    "game_end",
    new Dictionary<string, object> { ["run_id"] = runId },
    new AnalyticsEventOptions(
        eventId: deterministicEventId,
        occurredAtUnixMs: occurredAtUnixMs,
        durable: true));

// 立即开始上传支持显式刷新的 Provider 队列
AnalyticsService.Flush();

// 屏幕追踪
AnalyticsService.TrackScreen("MainMenu");

// 设置用户属性
AnalyticsService.SetUserProperty("vip_level", 3);

// 设置平台身份 (Steam/Epic 等)
AnalyticsService.SetIdentity(new UserIdentity
{
    Platform = "steam",
    PlatformUserId = steamId,
    DisplayName = playerName
});
```

## Timeline 日志

用于 Bug 复现的本地流水账：

```csharp
// 记录关键操作
AnalyticsService.LogTimeline("enter_room", new Dictionary<string, object>
{
    ["room_id"] = "dungeon_01"
});

// 获取 JSON（用于 Bug 报告）
string json = AnalyticsService.GetTimelineJson();

// 存档/读档支持
var snapshot = AnalyticsService.GetTimelineSnapshot();
AnalyticsService.RestoreTimelineSnapshot(snapshot);
```

## Bug 报告

```csharp
// 简单 Bug 报告
AnalyticsService.ReportBug("玩家反馈内容");

// 推荐：ZIP 与队列记录持久化后立即返回，不等待网络。
yield return AnalyticsService.SubmitFeedback(new FeedbackSubmissionRequest
{
    UserMessage = "游戏卡住了",
    UserName = "PlayerName",
    Contact = "player@example.com",
    FilesToInclude = new[] { screenshotPath }
}, result =>
{
    // AcceptedLocally 只表示本地可靠接收，可以关闭反馈面板。
    Debug.Log(result.AcceptedLocally ? "Uploading" : result.Failure.ToString());
});

// 订阅后即自动桥接队列结果（含冷启动恢复的带 submissionId 提交）；
// 如自定义 UI 需仅提示本进程提交、对历史恢复保持静默，请按 Submit 返回的 SubmissionId 过滤（内置 FeedbackStatusCoordinator 已做此过滤）。
FeedbackSubmissionService.UploadSucceeded += completion =>
{
    Debug.Log($"Uploaded: {completion.SubmissionId}");
};
```

`ReportBugWithAttachments`、`AttachmentUploadRequest` 和原有队列 API 继续兼容，
但默认 ZIP 上传器现在同样以“本地可靠接收”为完成点，不代表 HTTP 成功。
旧 `TimelineJson` 最多保留 64 KiB，调用方仍须预先脱敏；新代码应传
`TimelineEntries`，由 SDK 统一限制为最近 80 条、64 KiB，并过滤敏感键。
`DirectoriesToInclude` 会递归读取目录，只为旧项目兼容保留；新代码应通过
`IFeedbackPackageContributor` 明确添加允许上传的文件、文本和元数据。

## 编辑器工具

菜单 `ZGS > Analytics Dashboard` 查看：
- 配置状态
- 运行时 Session/User ID
- 快捷跳转服务端 Dashboard

## 架构

```
┌─────────────────────────────────────────────────┐
│  AnalyticsService (静态入口)                     │
├─────────────────────────────────────────────────┤
│  IAnalyticsProvider                              │
│  ├── ZGSServerProvider (生产)                   │
│  └── DebugProvider (开发调试)                   │
├─────────────────────────────────────────────────┤
│  Core 模块                                       │
│  ├── SessionInfo      会话/用户管理              │
│  ├── DeviceInfo       设备信息采集               │
│  ├── FileEventQueueStore  分段持久化事件队列    │
│  ├── TimelineLogger   流水日志                   │
│  ├── CrashReporter    崩溃/Bug 报告             │
│  └── IdentityManager  多平台身份                 │
└─────────────────────────────────────────────────┘
```

## 数据流

```
Unity Client (SDK)
      ↓ POST /events
FastAPI Server (SQLite WAL 缓冲)
      ↓ 批量写入
ClickHouse (OLAP 存储)
      ↓ 物化视图
Streamlit Dashboard (可视化)
```

## 维护指南

为了确保 AI 助手能够高效维护此 SDK，更新时请遵循以下规则：

1. **版本管理**
   - 每次修改代码逻辑后，必须更新 `package.json` 中的 `version` 字段。
   - 遵循语义化版本 (SemVer) 规范 (X.Y.Z)。

2. **文档同步**
   - 修改 API 接口时，必须同步更新 `README.md` 中的 "API 使用" 章节。
   - 新增配置项时，必须更新 "配置" 章节的说明。

3. **变更记录**
   - 必须在 `README.md` 底部的 "更新日志" 中记录所有变更。
   - 格式：`- [模块] 修改内容描述`。

## 更新日志

### v4.3.1 (unreleased)
- [CrashSentinel] 新增 `CrashSentinel.HandleApplicationPause(bool)` 并由 `CrashSentinelRunner.OnApplicationPause` 自动驱动：移动端切后台时原子落盘 `isBackgrounded=true`（回前台复位），冷启动收割跳过后台划卡/系统 LMK 终止的误报 `unclean_exit`（保留真实前台崩溃与原生崩溃归因）；iOS 端新增单进程沙盒存活判定 `ClassifyIosSingleProcessLiveness` 与 `__Internal` `getpid`，零 `System.Diagnostics.Process` 调用即可正确收割真实 iOS 前台崩溃。
- [SessionManager/CoroutineRunner] `CoroutineRunner.OnApplicationPause` 联动 `SessionManager`，移动端切后台原子落盘待补发 `pending-session-end.v1.json`（回前台或正常退出时清除防重复），若在后台被系统回收则于下次冷启动 `ZGSServerProvider.Initialize` 幂等补发带 `ended_in_background=true` 与原始暂停时间戳的持久 `session_end` 事件。
- [FeedbackUploadQueue] 新增 `AnalyticsConfig.CellularBackgroundUploadMaxBytes`（默认 5 MiB）与 `AllowLargeBackgroundUploadsOnCellular`（默认 `false`）：蜂窝网络（4G/5G）下静默后台补传超限大附件时自动推迟至 Wi-Fi 而不消耗 `retryCount`（小附件、当次显式提交与手动 `RetrySubmission` 立即尝试一次）。

### v4.3.0
- [ExceptionReporting] `ExceptionReporter` 默认内置 `TaskScheduler.UnobservedTaskException` 终结器安全有界队列（最大 8 条，可通过 `ExceptionReportingOptions.EnableUnobservedTaskExceptionCapture` 关闭），并在 `CoroutineRunner.Update` 中以单次 `Volatile.Read` 零分配快速路径自动排空至主线程上报；自动过滤纯 `OperationCanceledException` / 全取消 `AggregateException`，保留包裹取消异常的非取消外层异常（如 `IOException`）并对超过 8 层的深嵌套 fail-open。
- [ExceptionReporting] 新增 `ExceptionReporter.ReportResourceLoadFailure(exceptionType, operationName, assetKey, detail, extraProperties)`，统一覆盖 Addressables / Resources / AssetBundle 等非阻断资源加载失败：按规范化 `assetKey` 折叠链式加载失败、拒绝 OS 绝对路径 / `?` / `..` 且不误伤短用户名、生成与 Zero OS `_FRAME` 兼容的 `ZGS.Analytics.ResourceLoadFailure.<token> ()` 帧并遵守会话配额与 `X-ZGS-Exception-Policy` 静默策略。

### v4.1.0
- [ExceptionReporting] 新增 `ExceptionReporter`、`ExceptionReportingOptions`、`ExceptionVersionNormalizer` 与 `ExceptionPolicyStore`，提供全项目复用的托管异常采集、路径/用户名脱敏、深层自有帧保留、规范堆栈指纹去重、会话配额（瞬态失败自动回滚配额与去重）、复发升级与按 `<appId>/<buildPurpose>` 分区隔离的 Worker 线程崩溃有界落盘重放（写端 64 KiB 预算、完整保存并重放原始 `app_version` 与 `code_revision`、严格 `appId` 归属校验与可选旧目录迁移 `EnableLegacyUnpartitionedReplay`）。
- [AnalyticsBootstrap] 新增 `ConfigureCodeRevision(string)` 与 `EnableExceptionReporting(ExceptionReportingOptions)`（默认显式 opt-in，且默认 SDK 上报严格遵守构建事件投递资格，防止 `Off`/`AdvisoryOnly`/开发包写入正式诊断目录）。
- [Events/Transport] `POST /events/v2/batch` 声明能力头 `X-ZGS-Exception-Policy-Capabilities: 1` 与运行构建头 `X-ZGS-Client-Revision` / `X-ZGS-Client-Version` / `X-ZGS-Client-Channel` / `X-ZGS-Client-Platform` / `X-ZGS-Client-Platform-Family`，仅在严格响应信封校验通过后应用 `X-ZGS-Exception-Policy`（跨 TTL 保留单调高水位 `generation`、显式 `allow` 回滚恢复与严格环境/类型 fail-closed），并将校验通过的逐条 `422 obsolete_exception_build` 视为干净终态（支持 64 层深嵌套属性免阻塞、不写 `quarantine.jsonl`、不重试）。
- [ZGSServerProvider] 统一 `LogError` 为规范 `app_exception` 结构；统一在 `app_exception` 与旧 `error` 入口补全实时 `code_revision` 并执行重放安全、保留原始渠道/平台与严格多 Provider `app_id` 归属校验的服务端静默策略；保护 `worker_thread_replay` 免受全局附加属性回调覆写原始构建身份。

### v4.0.1
- [ArtifactQueueStore] 修复 Windows 256 KiB 日志压缩在内存列表更新前执行导致触发压缩的新增/更新记录丢失的问题，并在写通追加前自动补齐断尾换行符以防止崩溃残行污染后续 CRC32 日志与墓碑记录。
- [ZipAttachmentUploader] 截图重编码改为直接返回内存 JPEG 字节（消除临时目录同名 `.jpg` 覆写与误删原文件的路径冲突），`DownscaleIfNeeded` 使用 `try/finally` 恢复原 `RenderTexture.active` 并释放临时资源。
- [ArtifactUpload] V2 回执宽限期在 `lastAttemptAt == 0`（首次尝试崩溃）时仍严格依据 `activeCommitExpiresAtUtc` 与在途 `activeCommitToken` 生效；Presign 在执行 COS PUT 前校验 `state == "presigned"` 且 `commit_token` 非空；legacy fallback 仅对 `receipt_version == 0` 启用无版本兼容，拒绝显式未知版本误确认。
- [FeedbackSubmission/Queue] `FeedbackUploadQueue.TryEnqueue` 改为校验 `(zipPath, submissionId)` 一致性，拒绝同路径不同提交编号的虚假成功；`FeedbackSubmissionService.UploadSucceeded` / `UploadFailed` 改为订阅时自动桥接队列事件，修复冷启动恢复队列后公开回调静默丢失。

### v3.5.1
- [FeedbackSubmission] 当存在冻结 `FeedbackContextSnapshot` 时无条件写入脱敏 `identities` 数组（含空数组 `[]`），防止 `ZGSServerProvider` 在提交瞬间无身份且回调期间登录后回填实时 `IdentityManager`。
- [AnalyticsBootstrap] 新增 `AnalyticsBootstrap.ConfigureStoreChannel(string storeChannel)`，使游戏启动期注入的有效分发渠道同时作用于 Events v2 与 `FeedbackContext.json`，消除 Editor 错标与 Steam PC 渠道分流。
- [ZipAttachmentUploader] 清单 64 KiB 裁剪保护改为精确匹配规范 `Feedback.txt` / `Diagnostics/FeedbackContext.json` 已包含条目，并增加紧凑序列化与最小化截断清单兜底，严格保证最终 `UploadManifest.json` UTF-8 长度 `<= 64 KiB`。

### v3.5.0
- [FeedbackContext] 新增标准反馈上下文快照 `Diagnostics/FeedbackContext.json`（`schema_version=1`，`<=16 KiB`，提交瞬间冻结应用/平台/渠道/设备/会话与脱敏多平台身份，不含昵称等 PII，未初始化 Analytics 时不主动创建 `SessionInfo`），并开放平台中立的 `FeedbackSubmissionService.ContextSupplementProvider` 与 `FeedbackSubmissionRequest.ContextSupplement`。
- [ZipAttachmentUploader] 将 `UploadManifest.json` 预留上限与服务端 64 KiB 对齐，并保护 `Feedback.txt`、`UploadManifest.json` 与 `Diagnostics/FeedbackContext.json` 保留条目名。
- [Core/Lifecycle] 新增 `DeviceInfo.DeviceIdCollectionPolicy`（`Disabled` 不回退硬件哈希）、`IdentityManager.RemoveIdentity` / `SnapshotIdentities`（线程安全且日志脱敏）、`SessionManager.StopSession` 幂等解绑与 `bug_report` 保留键保护。

### v3.4.0
- [CrashSentinel] 新增纯 C# 有界随机访问 Windows Minidump（`crash.dmp`）头/流摘要解析器与公共入口 `CrashSentinel.TryParseWindowsMinidumpSummary`：当 `error.log` 缺失或不完整时自动从 `crash.dmp` 补齐 `native_crash_code`、`native_crash_reason`、`native_crash_module`、`native_crash_module_origin`、`native_crash_module_hash`，并补充 `native_crash_summary_source`、`native_crash_parse_status`、`native_crash_access_kind`、`native_crash_module_version` 与 `native_crash_module_rva`；严格复用脱敏与重放校验，不整文件载入、不输出路径/绝对地址/寄存器。

### v3.3.0
- [构建与启动] 新增 `AnalyticsBuildPurpose`（`Off` / `AdvisoryOnly` / `Release`，默认 `Off`）、`AnalyticsBuildDelivery` 与 `ZGS.Analytics.Editor.AnalyticsBuildPurposeBuildProcessor`：每次 Player 构建自动写入 `StreamingAssets/zgs-analytics/build-purpose.txt`，仅在非 Development 的 `AdvisoryOnly` / `Release` 构建打包并校验独立凭据 `~/.config/zerogamestudio/<appId>/analytics-v2.key`；运行期由 `AnalyticsBootstrap.AutoInitialize()` 统一执行 fail-closed 门控（非 `Release` 不回退资产旧密钥），并暴露 `AnalyticsBootstrap.RuntimeBuildPurpose`、`AnalyticsBootstrap.IsEventDeliveryEnabled` 与通用隔离巡检入口 `AnalyticsBuildDelivery.CreateAdvisoryBatch`。
- [CrashSentinel] `CrashSentinel.AutoInitialize()` 新增 `AnalyticsConfig.IsConfigured` 门控，事件上报未启用（`Off` / `AdvisoryOnly` / `Development` / 显式关闭）时自动跳过共享磁盘哨兵写入与历史崩溃收割，避免非正式包污染同机正式包诊断目录。

### v3.2.0
- [启动] 新增 `AnalyticsBootstrap.ConfigureUploadDelivery(string uploadSecret, string canaryUploadSecret = null)`，支持在 `BeforeSceneLoad` 前以外置构建凭据覆写上传/金丝雀密钥而不修改 `ZGSAnalyticsConfig` 资产；显式传空或非法格式时拒绝回退至资产旧值。
- [CrashSentinel] `CrashSentinel.Tick` 增加 1 Hz 被动上下文轮询节流，稳态帧零分配跳过重复采样，同时保留 `NotifyContextChanged`、瞬态阶段过期、心跳到期与时钟回拨时的即时刷新与心跳窗口钳制。

### v3.1.0
- [启动] 统一事件配置与队列分区。反馈上传要求独立凭据，事件发送失败时保留反馈能力。
- [重试] 暂停连续被拒的凭据，保留事件等待下次启动。

### v3.0.0
- Events: 移除 `OfflineQueue`（zero `PlayerPrefs`），新增 `IAnalyticsEventStore`、`FileEventQueueStore`（单写者 CRC32 分段存储、`seq_hwm.txt`、CRC `acked.log`、`.store.lock` 目录独占、原子淘汰与批量隔离）及显式有损 `MemoryOnlyEventStore`。
- Transport: 新增 `BatchEventTransport` 与 `AnalyticsJsonWriter`，批量 gzip 上报 `POST /events/v2/batch`、`X-Analytics-Secret` Header 鉴权、严格 RFC 8259 响应身份校验、稀疏逐项 ACK、HTML 安全 401/403 暂停与 413 拆分、遵循 `Retry-After` 下限的 Full Jitter 退避。
- Core/Lifecycle: `DeviceInfo` 新增 `PlatformFamily`、`DefaultStoreChannel`、可插拔 `DeviceIdProvider` 及主线程静态设备快照；`CoroutineRunner` 强化主线程边界并将 `OnApplicationPause` 落盘预算收紧至 250ms；`ZGSServerProvider.Dispose()` 先取消在途发送再释放存储。

### v2.2.1
- OfflineQueue: 单条永久拒收持久隔离，不阻塞后续事件；网络、鉴权、限流与服务端失败保持补传。
- Diagnostics: 明确调用方重试边界，增加真实 HTTP 拒收后继续发送及隔离重载回归。

### v1.6.2
- FeedbackUploadQueue: 新增可靠 `TryEnqueue`、队列成功事件和退避期间新反馈快速唤醒
- FeedbackUploadQueue: 成功项先持久化移除再删除 ZIP，事件订阅异常不会中断队列

### v1.6.1
- API: 新增 `AnalyticsService.Flush()` 与可选的 `IAnalyticsFlushProvider`，允许按需启动队列上传

### v1.6.0
- Event envelope: 新增顶层 `event_id`、逻辑发生时间和不可覆盖的 session 内事件序号
- OfflineQueue: durable 事件在返回前落盘，满队列优先淘汰 buffered 事件并显式报告失败
- API: 新增返回 enqueue 结果的 `TryLogEvent`，保留原有 `LogEvent` 与 `IAnalyticsProvider` 源码兼容；自定义上传 Provider 可实现 `IAnalyticsEnqueueProvider`

### v1.2.0
- OfflineQueue: 添加防抖批量保存 (5秒间隔)
- AnalyticsLog: 支持 DEVELOPMENT_BUILD 条件编译
- JSON: 增强 Unicode 控制字符转义
- Docs: 添加 AI 维护指南及安装说明更新

### v1.1.0
- 移除硬编码敏感信息
- 更新 package 描述

### v1.0.0
- 初始版本

## ZeroEngine Dashboard

安装可选的 `com.zerogamestudio.zeroengine.dashboard` 后，工作台会从本包 schema v2 描述符发现数据分析入口，并通过本包 typed provider 打开窗口；本包不依赖 Dashboard。入口位于 `ZGS > 工作台 > 检查与调试`。
## Confirmed feedback delivery (2.3.1)

Existing receivers remain supported by default: their successful JSON response
must contain `status: ok` and an absolute HTTP(S) ZIP download URL. HTTP success
or an intermediary HTML page alone is not enough. This mode retries with the
existing submission identity and does not call the new receipt endpoint.

Set `AnalyticsConfig.RequireFeedbackReceipt = true` only after the receiver
supports the version-1 receipt protocol. In that mode success must echo the submission ID, original ZIP
SHA-256, resolved project and canonical receipt ID. HTTP success alone is not
delivery evidence. A retry first queries `GET /upload/receipt` using the upload
secret and identity/content headers; a missing or unavailable receipt is unknown,
not proof of rejection. Both receiver edges must support this protocol before a
game upgrades. Legacy unnamed upload calls keep their existing response contract.

`FeedbackSubmissionService.GetRecentSubmissions()` exposes immutable delivery
snapshots separately from `UploadFailed`, which remains an individual-attempt
diagnostic event. `StatusChanged` reports lifecycle transitions. A confirmed
receipt never regresses to failure because local queue acknowledgement or file
cleanup failed. The queue retries local cleanup without uploading the ZIP again.

`RetrySubmission(id)` addresses the existing identity. A full queue rejects the new
item without evicting older feedback (`F104`). Unreadable primary and backup queue
records are retained instead of overwritten. Seven-day expiry stops automatic
delivery attempts and retains a minimal unconfirmed result. Recent result records
retain no contact, message, ZIP path or username. Notification flags are persisted
when storage is available; a storage failure/crash can repeat a success notice,
but must not create another business submission or report delivery failure.

Lifecycle diagnostics use `feedback_submission_state` with an observation time and
submission ID. Previous attempt errors remain in `feedback_upload_failure`; they
are not final submission-failure counts. This is independent of server receipt,
notification and internal handoff state.


## Consolidation dependency correction

The 2.3.2 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.

## Additional event properties

Games can call `AnalyticsBootstrap.ConfigureEventProperties` during Unity's
`AfterAssembliesLoaded` callback. The provider receives the existing event name,
including SDK-managed session events, and may return additional properties.
Return null for events that need no extra context. The SDK applies the properties
before queueing, preserves existing event fields, and continues logging when
optional context is unavailable.

## Opt-in typed observations

Declare an `AnalyticsEventSchema` once for a project event. The constructor takes
the event key, integer schema version, whether a run is required and up to 32
required scalar fields. Use `AnalyticsField.Category` with stable category codes,
`Number` with an explicit unit, `Flag`, or `AttemptId` with an opaque random key.
Do not put player names, account ids or unreviewed strings in these fields.

Validate with `TryPrepare` offline. Supply an `AnalyticsRunContext` only for in-run
events. After consent, use `TryLog` with the original event id and occurrence time,
including on retries. Invalid input is rejected before calling providers. No
automatic events are added. The project owns the event definition and game
outcomes. Register approved metric definitions separately in the data service.
Changing interpretation or units requires a new version.

## Opt-in gameplay observations

These helpers do not subscribe to game callbacks, create identities, or enable uploads.
Projects decide what a committed room, a run, and active gameplay mean. Keep game
modes, professions, difficulty rules, route IDs, and item categories in the project.

- Declare one `StartupMilestones` instance for the entire startup flow. Use 1–32
  fixed lower-case keys such as `"main_menu"` and `"world_ready"`. On the main
  thread, call `TryRecord` after the step succeeds. The event is `startup_milestone`
  with `schema_version=1`, `step` and `startup_seconds`. Pass debug and mod flags
  explicitly. Editor and isolated automation do not send. A rejected step may
  be retried. Only the first provider acceptance per step and session counts.
- Capture `AnalyticsRunContext.Start(runId)` on a new run. Save its opaque
  identifier and start version. Restore with `new AnalyticsRunContext(id, savedVersion)`.
  Pass null for an unknown legacy version. `TryApplyTo` adds `run_id` and
  `run_start_version` without changing the provider's `app_version`. Drop the event
  if the supplied identity conflicts. Never pass a player name, file path or contact.
- Call `GameplayFrameTimes.Record` with unscaled seconds only during active play.
  Use a fresh properties dictionary for each `TryWriteTo`. It returns false until
  the first valid frame. The 1 ms histogram caps percentiles at 200 ms and reports
  the number above 200 ms separately. The 1% low estimate is 1000 divided by P99.
  Snapshots are cumulative. Do not sum snapshots. Reset on a fresh run.

```csharp
var data = new Dictionary<string, object> { ["room_index"] = committedRoom };
if (run.TryApplyTo(data))
{
    frames.TryWriteTo(data);
    AnalyticsService.TryLogEvent("run_progress", data, default);
}
```

Each new observation uses a fresh envelope, even after returning to the same room.
Retain the original envelope for transport retries. Keep existing durable checkpoint
and settlement contracts in the game. When migrating a producer, replace the
corresponding local emission in the same change to avoid double counting.

## Build-purpose gating and packaged credentials (3.3.0 – 3.4.2)

Every Player build receives an explicit single-build `AnalyticsBuildPurpose` (`Off`, `AdvisoryOnly`, `Release`), defaulting fail-closed to `Off`.

- **Build-time**: Parse standard `-analyticsPurpose=Off|AdvisoryOnly|Release` CLI args via `AnalyticsBuildDelivery.ResolvePurposeFromArgs(args, isDevelopment)` and pass the returned value into `using (AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(purpose))` around `BuildPipeline.BuildPlayer` (parsing CLI args alone does not change processor state). Out-of-order scope disposal fails closed back to `Off`. `AnalyticsBuildPurposeBuildProcessor` runs at `callbackOrder = -10` (ahead of game-specific `BuildPlayerProcessor`s), writes isolated per-build temporary snapshots scrubbed on `OnPostprocessBuild` / scope exit / `ProcessExit` (with dead-PID orphan directory unlinking), rejects **any** checked-in `Assets/StreamingAssets/**/analytics-v2.key` across **all** Player builds (including `Release` and `AdvisoryOnly`, preventing foreign-app key leaks), and never reads or packages host keys on `Off` builds. When `ZGSAnalyticsConfig` is present with `EnableAnalytics = true`, `AdvisoryOnly` and `Release` require a valid dedicated printable-ASCII credential distinct from `zgsSecret`, `zgsUploadSecret`, and `canaryUploadSecret`, and expose `AnalyticsBuildDelivery.HasActiveBuildEventCredential` / `MatchesActiveBuildEventCredential(candidate)` for downstream checks without exposing raw secrets. When `ZGSAnalyticsConfig` is missing or `EnableAnalytics = false` on a non-`Off` build, an explicit warning is emitted for release-gate observability.
- **Runtime**: `AnalyticsBootstrap.AutoInitialize()` reads the packaged purpose before provider startup unless the project explicitly called `ConfigureEventDelivery`. Only `Release` (in non-Editor, non-Debug builds) loads `<appId>/analytics-v2.key` and enables normal event delivery (`AnalyticsBootstrap.IsEventDeliveryEnabled`). `ConfigureServer` unconditionally enforces runtime channel distinctness across `Secret`, `UploadSecret`, and `CanaryUploadSecret`, disabling any colliding upload/canary channel with a redacted reason code (`CRED_REUSE_EVENT` / `CRED_REUSE_CHANNEL`) without relying on per-game checks. `Off` and `AdvisoryOnly` opt out without falling back to `ZGSAnalyticsConfig.zgsSecret`, while preserving `FeedbackUploadQueue` if an upload credential is configured. `CrashSentinel.AutoInitialize()` also requires `AnalyticsConfig.IsConfigured`, preventing non-Release builds from writing or harvesting shared-disk sentinels.
- **Advisory checks**: Isolated non-debug automation can call `AnalyticsBuildDelivery.CreateAdvisoryBatch(config, body, expectedOrigin)` on `AdvisoryOnly` or `Release` builds without enabling normal SDK queues; HTTPS is enforced unconditionally before origin matching.

## Cross-session Crash Sentinel

`CrashSentinel` automatically arms a per-session sentinel file after scene load whenever
`AnalyticsBootstrap` initializes in a player build (skipped in Editor and under
`AnalyticsBootstrap.DisableForAutomation()`). On the next launch it harvests exited
unclean sentinels under a nonblocking OS file lock, checks process liveness (PID + start
time), correlates unambiguous Windows native crash folders without modifying or deleting
dumps, and emits durable `crash` events (`unclean_exit` / `native_crash`).

- **iOS liveness**: previous processes with a different PID are treated as unknown.
  Their sentinels remain deferred while the current session starts normally.
- **Generic Windows native attribution**: parses `error.log` fault module paths and
  falls back to (or complements with) bounded random-access Windows Minidump (`crash.dmp`)
  parsing via `CrashSentinel.TryParseWindowsMinidumpSummary` when `error.log` is absent or
  incomplete. Classifies `native_crash_module_origin` (`windows-system`, `windows-driver`,
  `game-dir`, `steam`, `program-files`, `user-dir`, `allowlisted`, `unknown`), emits
  `native_crash_summary_source`, `native_crash_parse_status`, `native_crash_access_kind`,
  `native_crash_module_version`, and `native_crash_module_rva` (relative offset only; never
  raw paths, absolute addresses, or registers). Safe filenames from trusted Windows system,
  DriverStore, game-install, or allowlisted origins are reported directly; third-party and
  user-directory modules stay redacted as `other-module` with a deterministic 8-hex SHA-256
  `native_crash_module_hash` for cross-player clustering, plus allowlisted
  `native_crash_reason` tokens.
- **Lifecycle phase breadcrumbs**: persists `previous_phase` on the sentinel and emits it
  for both `native_crash` and `unclean_exit`. `FeedbackSubmissionService.Submit`
  automatically enters and exits the `feedback-submit` transient phase around attachment
  collection and ZIP packaging.
- **Thin game adapters**: projects with custom runtime metadata can call
  `CrashSentinel.Configure(CrashSentinelOptions)` during `AfterAssembliesLoaded` or
  `BeforeSceneLoad` to supply build info, custom scalar fields (`CrashSentinelCustomField`),
  custom phase validation (`PhaseNormalizer`), event ID prefix, or startup skip rules, and
  call `CrashSentinel.EnterTransientPhase` / `NotifyContextChanged` as needed.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.leaderboards -->

# ZeroEngine Leaderboards

`ZeroEngine.Leaderboards` provides asynchronous Top N, current-player rank, and score submission contracts. Install the package with your project's verified ZeroEngine UPM route. The core assembly needs only .NET. Inject an `ILeaderboardReader` and an `ILeaderboardWriter<TSubmission>` for the current distribution. The game resolves `BoardRef.Key`, scoring units and eligibility.

```csharp
ILeaderboardReader reader = provider;
var board = new BoardRef("weekly-time", LeaderboardOrder.LowerIsBetter);
var top = await reader.ReadTopAsync(board, 100, cancellationToken);
var self = await reader.ReadSelfAsync(board, cancellationToken);
```

Check `Status` first. A successful empty page is a valid empty board. A successful null self entry means the authenticated player is unranked. `Rank` and ordering come from the backend. A known update reports `Confirmed` even when a better prior score was retained, with `ScoreChanged` set to false. Use `Queued` for a durably accepted submission and `OutcomeUnknown` when a dispatched write could have reached the platform. Reconcile an unknown result before considering another write.

## Steamworks.NET

Reference `ZeroEngine.Leaderboards.Steam` from your desktop integration assembly. The assembly supports Steamworks.NET 2024.8.x through UPM. For the same SDK inside Assets, set the existing `STEAMWORKS_NET` symbol and use the SDK assembly name `com.rlabrecque.steamworks.net`. Core-only projects can omit Steamworks.NET.

Create one provider per host Steam session, pass the session's cancellation token, and start operations on the Unity main thread. The host owns Steam initialization, callbacks and shutdown.

```csharp
var steam = new SteamLeaderboardProvider(() => hostSteamIsReady, sessionEnded);
ILeaderboardReader reader = steam;
```

Existing boards are looked up by default. Provide a `canCreateBoard` predicate for intentional SDK-managed boards. Enable client uploads with a game-owned `canSubmitScore` predicate. It is checked before lookup and again immediately before dispatch. Ordinary Steam submission uses KeepBest. Games with trusted boards use their own authenticated writer and can use the Steam provider as a reader. The game's maintenance code can share the native upload lane through `UploadMaintenanceScoreAsync`.

Read cancellation and pre-dispatch submission cancellation complete as cancelled tasks. Cancellation, timeout, or I/O failure after native upload dispatch can return `OutcomeUnknown`. The provider retains the original native handle and waits for it to settle before starting the next call on the same lane. The lane never repeats the upload. Current-player queries and uploads each have a process-wide lane. The latter honors Steam's 10 uploads per 10 minutes limit. [Steamworks ISteamUserStats](https://partner.steamgames.com/doc/api/ISteamUserStats)

## Public Read-Only Catalog (`ZeroEngine.Leaderboards.Catalog` + `ZeroEngine.Leaderboards.Unity`)

Games backed by a server-curated public catalog (`GET /v1/catalog/{production|test}`) can resolve stable board slots and readonly archives without re-shipping client builds.

1. Define an explicit `LeaderboardCatalogIsolationPolicy` (`SharedBackend` for single-namespace platforms like Steam, or `DedicatedDeployment` for games with distinct HTTPS origins and isolated backend namespaces per channel).
2. Create a `LeaderboardCatalogCache` backed by `LeaderboardCatalogFileStore` and `UnityWebRequestCatalogTransport` (from `ZeroEngine.Leaderboards.Unity`), passing explicit `"production"` or `"test"` (Steam games can map branches via `LeaderboardCatalogChannel.ResolveFromSteamBranch`).
3. Use `ResolveReadSlot`/`ResolveReadBoard` for leaderboard reads (offline stale cache allowed) and `ResolveWritableSlot`/`ResolveWritableLogicalBoard` when starting a fresh run (fresh validated cache required; `NoDecision` is not write permission; `Denied("ranked_unavailable" | "board_unavailable")` stops new runs without disabling local trusted ownership). Freeze the resolved route per run and validate continuations with `LeaderboardCatalogValidator.IsValidFrozenRoute`.
4. Static catalogs should manage stable seasonal/permanent slots and readonly archives; rolling cycle boards (such as auto-provisioned weekly boards) remain unmanaged unless backed by a cycle-clamped dynamic server provider.
5. `ZeroEngine.Leaderboards.Unity` depends on `com.zerogamestudio.zeroengine.player-routing@0.1.0`; pass an optional `PlayerRouteSelector` to `UnityWebRequestCatalogTransport` to enable region-preferred dual-entry routing and bounded single failover within the shared catalog timeout while preserving logical `endpoint` identity.

## Unattended Delivery, Evidence & Pagination (`ZeroEngine.Leaderboards.Delivery`)

- **`LeaderboardDeliveryBatchScheduler`**: coalesces non-terminal progress events up to a bounded event count (default 4), byte cap (`16 KiB - 256 B`), or unscaled time window (default 8s) while dispatching starts, frozen inflight retries, and terminal `finish`/`revoke` events immediately. Includes an `Enabled` rollback flag.
- **`LeaderboardRetryPolicy`**: classifies internal per-request deadline timeouts separately from outer lifecycle cancellation, applies jittered failure/auth-ticket backoff, and relaxes `writing`/`ready` status polling (`1s → 2s → 4s → 8s → 15s`).
- **`LeaderboardCatalogEvidencePolicy`**: combines local build config with catalog `collectEvidence` (treating missing legacy catalogs as fallback and explicit `false` as remote kill-switch) and supports `AllProgress` vs `ClearOnly` sampling before gameplay reflection runs.
- **`LeaderboardPageWindow`**: local page-window math (default 50 entries/page) so UI panels display 1,000+ entries without rebuilding giant rich-text meshes.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.player-routing -->

# ZeroEngine Player Routing (`com.zerogamestudio.zeroengine.player-routing`)

Dual-entry (direct + edge) player service route selection, process-wide Unity hub, zero-GC network lifecycle observer, and unified HTTP failover executor shared by Analytics, Feedback/Crash Upload, and Leaderboards.

## Assemblies

- **`ZeroEngine.PlayerRouting` (`Runtime/`, `noEngineReferences: true`)**: Pure C# route selection, `PlayerRouteEndpoints` allowlist authority rewriting, `PlayerRouteRegionHeuristic` (explicit override > reliable ISO `CN` > Simplified Chinese + UTC+8 weak fallback > Edge), `PlayerRouteEnvironment` (`environment:service` isolation), `PlayerRouteBudgetPolicy` (second-hop timeout reserve), and `PlayerRouteHttpOutcomeClassifier`.
- **`ZeroEngine.PlayerRouting.Unity` (`Runtime/Unity/`, zero UniTask)**:
  - `ZeroEnginePlayerRoutingConfig`: Single `Resources/ZeroEnginePlayerRoutingConfig.asset` owning physical `directOrigin` / `edgeOrigin` and allowlisted logical origins.
  - `PlayerRoutingHub`: Single process-wide `PlayerRouteSelector`, legacy config read-only migration & conflict detection, automation isolation, and `SubsystemRegistration` Domain Reload reset.
  - `PlayerRoutingLifecycleObserver`: Single hidden `DontDestroyOnLoad` observer polling `Application.internetReachability` (1s, zero GC) + pause/focus resume with 1s stability window and 5s cooldown -> `NotifyNetworkChanged()`.
  - `PlayerRoutingMainThreadDispatcher`: Strict Unity main-thread affinity, teardown cleanup on quit/PlayMode exit/reload, and zero-GC active stall watchdog ticks.
  - `BoundedByteDownloadHandler` & `UnityPlayerRouteHttpExecutor`: Single `Task`-based HTTP executor supporting `Routed` and `ExactSignedUrl` (COS presigned URLs never rewritten or counted against lane health), `redirectLimit = 0`, bounded streaming downloads, and monotonic deadline with second-hop budget reserve.
  - `link.xml`: Protects routing assemblies under IL2CPP High stripping.
- **`ZeroEngine.PlayerRouting.Editor` (`Editor/`)**:
  - `Tools/ZeroEngine/Player Services/Setup` (`PlayerServicesSetupWindow` + `PlayerServicesSetupService`): Imports zero-secret server descriptors rendered by `zero-os` (`infra/zgs/services/player-services/player-services.py`) and idempotently generates/updates `ZeroEnginePlayerRoutingConfig.asset`, `ZGSAnalyticsConfig.asset`, and `LeaderboardTrust.json`.
  - `PlayerServicesValidator` & `PlayerServicesBuildGuard` (`IPreprocessBuildWithReport`): Shared hard gate blocking duplicate assets, invalid/placeholder origins or credentials, legacy origin conflicts, COS bucket mismatches, missing IL2CPP `link.xml` or identity auth adapters, packaged server secrets, and unsupported platforms (WebGL/Console).
