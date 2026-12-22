# ZeroEngine.Persistence

持久化系统包，包含后端无关的存档槽位编排、稳定参与者合同、原子文件提升和安全截图策略；旧 Save/Settings API 仍保留用于兼容。

## 版本
- **整合候选版本**: 2.5.0（含纯 .NET `ZeroEngine.Persistence.Core` 与可选 `ZeroEngine.Persistence.ES3`）
- **依赖**: ZeroEngine.Core
- **可选依赖**: Easy Save 3 (ES3) 由 `ZeroEngine.Persistence.ES3` 在 ES3 已启用时装配。`SaveManager` 继续通过 `ISaveProvider` 选择 ES3 或 JSON。

## 包含模块

### Save (存档系统)
- `ZeroEngine.Persistence.SaveParticipantRegistry` - 按注册顺序捕获和恢复稳定 key 的参与者
- `ZeroEngine.Persistence.SaveSlotPipeline<TMetadata>` - 注入 gate、metadata/screenshot provider 和 slot backend 的编排管线
- `ZeroEngine.Persistence.Core.AtomicFileOps` / `HandleBoundFileOps` / `VerifiedFileIO` - 跨平台单文件原子发布（`CreateOnly`、`ReplaceExisting`、`ReplaceWithOptionalBackup`）、POSIX 原生 `rename(2)` / `link(2)` / 目录 `fsync` 屏障、Win32/POSIX 单句柄摘要校验+落盘、Windows 长路径 `\\?\` 与受控锁重试、池化流式 SHA-256
- `ZeroEngine.Persistence.Core.AtomicSnapshotFile.Publish` / `AtomicSlotJournalFile.Publish` - 底层统一路由至 `AtomicFileOps`（保留自定义委托重载用于兼容与测试）
- `ZeroEngine.Persistence.AtomicFilePromotion` - 多文件临时文件提升（统一接入 `AtomicFileOps.CreateOnly`、长路径访问与 Windows 瞬时锁重试；跨重启崩溃原子性需配合日志或单文件清单）
- `ZeroEngine.Persistence.SlotTransactionCoordinator` / `IExtendedSlotTransactionStorage` - 单槽单主档日志化事务写入、WriteThrough 落盘、持久 `BaseCopyVerified` 副本归属证明（禁止仅凭内容相等追认未验证外来候选）、`CandidateWritten -> Publishing` 直连发布（默认原生路径启用，自定义 Profile 通过 `SupportsDirectPublishFromWritten` 显式接入，保留旧 `CandidateValidated` v1 兼容）、发布屏障不确定时回读权威磁盘日志、不可逆 `Committed -> 校验归属清理 -> Cleaned` 顺序与防覆盖第三方新主档回滚恢复
- `ZeroEngine.Persistence.Core.SnapshotBatchStore<TView, TEdit>` / `SnapshotRevision` - 单次锁内快照解析多键投影 + 原子批量提交（显式区分无条件替换与有条件 CAS、`.writer.lock` 历史防覆盖、损坏主档保护、只读验证备份回退与发布不确定态分类）
- `ZeroEngine.Persistence.Core.SnapshotBootstrapParticipant<TView, TPatch>` / `CommitHandle<TResult>` - 固定快照只读参与者委托与可多方等待且取消解耦的提交句柄
- `ZeroEngine.Persistence.SlotTransactionRecovery` / `SlotTransactionRecoveryResolver` / `SlotTransactionJournalValidator` - 前置日志结构与摘要校验、`Cleaned` 态未知残片保护优先、重放发布双验 live 与 rollback、中断回滚意图恢复（`RollbackIntentSha256`）、大小写无关 SHA-256 摘要比对、已完成事务证据校验及归档
- 直接调用恢复判定器和从磁盘启动恢复都只接受 v1 事务日志。遇到其他日志版本时会进入只读保护，即使主档、候选或回滚副本的摘要吻合。
- `ZeroEngine.Persistence.SlotTransactionJournalStore` / `SlotTransactionPaths` / `FileSlotTransactionStorage` - `.txn.journal.json` 状态机原子持久化、统一路径常量与 Windows 长路径访问边界（`\\?\`）、无 `File.Exists` 遮蔽的流式 SHA-256 与跨平台替换存储适配器
- `ZeroEngine.Persistence.SlotWriteProtectionGate`（实现 `ISlotVersionedWriteProtection` 与 `ISaveSlotOperationGate`） - 线程安全单槽版本化只读保护门控，含硬只读防降级、无锁快照读取与可线性化发布临界区（拦截 `Save`/`Delete`，放行 `Load` 恢复）
- `ZeroEngine.Persistence.ScreenshotFilePolicy` - 规范文件名、根目录、reparse/symlink 和 PNG/JPEG 尺寸/像素/长度校验
- `SaveSlotManager` - 多槽位存档管理器
- `ISaveable` - 可存档接口
- `SaveSlotMeta` - 存档元信息
- `ISaveProvider` - 存档后端接口
- `JsonSaveProvider` - JSON 存档实现（规范化路径缓存键、磁盘变更感知、严格 JSON 结构校验、临时落盘回验+`.ze-bak` 原子备份轮换、损坏主档先行隔离、瞬时 I/O 失败不覆盖主档、`DeleteFile` 同步清理备份，并新增 `TrySave`/`TryLoad`/`TryDeleteKey`/`TryDeleteFile`）
- 兼容 P6 的 `Dictionary<string, object>` 具体类型载荷；可通过 `JsonSaveProvider(basePath)` 指定独立存储目录，默认构造函数仍使用原存储路径。验证使用临时目录及新的 provider 重新读取磁盘。
- `ScreenshotCapture` - 存档截图

### Settings (设置系统)
- `SettingsManager` - 设置管理器（已标记 Obsolete，保留 API）
- 音频/图形/语言设置

新设置项目应使用 `com.zerogamestudio.zeroengine.settings` 的
`ZeroEngine.PlayerSettings` 服务和会话合同；本包中的 `ZeroEngine.Settings`
只用于旧项目兼容，不再承载新的设置功能。

### Persistence pipeline 示例

```csharp
var participants = new SaveParticipantRegistry();
participants.Register(new DelegateSaveParticipantAdapter(
    "p5.party",
    capture: () => partySnapshot,
    restore: state => party.Restore(state)));

