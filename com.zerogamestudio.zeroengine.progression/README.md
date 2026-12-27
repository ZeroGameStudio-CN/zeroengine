# ZeroEngine Progression

Consolidated progression suite: Economy (`ZeroEngine.Economy`), Achievement (`ZeroEngine.Achievement`), Social (`ZeroEngine.Social`), and Extraction (`POB.Extraction.Core`).

---

<!-- Consolidated module: Economy -->

# ZeroEngine.Economy

经济/物品系统包。

## 版本
- **整合候选版本**: 2.2.0（尚未发布）
- **依赖**: ZeroEngine.Core, ZeroEngine.Persistence

## 包含模块

### Inventory (背包系统)
- `InventoryManager` - 背包管理器
- `InventoryItemSO` - 物品数据
- `InventoryInstanceData` - 稳定实例身份与领域载荷；普通定义项与不可堆叠实例共用槽位、原子交换和保存合同
- 多容器、堆叠、过滤

### Loot (掉落系统)
- `LootTableManager` - 掉落表管理器
- `LootTableSO` - 掉落表数据
- 权重、保底、分层

### Shop (商店系统)
- `ShopManager` - 商店管理器
- `ICurrencyWallet` / `ShopManager.SetWallet` - 项目注入钱包；购买扣款失败不改库存，背包添加失败时撤回已添加数量并退还款项。未注入钱包时保留旧的兼容行为，正式项目应显式接入钱包。
- 买卖、折扣、库存

### Crafting (合成系统)
- `CraftingManager` - 合成管理器
- `CraftingRecipeSO` - 配方数据
- 技能经验系统

## 快速使用

```csharp
using ZeroEngine.Inventory;
using ZeroEngine.Loot;

// 添加物品
InventoryManager.Instance.AddItem(itemData, amount);

// 掉落
var results = LootTableManager.Instance.Roll(lootTable);

// 合成
CraftingManager.Instance.StartCraft(recipe);
```

## Crafting transactions and consumer ownership

Before `Start`, a consumer with its own save pipeline calls
`InventoryManager.ConfigurePersistence(...)` and
`CraftingManager.ConfigureDependencies(inventory, registerSave, unregisterSave, unlockCondition)`.
Registration/unregistration delegates must belong to the same save owner. Null paired delegates
select explicitly external save ownership. Configured operations do not create legacy save owners
or write the default save file; restore inventory through `ImportSaveData`.
Unconfigured consumers retain the legacy startup route, while destruction only unregisters
from the owner that actually registered the component.

`CanCraft` validates positive checked batches, aggregate duplicate ingredients, reusable tools,
recipe data, workbench, skill and final inventory capacity. `StartCraft` accepts an optional
explicit request ID overload; repeating an identical committed request returns its receipt.
A different payload using the same ID is rejected. Materials, result, experience and pending
state commit before observers receive events. A capacity rejection leaves slots unchanged.

Timed work stores the rolled outcome and consumed/output item IDs and amounts. Full inventory
at completion retains the pending work without rerolling or awarding experience. Cancel always
refunds consumed escrow independently of the failed-craft material policy; an incomplete refund
leaves the craft pending. Use the stable progress ID overload for UI requests; the index overload
remains for older callers. Save exports and progress views are detached copies. Restore validates
duplicate identities and pending/receipt consistency before replacing live state; older progress
is upgraded once when its recipe is available. Its serialized list position distinguishes identical concurrent legacy rows; migrated IDs remain unchanged on later saves. Missing external unlock predicates fail closed.

Retained package regressions cover transactions in `Tests/Editor/CraftingTransactionTests.cs` and real Start/Update/OnDestroy ownership in `Tests/PlayMode/CraftingLifecycleTests.cs`. Enable the
`com.zerogamestudio.zeroengine.economy` package in a consumer's UPM `testables` for Unity Test
Framework execution. Real consumer UI, save/continue and device evidence remain separate gates.

Inventory instance regressions are in `Tests/Editor/InventoryInstanceTests.cs`. Definition count,
consumption and recipe queries exclude instances. Instance exchange requires an exact definition,
identity and payload match; capacity is evaluated after consumption. Save import validates every
slot against registered definitions before replacing live state, and exports/imports clone lists,
slots and instance payloads. See `Runtime/Inventory/README.md` for the public contracts.

## Joined in-memory exchange (2.1 candidate)

