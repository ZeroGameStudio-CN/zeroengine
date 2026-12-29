# ZeroEngine Game Modes

Consolidated standalone game-mode kernels: AutoBattle, Dungeon, PvP, DLC entitlements, CrossLink inter-game protocol, Cross-Platform Store Page Launcher, and Daily Challenge UTC Seed Service.

## 1.3.0 Additions

- **Cross-Platform Store & Wishlist Launcher** (`ZeroEngine.Dlc` + `ZeroEngine.Dlc.Steam`): `StorePageLauncher`, `StorePageTarget`, `StorePageUrlValidator` (strict `https://` scheme + credential/injection rejection + optional host allowlist), `IStorePageOverlayProvider` / `SteamStorePageOverlayProvider` (native Steam Overlay preferred with seamless external browser fallback).
- **Daily Challenge UTC Deterministic Seed & Anti-Replay Service** (`ZeroEngine.DailyChallenge`, `noEngineReferences: true`): `DailyChallengeDateKey`, cross-platform FNV-1a/SplitMix64 `DailyChallengeSeedGenerator` (`ComputeSeed` / `ComputeSeed32` / `ComputeSubSeed`), and `DailyChallengeService` (configurable once-per-UTC-day attempt lock, bounded 30-day rolling history, and AOT-safe line serialization).

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.autobattle -->

# ZeroEngine.AutoBattle

无引擎依赖的自动战斗内核，为回合制战术游戏提供整数格遍历与确定性决策选择。

## 公共能力

- `TacticalGridPosition`：整数坐标和值语义。
- `TacticalGrid`：阻挡/占用状态、固定顺序的 BFS 可达范围和 row-major 攻击范围。
- `TacticalDecisionPlanner`：按 stable actor order 枚举、过滤和排序动作，并在无合法攻击时执行移动评分回退。
- `TacticalGridTraversalScratch`、`TacticalDecisionScratch<TActor, TPayload>`：由调用方持有并可复用的 scratch buffer。

planner 只处理调用方提供的值类型快照与策略，不读取 Unity scene、ScriptableObject、全局随机状态或项目专属战斗类型。

## 依赖

此包没有 ZeroEngine 或 Unity 运行时依赖，runtime assembly 设置为 `noEngineReferences=true`。

## 示例

```csharp
var grid = new TacticalGrid(12, 12);
var gridScratch = new TacticalGridTraversalScratch();
var reachable = new List<TacticalGridPosition>();
grid.CollectReachable(new TacticalGridPosition(2, 2), 3, reachable, gridScratch);

var plannerScratch = new TacticalDecisionScratch<MyActor, MyPayload>();
var result = TacticalDecisionPlanner.Decide(
    grid,
    actor,
    actors,
    moveBudget: 3,
    policy,
    plannerScratch);
```

## 版本历史

### 2.0.0

- 删除依赖 Unity/ZeroEngine 的 v1 自动战斗、单位、技能、阵型和 AI 配置原型。
- 新增 headless tactical grid 与确定性 decision planner 公共合同。

P6 仍采用 1.x 的 `AutoBattleManager`、`BattleUnitBase`、技能和模拟器接口，
不能直接统一到此 2.x 包。升级需要先迁移该项目的战斗适配层并验证已有玩法；
在此之前保留其已验证的 1.x Git pin。不能通过重新混入已删除原型来冒充兼容升级。

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.dungeon -->

# ZeroEngine.Dungeon

地下城探索框架，为 Roguelike 类游戏提供节点地图和自动探索系统。

## 功能特性

- **节点地图** (`Map/`)
  - `NodeMap` - 节点地图管理
  - `MapNode` - 地图节点（战斗、商店、事件等）
  - `NodeMapGenerator` - 程序化地图生成

- **探索系统** (`Exploration/`)
  - `ExplorationAI` - 自动探索AI，支持多种策略

- **事件系统** (`Events/`)
  - `EventNodeBase` - 事件节点基类
  - `EventOption` - 事件选项
  - `EventResult` - 事件结果

## 依赖

- 无额外 ZeroEngine 包依赖。

## 快速开始

```csharp
// 创建地图生成器
var config = new NodeMapGeneratorConfig
{
    MapDepth = 8,
    PathCount = 3
};
var generator = new NodeMapGenerator(config);

// 生成地图
var map = generator.Generate("dungeon_1", floor: 1);

// 创建探索AI
var ai = new ExplorationAI();
ai.SetStrategy(ExplorationStrategy.Balanced);

// 选择下一个节点
var nextNode = ai.SelectNextNode(map, currentHealthPercent: 0.8f);
map.MoveToNode(nextNode);
```

## 节点类型

