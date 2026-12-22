# ZeroEngine.HubDecoration

Universal, game-independent hub/base decoration system with unified spatial placement (`Slot`, 1D `Track`, 2D/3D `Zone`, and parent-child `AttachedSurface` stacking), transactional Undo/Redo editing, preset management, finite/infinite ownership stock & room complexity budgets, layered Festival conflict arbitration, incremental zero-residue Unity mounting, optional URP surface-influence integration, and a compact pure-C# host-to-guest multiplayer snapshot contract.

Requires Unity 6000.6 or later and `com.zerogamestudio.zeroengine.editor-ui` 1.6.0+. Zero POB, Odin, Addressables, FishNet, Festival, Render.Urp, or Multiplayer hard dependencies (cross-package bridges activate automatically via `versionDefines`).

## Assembly Boundaries

| Assembly | Responsibility | Hard Dependencies |
| --- | --- | --- |
| `ZeroEngine.HubDecoration.Core` | Pure C# (`noEngineReferences: true`) spatial descriptors (`Slot`/`Track`/`Zone`/`AttachedSurface`), validation, `HubEditSession` (Undo/Redo/Presets), `HubLayerComposer`, `HubPresentationSnapshot` + bounded binary codec, `HubPresentationAuthorityController` | None |
| `ZeroEngine.HubDecoration.Unity` | `IHubRoomBinding`, drop-in `HubRoomAnchorBinding`, `HubDecorationCatalogAsset`/`HubDecorationDefinitionAsset` (with typed `Extensions`), `IHubDecorationAssetLoader`, `IHubPresentationContributor`, incremental Diff zero-residue `HubDecorationSession`, `HubDecorationRuntime` | Core + UnityEngine |
| `ZeroEngine.HubDecoration.Festival` | Optional bridge (`com.zerogamestudio.zeroengine.festival >= 0.2.0`): `FestivalHubLayerExtension`, `FestivalHubLayerBridge` | Core + Unity + Festival |
| `ZeroEngine.HubDecoration.RenderUrp` | Optional bridge (`com.zerogamestudio.zeroengine.render.urp >= 0.13.0`): `HubSurfaceInfluenceExtension`, `HubUrpSurfaceInfluenceCollector` | Core + Unity + Render.Urp |
| `ZeroEngine.HubDecoration.Multiplayer` | Optional bridge (`com.zerogamestudio.zeroengine.multiplayer >= 0.10.0`, `noEngineReferences: true`): `IHubSnapshotTransport`, `HubMultiplayerSyncCoordinator` over `EpochVersionedMirror<HubPresentationSnapshot>` | Core + Multiplayer.Replication |
| `ZeroEngine.HubDecoration.Editor` | SceneView Slot/Track/Zone gizmos, catalog/room validator, non-destructive `ZGS > 工作台` preview panel | Core + Unity + EditorUI |

## Host Integration

1. Author a `HubDecorationCatalogAsset` with `HubDecorationDefinitionAsset` entries (direct prefabs or async Addressables keys, optional `HubSurfaceInfluenceExtension` or game-specific extensions).
2. Add `HubRoomAnchorBinding` to hub rooms or implement `IHubRoomBinding` on an existing room binding component (preserving Prefab GUIDs).
3. Initialize `HubDecorationRuntime.Initialize(catalog, layoutStore, ownershipProvider, assetLoader)` and drive rooms via `HubDecorationSession.ApplyComposition(...)`.
4. For multiplayer hubs, connect `HubMultiplayerSyncCoordinator` to your transport's peer-sync & broadcast callbacks so hosts publish `HubPresentationSnapshot` and guests view it in `HubAuthorityMode.RemoteReadOnly` without touching guest saves; call `EndSession()` on leave to restore the guest's own hub cleanly.

## Verification

- Pure `.NET` fast lane (~2s): `dotnet test com.zerogamestudio.zeroengine.hub-decoration/Tools~/HubDecoration.Tests/HubDecoration.Tests.csproj`
- Unity EditMode tests: `ZeroEngine.HubDecoration.Tests.Editor` (covers Core, Unity Diff session, async fence, Festival bridge, URP dynamic surface-influence baking, and Multiplayer host-to-guest sync + leave-revert).