var pipeline = new SaveSlotPipeline<SlotMetadata>(backend, participants,
    new SaveSlotPipelineOptions<SlotMetadata>
    {
        Gate = new DelegateSaveSlotOperationGate((slot, operation) =>
            SaveSlotGateDecision.Allow())
    });

SaveSlotResult result = await pipeline.SaveAsync("slot-0", cancellationToken);
```

`ISaveSlotBackend<TMetadata>` 负责序列化、临时文件可读回验和实际磁盘格式；
ZE 管线只负责 capture、prepare-before-restore、稳定顺序 restore 以及结构化
`Saved/Loaded/Deleted/Blocked/Failed/Cancelled` 结果。

### 引擎无关的原子校验存储

`ZeroEngine.Persistence.Core` 提供 `AtomicVerifiedFileStore<TPayload>`。项目提供编码和解码校验，存储负责同路径写入串行、暂存文件落盘读回与最后一份有效备份。主档损坏时可以原子发布已验证的新数据并保留备份，未知 schema 返回相应状态并保留磁盘现场。接入方可在写锁内比对所有者、修订和已提交回执。

### 单槽事务与中断恢复示例

```csharp
var storage = new FileSlotTransactionStorage();
var gate = new SlotWriteProtectionGate();
var recovery = new SlotTransactionRecovery(storage, gate);
var coordinator = new SlotTransactionCoordinator(storage, gate);

// 1. 启动恢复：将未完成事务收敛到安全终态，证据存在歧义时自动锁槽只读
SlotTransactionRecoveryResult recovered = recovery.Recover(
    "slot-0",
    livePath,
    validateSlot: path => ValidateSaveFile(path));

// 2. 将同一个 gate 接入 SaveSlotPipeline，仅拦截 Save/Delete，保留 Load 恢复能力
var pipeline = new SaveSlotPipeline<SlotMetadata>(
    backend,
    participants,
    new SaveSlotPipelineOptions<SlotMetadata> { Gate = gate });

// 3. 单槽事务写入：Prepared -> CandidateWritten -> CandidateValidated -> Publishing -> Committed -> Cleaned
SlotTransactionResult txResult = coordinator.Execute(new SlotTransactionRequest
{
    SlotId = "slot-0",
    LivePath = livePath,
    TargetSaveSchemaVersion = 1,
    WriteCandidate = (candidatePath, marker) => WriteCandidateFile(candidatePath, marker),
    ValidateSlot = path => ValidateSaveFile(path)
});
```

## 快速使用

### Save
```csharp
using ZeroEngine.Save;

// 保存
SaveSlotManager.Instance.Save(slotIndex: 0, success =>
    Debug.Log($"Save: {success}"));

// 加载
SaveSlotManager.Instance.Load(slotIndex: 0);

// 快速存档
SaveSlotManager.Instance.QuickSave();
SaveSlotManager.Instance.QuickLoad();

// 获取槽位信息
var metas = SaveSlotManager.Instance.GetAllSlotMetas();
```

### ISaveable 接口
```csharp
using ZeroEngine.Save;

public class MyManager : MonoBehaviour, ISaveable
{
    public string SaveKey => "MyManager";

    public object CaptureState() => new SaveData { value = 100 };