The `IInventoryExchangeParticipant` overload stages the complete inventory result,
then lets another domain validate and commit its prepared in-memory state before
persistence and inventory observers. The participant must stage without mutation,
commit without publishing/I/O, and restore its prior state if Commit throws.
Inventory is restored before Rollback runs; a rollback failure preserves both
exceptions. Callers must treat such failure as recovery-required rather than a
successful or blindly retryable operation. Existing Crafting and public exchanges
share the same execution path. Consumer save transactions can disable the legacy
immediate persistence callback with `persistImmediately: false`.

---

<!-- Consolidated module: Achievement -->

# ZeroEngine.Achievement

Standalone achievement definitions, event and counter conditions, progress, and
provider contracts. Install it with ZeroEngine.Core from a matching tested Git
revision. The package has no direct dependency on Narrative, Persistence, Economy,
or Steamworks.NET.

Create a definition using **Create → ZeroEngine → Gameplay → Achievements → Achievement**.
Give it a stable ID and add conditions. Assign it to an AchievementManager or call
RegisterAchievement. Trigger an event by its ID and listen for OnAchievementUnlocked.

The host owns persistence: export a progress snapshot with ExportSaveData and load it
with ImportSaveData. The slot key and serialized fields are unchanged. The default
manager does not create a save store or a platform provider. Hosts that already
save achievements keep their own save bridge. Narrative users can bind the explicit
AchievementSaveSlotAdapter to their existing store before a slot loads.

Register external providers explicitly with RegisterProvider. AchievementUploadQueue
deduplicates pending IDs and serializes writes with reset operations. The host owns
account identity and confirmation and removes its durable intent only after a write
is confirmed. Use the queue from one owning thread.

The original MonoScript GUIDs are preserved. MovedFrom handles managed references
from the old assembly. Keep Narrative installed for CLR type forwarding when a
legacy save stores a ZeroEngine.Narrative assembly-qualified type name. Legacy
StateCondition and inventory-dependent reward types remain in Narrative. Existing
authoring window and dashboard entry remain in the ZeroEngine umbrella Editor
package. See the repository consumer setup guide for the manifest migration.

---

<!-- Consolidated module: Social -->

# ZeroEngine.Social

Social and relationship systems.

## Modules

- **Relationship** - NPC affinity and gift system
- **Notification** - In-game notification system

## Dependencies

- `com.zerogamestudio.zeroengine.core` - Core utilities
- `com.zerogamestudio.zeroengine.persistence` - Save/Load support
- `com.zerogamestudio.zeroengine.economy` - Inventory item definitions and gift consumption

## Version

2.0.1 - Declare the Economy dependency already required by the runtime assembly.

2.0.0 - Initial modular release (split from ZeroEngine v1.17.0)

## Explicit owner runtime (3.0 candidate)

`RelationshipState` owns one actor's relationship progress. Inject a stable owner id,
NPC definition resolver and game-calendar `Func<DateTime>`. Advance that calendar
explicitly from the consumer's existing day-change route; no system-clock polling
or implicit real-time default is used. Queries and snapshots return deep copies.

Commands capture a runtime epoch, revision, date and request identity. Repeating the
last committed command returns its receipt; older contexts and conflicting reuse
are refused. Restoring state regenerates its epoch, so pre-load requests expire.
Gift commands take an explicit InventoryManager and join Economy's prepared commit;
relationship progress, counters and the receipt are visible before inventory
observers. There is no fallback inventory or save singleton.

`RelationshipSaveParticipant` supplies the current Persistence contracts. The
application owns its stable key, registration and resource lifetime. The optional
Unity host is explicitly configured and is not a global singleton. This is a
breaking replacement of the old implicit RelationshipManager save/clock/runtime
entry, so consumers adopting 3.0 must migrate calls and review their saved schema.
Existing consumers pinned to an older commit are not automatically upgraded.

---

<!-- Consolidated module: Extraction -->

# ZeroEngine Extraction Core

面向撤离搜打玩法的通用纯逻辑包，负责物品网格、所有权、Raid 会话、掉落、回收、经济和结算等领域规则。

## 边界

- 包内可以保存通用 DTO、确定性规则、事务合同与纯逻辑服务。
- 包内不得引用 POB 的 ScriptableObject、玩家组件、存档槽、场景 actor、UI、Addressables 或 Console。
- POB 的配置解析、角色投影、共享钱包、场景绑定和表现留在 POB adapter。

