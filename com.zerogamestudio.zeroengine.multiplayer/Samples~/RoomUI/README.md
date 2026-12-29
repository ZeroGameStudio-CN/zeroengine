# LocalDirect Room UI sample

This sample is intentionally visual-light: it uses `OnGUI` so it can validate a blank room without importing a UI framework.

## Scene setup

1. Install the pinned FishNet dependency listed in the package root README.
2. Create one GameObject and add `NetworkManager`, `Tugboat`, `FishNetIdentityBridge`, `FishNetConnectionDriver`, `MultiplayerBootstrap`, and `LocalRoomSampleController`.
3. Assign a valid `MultiplayerSessionConfig` to the sample controller. The remaining references resolve from the same GameObject.
4. Put the scene in Build Settings and build a Windows player.
5. Open **Window > ZeroEngine > Multiplayer > Local Launcher**, select the player, and choose **Launch Both**.

`MultiplayerBootstrap` wires the room service as the driver's remote authorizer. The host and client logs each emit `ZEROENGINE_M2_READY` after FishNet authentication, LocalDirect identity admission, and the sample synchronization acknowledgement complete.

`LocalDirect` identities are explicit development identities. They are not suitable for release authorization.

## Optional Presence & UGUI Binders (`ZeroEngine.Multiplayer.UI`)

When `com.zerogamestudio.zeroengine.ui` is installed (`>= 2.10.0` baseline, `>= 2.17.0` for Danmaku, UnreadBadge, and owner-scoped IME/text guards), you can layer prefab-driven Presence binders alongside your lobby or HUD without changing `IMultiplayerLobbyCommandHandler`:

- **`MultiplayerLobbyViewBinder`**: Existing `Bind(viewModel, commands, ...)` remains unchanged. Optionally call `BindPresenceCommands(IMultiplayerLobbyPresenceCommandHandler)` and wire room-code display/copy/input, quick-join, selected-room RTT badge, role-gated empty-slot dropdown (Invite + Host-only Bot seats), and dual focus indicators (`UpdateFocusIndicators`).
- **`MultiplayerPointerOverlayBinder`**: Binds a `PointerPresenceMirror` to pooled non-raycasting (`raycastTarget = false`, `richText = false`) remote cursors over a shared logical `contentRect`, semantic UI target anchors, or `World2D`/`World3D` cameras (behind-camera culled). Uses `IPointerInputSampler` (`LegacyPointerInputSampler` by default, or automatic `InputSystemPointerSampler` when `com.unity.inputsystem` is active). Desktop hardware cursor overrides (`MultiplayerHardwareCursorScope`) are strictly opt-in (`enableHardwareCursorOverride = false` by default).
- **`MultiplayerChatAndDanmakuBinder`**: Binds a `ChatClientStore` to pooled per-row `ChatMessageRowView` items (`richText = false` on untrusted sender & body), per-channel scroll restore, input history, and `ICommunicationPrivilegePolicy` free-text gating (hiding free-text inputs while keeping preset quick-chat active). With `ZeroEngine.UI >= 2.17.0`, optionally bind `DanmakuOverlay` and `UnreadBadgeView` for single-stream deduped Chat+Danmaku delivery, unread badges, IME commit-frame / mobile keyboard submit guards, and coexisting owner-scoped `UITextInputGuard` leases.
- **`MultiplayerAvatarCache`**: Ref-counted LRU Unity `Texture2D` cache wrapping `IPlayerAvatarProvider` with Bot short-circuiting, single-pass bottom-up Y-flip, multi-subscriber request deduplication, `bindingGeneration` staleness guards, and Domain-Reload cleanup.