| 类型 | 描述 |
|------|------|
| `Start` | 起始节点 |
| `Battle` | 普通战斗 |
| `Elite` | 精英战斗 |
| `Boss` | BOSS战斗 |
| `Shop` | 商店 |
| `Rest` | 休息点 |
| `Event` | 随机事件 |
| `Treasure` | 宝箱 |
| `PlayerTeam` | 玩家队伍（异步PvP） |

## 探索策略

| 策略 | 描述 |
|------|------|
| `Balanced` | 平衡型，综合评估 |
| `Aggressive` | 激进型，优先战斗 |
| `Conservative` | 稳健型，优先休息/商店 |
| `Explorer` | 探索型，优先事件 |

## 版本历史

### 1.0.0
- 初始版本
- 节点地图系统
- 程序化地图生成
- 探索AI
- 事件框架

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.pvp -->

# ZeroEngine.PvP

异步PvP框架，支持队伍快照、匹配和排名系统。

## 功能特性

- **快照系统** (`Snapshot/`)
  - `TeamSnapshot` - 队伍快照，包含单位、阵型、AI配置
  - `UnitSnapshot` - 单位快照
  - `FormationSnapshot` - 阵型快照

- **匹配系统** (`Matching/`)
  - `MatchingService` - 匹配服务，按战力匹配对手

- **排名系统** (`Ranking/`)
  - `RankingData` - 排名数据，包含段位、积分、胜率
  - `SeasonConfig` - 赛季配置

## 依赖

- 无额外 ZeroEngine 包依赖。

## 快速开始

```csharp
// 创建队伍快照
var snapshot = new TeamSnapshot
{
    PlayerId = "player_001",
    PlayerName = "玩家A",
    TotalPower = 10000
};

// 添加单位快照
snapshot.Units.Add(new UnitSnapshot
{
    UnitId = "unit_001",
    TemplateId = "warrior",
    Level = 50,
    MaxHealth = 1000,
    Attack = 150
});

// 匹配对手
var matchingService = new MatchingService();
matchingService.AddCandidate(snapshot);
var opponent = matchingService.FindOpponent(playerPower: 9500);

// 排名系统
var rankingData = new RankingData
{
    PlayerId = "player_001",
    Score = 1500
};
rankingData.RecordAttack(won: true, scoreChange: 30);
```

## 匹配规则

| 规则 | 描述 |
|------|------|
| 战力匹配 | 匹配相近战力的队伍 (±10%) |
| 层级匹配 | 地下城层级越高，匹配范围越宽 |
| 随机因子 | 小概率遇到高/低战力队伍 |

## 段位系统

| 段位 | 积分范围 |
|------|----------|
| Bronze | 0 - 999 |
| Silver | 1000 - 1999 |
| Gold | 2000 - 2999 |
| Platinum | 3000 - 3999 |
| Diamond | 4000 - 4999 |
| Master | 5000+ |

## 版本历史

### 1.0.1
- 删除未使用的 AutoBattle 假依赖。

### 1.0.0
- 初始版本
- 队伍快照系统
- 匹配服务
- 排名系统

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.dlc -->

# ZeroEngine.Dlc

ZeroEngine.Dlc is the platform-neutral foundation for DLC, cross-app ownership, and offline signed-voucher entitlement checks (`ZeroEngine.Dlc.asmdef`, zero dependency on `ZeroEngine.CrossLink` or storefront SDKs).

## Runtime Contracts

- `IDlcEntitlementService` / `DlcEntitlement`: answers whether an entitlement id is owned, installed, attributed (`Source`), and optionally expiring (`ExpiresAtUnixSeconds`).
- `ContentPackDefinition` / `ContentPackCatalog`: maps content-pack ids to base-game availability or composable `ContentAccessRuleMode` (`AnyOf` / `AllOf`) entitlement rules (e.g., owning the paid DLC **or** owning a sister title unlocks the same pack for free).
- `ContentAvailabilityService` / `ContentAvailabilityResult`: evaluates pack availability with deterministic attribution (`GrantedByEntitlementId`, `GrantedBySource`) so UI can suppress duplicate purchase prompts.
- `CompositeDlcEntitlementService`: aggregates multiple entitlement providers (`Steam`, `SignedVoucher`, `Local`, etc.) with fail-closed behavior and earliest/best grant resolution.
- `MappedDlcEntitlementService<TExternalId>`: storefront-agnostic bridge mapping external IDs (e.g., Steam AppIDs) for direct DLC checks (`BindDirectDlc`) and cross-app ownership checks (`BindCrossApp`) via injected delegates.
- `SignedVoucherEntitlementService` / `SignedEntitlementVoucher` / `IVoucherSignatureVerifier`: verifies cross-platform offline signed vouchers (`zeroengine.entitlement.voucher.v1`, byte-compatible with Godot `addons/zero_dlc`), supporting revocation lists, atomic directory persistence with re-verification on reload, and soft-refresh queries.
- `LocalDlcEntitlementService`: in-memory provider for Editor, tests, demos, and non-store builds.