    public void RestoreState(object state)
    {
        var data = (SaveData)state;
        // 恢复状态
    }
}
```

### Settings
```csharp
using ZeroEngine.Settings;

SettingsManager.Instance.MasterVolume = 0.8f;
SettingsManager.Instance.IsFullscreen = true;
SettingsManager.Instance.ApplySettings();
```

## 条件编译

| 宏 | 说明 |
|----|------|
| `ES3` | 启用 Easy Save 3 后端 |


## Consolidation dependency correction

The 2.1.2 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.

The Core journal writer publishes the existing encoded v1 slot journal bytes through a durable same-directory replacement. Consumer-specific validation and main-save publication remain in their existing transaction adapters.


### 2.4.0 兼容旧日志的单槽事务与可插拔编解码层（`ISlotCodec`）

已有 v1 存档的项目可以为每次操作创建独立的 `SlotTransactionProfile`。
它提供原始日志编码、扩展元数据、归档及清理凭据。协调器和启动恢复仍由
`SlotTransactionCoordinator` 和 `SlotTransactionRecovery` 统一驱动。
`BeforeCandidateWrite` 在核对主档摘要后执行，`ValidateCandidateWithSha` 可复用已验证快照的摘要。
消费方需要在调用期间持有对应槽位的排他锁（可直接使用 `IndexedSlotLocks`），共享同一份写保护门。

恢复时使用 `IExtendedSlotTransactionStorage` 并传入仲裁时的主档摘要。
目标不存在时以 `SlotTransactionPaths.MissingDigest` 和 `allowMissingLive: true` 表示只能新建。
扩展重载中的空摘要不再允许覆盖现存文件。缺少目标校验能力时保留原始文件和日志，等待重新仲裁。

#### 可插拔编解码（`ISlotCodec`）与 `TransactionalSlotStore`
- `ZeroEngine.Persistence.Core.ISlotCodec` / `SlotCodecRegistry` / `SlotImage` / `FrozenSlotChangeSet`：
  严格区分缺键（`Missing`）、瞬态占用（`TransientUnavailable`）、真实损坏（`Corrupt`）、未来版本（`UnsupportedFutureSchema`）与类型不匹配（`TypeMismatch`）；
  支持未改动键的零反序列化透传与按头自动分流读取。
- `ZeroEngine.Persistence.Core.BinarySlotCodec`（`ze-bin-v1`，纯 .NET，零引擎/零 ES3 依赖）：
  32 字节自描述小端头 + IEEE CRC32 校验，在截断前缀下即可识别未来格式/schema 版本，支持原生标量、常用集合与可选 `ISlotValueSerializer`（Unity 项目可接入 `UnityJsonSlotValueSerializer`）。
- `ZeroEngine.Persistence.Core.JsonEnvelopeSlotCodec`（纯 .NET，零引擎/零 ES3 依赖）：
  纯托管 UTF-8 顶层 JSON 键索引、未改动键零反序列化透传、`\uXXXX` 转义与尾部 NUL 填充检测及截断未来版本前缀识别，通过委托接入任意单键编解码器（适用于 Asset Store 版 Easy Save 3 或自定义 JSON 后端）。
- `ZeroEngine.Persistence.ES3.RawEs3SlotCodec`（`es3-json`，仅在启用 `ES3` 宏时编译）：
  基于 `JsonEnvelopeSlotCodec` 的轻量原始 ES3 封装，仅用内存原始 ES3 编解码单键，禁用 ES3 自动缓存与直接改写正式档，完整保留既有 `.es3` 键结构与未知键。
- `ZeroEngine.Persistence.TransactionalSlotStore`：
  开箱即用的单槽事务门面，组合 `IndexedSlotLocks`、`SlotTransactionCoordinator`、`SlotTransactionRecovery`、`SlotWriteProtectionGate` 与 `SlotCodecRegistry`，默认开启瞬态锁安全延期（`DeferOnTransientIo = true`）。
- 并发保护边界：同进程与跨进程合作写入方通过 `IndexedSlotLocks` 串行化；Windows 首建（`CreateOnly`）在单一独占句柄上完成摘要校验、刷盘与无覆盖重命名；已有槽位替换在 Windows 持有源/目标独占句柄直至 `ReplaceFileW` 前一刻，首次替换前重新探测当前源/目标文件身份（`OsFileIdentity`），瞬态锁重试回调同时复验文件身份与 `SHA-256`；在 POSIX 持有打开的 `O_NOFOLLOW` 文件描述符钉住 inode，并在原子交换前依次完成打开描述符整档摘要复核（含 `fsync`）与最终 `lstat` 路径身份核验；绕过槽位锁、在内核路径型系统调用边界竞态篡改的非合作外部进程会由发布后句柄绑定回验捕获并 fail-closed 进入 `ReadOnlyRecoveryAmbiguous`。