`ExtractionItemInstance.TrySetInventoryState` 接受 ZE Economy 的 `InventoryInstanceData`。单件物品可携带与自身 ID 一致的版本化载荷。注册、容器转移及 Profile 快照保留该状态，消费者通过 `CaptureInventoryState` 读取并按自己的玩法解释。无载荷时返回 `null`，既有耐久和强化字段继续由 Extraction 管理。Profile schema v7 可读取旧档，支持到 v6 的客户端按已有未来版本保护规则处理新档。
- 现有 `POB.Extraction.Core` assembly 名在迁移阶段保留，避免无关的引用破坏；若后续改名，必须单独提供兼容迁移。

## 共享解锁条件

配方、设施升级、情报、医疗、商店和训练先检查共享解锁等级，再检查天赋。未指定 ID 时该项不限。指定解锁 ID 时，要求的等级必须大于零。未提供进度时，等级视为零、天赋视为未拥有。

## 安装

Extraction 随 `com.zerogamestudio.zeroengine.progression` 交付。沿用项目的 Registry、签名归档或固定 Git 提交方式，保留 `POB.Extraction.Core` 程序集引用。

## 验证

编辑器预览可使用 `ExtractionLootContentConfigValidator.ValidateContainerPoints` 汇总容器点位的独立错误；`Issues` 提供字段路径，`Errors` 保留原有消息接口。缺失目录会说明关联校验边界，重复 ID 不会遮挡同一记录的其他错误。运行时完整验证继续使用 `Validate`。

敌人定义使用 `ContainerTypeId` 引用共享容器及其 `LootTableIds`，单次奖励 API 复用现有加权 pickup 抽取。
旧序列化 `LootTableId` 继续兼容；配置了容器时优先容器，错误容器或关联表不会静默回退旧表。
容器容量及搜索行为仍由开箱服务负责，单次奖励 API 不替代开箱流程。

新容器的保证掉落及首次开启的普通掉落复用真实 `Columns × Rows` 网格与物品 `CanRotate`。
只从当前可放下的候选中按原有品质、物品权重和保底规则选择，并立即保留其占位；
普通候选耗尽时提交较短结果，保证配额无处安放时仍原子返回 `InsufficientGuaranteedCapacity`。
开过的容器不重抽、不重新排布；旧存档已提交的溢出物品保留原实例和数量，不为新掉落腾位而删除。

- 包级合同测试位于 `Tests/Editor`。
- 通用行为先在包内测试；消费者项目随后运行自己的 adapter 回归测试。
- 发布前检查包内不存在 `POB` 项目路径、Unity 场景/Prefab 或本机绝对路径依赖。

## 独立成长存档

Profile schema v6 新增 `Growth`：`NodeLevels` 保存节点 ID 和等级，`TargetNodeId` 保存当前目标，
`PurchaseReceipts` 保存购买的操作 ID、节点、预期/目标等级及配置版本。旧档迁移为空成长，
保留原有 `Character.UnlockedTalentIds` 等状态，不推断或赠送已购买节点。
成长和库存共用 Profile 草稿及 revision 提交；节点目录、费用、购买校验和效果投影属于消费者。
消费者若手工构造 Profile 投影或时钟快照，必须保留 `Growth`，不能只复制旧字段。
旧版本客户端不得覆盖 schema v6 存档；回退需使用兼容客户端或已验证备份。

## 迁移基线

- 来源：POB Plastic `cs:16334` 的 `Packages/com.zerogamestudio.zeroengine.extraction`。
- 原始文件数：183。
- 原始总字节数：213273。
- 原始稳定树 SHA-256：`21db143662621b18e255ae3d9e5cdf1b944605b5d7a63072d7783d022f41e838`。
- 树哈希输入按相对路径排序，每项为 `relative/path + NUL + lowercase(file SHA-256) + LF` 的 UTF-8 拼接。
- 上游首提交只允许在这份原样基线上补 package metadata 与本 README；领域代码和测试不得静默改写。

## Shared rarity and luck

Requires ZeroEngine.Core 2.0.0; pin Core and Extraction to the same tested Git commit.
New POB raids supply a copied ExtractionLootSelectionPolicy (v2): rarity first, then item weight.
LootSelectionVersion=0 (including missing fields) preserves v1 selection even if Unity materializes a nested policy object. Never replace the policy when resuming a raid.
The common WeightedSelection kernel owns interval selection and logarithmic luck; adapters own configuration and RNG.


## Consolidation dependency correction

The 0.1.1 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.