## Adapter Boundary

The `ZeroEngine.Dlc` assembly keeps platform SDKs and project-specific content out of the entitlement rules. The optional desktop assembly `ZeroEngine.Dlc.Steam` requires Steamworks.NET. The game owns Steam initialization, callback dispatch and the lifetime of the provider.

Register stable asset IDs on each pack with `WithOwnedAssets`. Unknown asset IDs are unrestricted, so validate ownership mappings before loading paid content. Use `DlcSessionHost.CanUseAsset` for gameplay. Refresh after a focus change and before continuing a save because an installation change may arrive without a callback. Call `ApplyPendingUpdateIfSafe` when gameplay ends. Use `ReconcilePermanentSave` to retain locked content and `ReconcileActiveRun` to check the packs required by the saved run.

For Steam, bind each entitlement to its DLC AppID with `SteamDlcBinding` and supply a readiness check to `SteamworksDlcApi`. A disabled DLC can fail both the subscription and installation checks. Offer the player a chance to check their Steam account and DLC settings before suggesting a purchase.

## Minimal Use

```csharp
var entitlements = new LocalDlcEntitlementService();
entitlements.SetEntitlement("dlc.afterfall", DlcEntitlement.OwnedInstalled);

var catalog = ContentPackCatalog.CreateInMemory(new[]
{
    new ContentPackDefinition("chapter.afterfall", false, new[] { "dlc.afterfall", "pob.base_owner" }, ContentAccessRuleMode.AnyOf, "Afterfall")
});

var availability = new ContentAvailabilityService(catalog, entitlements);
var result = availability.CanUseContent("chapter.afterfall");
```

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.crosslink -->

# ZeroEngine.CrossLink

Engine-agnostic inter-game bridge (`ZeroEngine.CrossLink.asmdef`, zero mutual dependency with `ZeroEngine.Dlc`) implementing [`docs/specs/zerolink-protocol-v1.md`](../docs/specs/zerolink-protocol-v1.md), byte-compatible with Godot `addons/zero_crosslink` 0.2.0.

## Runtime Contracts

- `CrossLinkProtocol` / `CrossLinkEventTypes` / `CrossLinkEvent`: standard schemas (`zerolink.*.v1`), ZGS common event taxonomy (`session.victory`, `boss.defeated`, `achievement.unlocked`, `character.changed`, etc.), identifier safety guards, and `Newtonsoft.Json` nested payload support.
- `CrossLinkSnapshotStore` / `CrossLinkSnapshot`: atomic read-only cross-game state snapshots (`ZeroLink/snapshots/<game_id>.v1.json`) with backup fallback; never mutates another game's save directory.
- `CrossLinkLocalTcpHost` / `CrossLinkLocalTcpClient`: non-blocking loopback (`127.0.0.1`) `ndjson_tcp_v1` event streaming with per-session handshake token, `subscribe_events` prefix filtering, `ping`/`pong` keepalive, and reconnect backoff.
- `CrossLinkGrantMailbox` / `CrossLinkGrant` / `ICrossLinkGrantVerifier`: cross-game claimable reward receipts with optional asymmetric signature verification, source-app ownership guard, and persistent idempotent claim ledger (`zerolink.claims.v1`).
- `CrossLinkRuleCatalog` / `CrossLinkReactionRule` / `CrossLinkOutboundMap` / `CrossLinkEventRouter`: Inspector-authorable `ScriptableObject` response routing supporting wildcards, nested dot-path payload predicates, numeric min/max thresholds, priority/specificity ranking, and per-rule cooldowns.

## Version History

### 1.2.0
- Added entitlement snapshots, reactive updates, asset ownership lookup and save reconciliation to `ZeroEngine.Dlc`.
- Added optional Steam ownership and installation checks, installation notifications and store overlay support on desktop.

### 1.1.0
- Added `ZeroEngine.CrossLink` assembly (`Runtime/CrossLink/ZeroEngine.CrossLink.asmdef`) implementing `zerolink-protocol-v1`.
- Extended `ZeroEngine.Dlc` with composable `AnyOf`/`AllOf` rules, `CompositeDlcEntitlementService`, `MappedDlcEntitlementService<TExternalId>`, and `SignedVoucherEntitlementService` (revocation, atomic directory reload, soft-refresh).
- Switched CrossLink/Dlc JSON serialization to `com.unity.nuget.newtonsoft-json` `3.2.1` for full nested payload support.
