#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Presence;
using ZeroEngine.Multiplayer.UI;
using ZeroEngine.UI;
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
using ZeroEngine.UI.Danmaku;
#endif

namespace ZeroEngine.Multiplayer.Tests.UI
{
    public sealed class MultiplayerPresenceUiTests
    {
        #region MultiplayerAvatarCache Tests

        [Test]
        public void AvatarCache_BotMember_ShortCircuitsWithoutCallingProvider()
        {
            var provider = new FakeAvatarProvider("steam");
            Texture2D botPreset = CreateTinyTexture();
            using var cache = new MultiplayerAvatarCache(provider, maxCachedEntries: 4);
            cache.RegisterBotPresetTexture("bot_knight", botPreset);
            try
            {
                var botMember = new RoomMember(
                    new PlatformUser(new PlatformUserId("bot_1"), "Knight Bot"),
                    MemberConnectionPhase.Ready,
                    isHost: false,
                    seatIndex: 1,
                    seatKind: RoomSeatKind.Bot,
                    botProfileId: "bot_knight");

                Task<AvatarTextureHandle> task = cache.AcquireForMemberAsync(botMember, AvatarSize.Medium, CancellationToken.None);
                Assert.That(task.IsCompletedSuccessfully, Is.True);

                using AvatarTextureHandle handle = task.Result;
                Assert.That(provider.CallCount, Is.EqualTo(0), "Bot seats must short-circuit before calling platform avatar provider.");
                Assert.That(handle, Is.Not.Null);
                Assert.That(handle.Texture, Is.SameAs(botPreset));
                Assert.That(handle.OwnsTexture, Is.False);
                Assert.That(cache.GetMetrics().BotShortCircuitCount, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(botPreset);
            }
        }

        [Test]
        public async Task AvatarCache_ConcurrentSubscribers_CancellingFirstKeepsSecondAlive()
        {
            var provider = new FakeAvatarProvider("steam");
            using var cache = new MultiplayerAvatarCache(provider, maxCachedEntries: 4);
            var createdTextures = new List<Texture2D>();
            cache.TextureFactory = _ =>
            {
                Texture2D t = CreateTinyTexture();
                createdTextures.Add(t);
                return t;
            };
            cache.DestroyTextureAction = t =>
            {
                if (t != null) UnityEngine.Object.DestroyImmediate(t);
            };

            try
            {
                var user = new PlatformUserId("76561198000000001");
                using var ctsA = new CancellationTokenSource();
                using var ctsB = new CancellationTokenSource();

                Task<AvatarTextureHandle> taskA = cache.AcquireAsync(user, AvatarSize.Large, ctsA.Token);
                Task<AvatarTextureHandle> taskB = cache.AcquireAsync(user, AvatarSize.Large, ctsB.Token);

                Assert.That(provider.CallCount, Is.EqualTo(1), "Concurrent subscribers for same key must deduplicate into one provider call.");

                // Cancel subscriber A; shared provider token must stay alive for subscriber B.
                ctsA.Cancel();
                Assert.That(taskA.IsCanceled, Is.True);
                Assert.That(provider.LastToken.IsCancellationRequested, Is.False, "Cancelling A must not cancel provider load while B is active.");

                byte[] pixels = CreateRgba2x2(new Color32(255, 0, 0, 255), new Color32(0, 0, 255, 255));
                Assert.That(AvatarImageData.TryCreate(2, 2, pixels, topDownRowOrder: true, out AvatarImageData img, out _), Is.True);
                provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));

                Task finished = await Task.WhenAny(taskB, Task.Delay(TimeSpan.FromSeconds(2)));
                Assert.That(finished, Is.SameAs(taskB));
                using AvatarTextureHandle handleB = await taskB;
                Assert.That(handleB, Is.Not.Null);
                Assert.That(handleB.Texture, Is.Not.Null);
                Assert.That(handleB.OwnsTexture, Is.True);
            }
            finally
            {
                cache.Clear();
                for (int i = 0; i < createdTextures.Count; i++)
                {
                    if (createdTextures[i] != null) UnityEngine.Object.DestroyImmediate(createdTextures[i]);
                }
            }
        }

        [Test]
        public void AvatarCache_AllSubscribersCancel_CancelsProviderLoad()
        {
            var provider = new FakeAvatarProvider("steam");
            using var cache = new MultiplayerAvatarCache(provider, maxCachedEntries: 4);

            var user = new PlatformUserId("76561198000000002");
            using var ctsA = new CancellationTokenSource();
            using var ctsB = new CancellationTokenSource();

            Task<AvatarTextureHandle> taskA = cache.AcquireAsync(user, AvatarSize.Medium, ctsA.Token);
            Task<AvatarTextureHandle> taskB = cache.AcquireAsync(user, AvatarSize.Medium, ctsB.Token);

            ctsA.Cancel();
            Assert.That(provider.LastToken.IsCancellationRequested, Is.False);

            ctsB.Cancel();
            Assert.That(taskA.IsCanceled, Is.True);
            Assert.That(taskB.IsCanceled, Is.True);
            Assert.That(provider.LastToken.IsCancellationRequested, Is.True, "Provider load must cancel once zero subscribers remain.");
        }

        [Test]
        public async Task AvatarCache_StaleBindingGeneration_DiscardsResultWithoutCreatingTexture()
        {
            var provider = new FakeAvatarProvider("steam");
            int factoryCalls = 0;
            using var cache = new MultiplayerAvatarCache(provider, maxCachedEntries: 4);
            cache.TextureFactory = _ =>
            {
                factoryCalls++;
                return CreateTinyTexture();
            };

            int currentGeneration = 1;
            var user = new PlatformUserId("76561198000000003");
            Task<AvatarTextureHandle> task = cache.AcquireAsync(
                user,
                AvatarSize.Small,
                CancellationToken.None,
                expectedBindingGeneration: 1,
                currentGenerationGetter: () => currentGeneration);

            // Card rebound to a different seat before async load finishes.
            currentGeneration = 2;

            byte[] pixels = CreateRgba2x2(new Color32(10, 20, 30, 255), new Color32(40, 50, 60, 255));
            Assert.That(AvatarImageData.TryCreate(2, 2, pixels, topDownRowOrder: false, out AvatarImageData img, out _), Is.True);
            provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));

            Task finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2)));
            Assert.That(finished, Is.SameAs(task));
            Assert.That(await task, Is.Null);
            Assert.That(factoryCalls, Is.EqualTo(0), "Stale load with no live waiters must skip GPU Texture2D allocation.");
            Assert.That(cache.GetMetrics().StaleDiscardedCount, Is.EqualTo(1));
        }

        [Test]
        public void AvatarCache_TopDownRowOrder_FlipsOnceToBottomUp()
        {
            byte[] topDown = CreateRgba2x2(
                topRowColor: new Color32(255, 0, 0, 255),
                bottomRowColor: new Color32(0, 0, 255, 255));
            Assert.That(AvatarImageData.TryCreate(2, 2, topDown, topDownRowOrder: true, out AvatarImageData img, out _), Is.True);

            byte[] normalized = img.CopyRgbaBytes(normalizeBottomUp: true);
            // Row 0 in Unity bottom-up layout must be Blue (original bottom row), Row 1 must be Red (original top row).
            Assert.That(normalized[0], Is.EqualTo(0));
            Assert.That(normalized[1], Is.EqualTo(0));
            Assert.That(normalized[2], Is.EqualTo(255));
            Assert.That(normalized[8], Is.EqualTo(255));
            Assert.That(normalized[9], Is.EqualTo(0));
            Assert.That(normalized[10], Is.EqualTo(0));
        }

        [Test]
        public async Task AvatarCache_LruEviction_ProtectsPinnedRefCountAndNeverDestroysBorrowedTextures()
        {
            var provider = new FakeAvatarProvider("steam");
            var destroyed = new List<Texture2D>();
            var allAllocated = new List<Texture2D>();

            using var cache = new MultiplayerAvatarCache(provider, maxCachedEntries: 2);
            cache.TextureFactory = _ =>
            {
                Texture2D t = CreateTinyTexture();
                allAllocated.Add(t);
                return t;
            };
            cache.DestroyTextureAction = t => destroyed.Add(t);

            Texture2D borrowedTex = CreateTinyTexture();
            try
            {
                byte[] pixels = CreateRgba2x2(new Color32(1, 2, 3, 255), new Color32(4, 5, 6, 255));
                Assert.That(AvatarImageData.TryCreate(2, 2, pixels, topDownRowOrder: false, out AvatarImageData img, out _), Is.True);

                // Load A and keep pinned (RefCount = 1).
                var userA = new PlatformUserId("uA");
                Task<AvatarTextureHandle> tA = cache.AcquireAsync(userA, AvatarSize.Medium, CancellationToken.None);
                provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));
                Assert.That(await Task.WhenAny(tA, Task.Delay(TimeSpan.FromSeconds(2))), Is.SameAs(tA));
                AvatarTextureHandle handleA = await tA;
                Texture2D texA = handleA.Texture;

                // Load B and immediately release (RefCount = 0).
                var userB = new PlatformUserId("uB");
                Task<AvatarTextureHandle> tB = cache.AcquireAsync(userB, AvatarSize.Medium, CancellationToken.None);
                provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));
                Assert.That(await Task.WhenAny(tB, Task.Delay(TimeSpan.FromSeconds(2))), Is.SameAs(tB));
                AvatarTextureHandle handleB = await tB;
                Texture2D texB = handleB.Texture;
                handleB.Dispose();

                // Load C (exceeds maxCachedEntries=2): B must be evicted/destroyed, pinned A must survive!
                var userC = new PlatformUserId("uC");
                Task<AvatarTextureHandle> tC = cache.AcquireAsync(userC, AvatarSize.Medium, CancellationToken.None);
                provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));
                Assert.That(await Task.WhenAny(tC, Task.Delay(TimeSpan.FromSeconds(2))), Is.SameAs(tC));
                (await tC).Dispose();

                Assert.That(destroyed, Has.Member(texB));
                Assert.That(destroyed, Has.No.Member(texA), "LRU eviction must NEVER destroy a texture with RefCount > 0.");

                // Add a borrowed texture and force eviction; borrowed texture must NEVER be passed to Destroy.
                var borrowedKey = new AvatarCacheKey(new UserIdentityKey("steam", new PlatformUserId("borrowed")), string.Empty, AvatarSize.Medium);
                cache.PutBorrowed(borrowedKey, borrowedTex);
                handleA.Dispose();

                // Domain reload reset destroys remaining owned entries, never borrowed.
                MultiplayerAvatarCache.ResetAllInstancesForDomainReload();
                Assert.That(cache.CurrentEntryCount, Is.EqualTo(0));
                Assert.That(destroyed, Has.Member(texA));
                Assert.That(destroyed, Has.No.Member(borrowedTex), "Borrowed textures (OwnsTexture==false) must NEVER be destroyed.");
            }
            finally
            {
                for (int i = 0; i < allAllocated.Count; i++)
                {
                    if (allAllocated[i] != null) UnityEngine.Object.DestroyImmediate(allAllocated[i]);
                }

                UnityEngine.Object.DestroyImmediate(borrowedTex);
            }
        }

        [Test]
        public async Task AvatarCache_AllExistingEntriesPinned_NewLoadDeliversLiveTextureWithoutSelfEviction()
        {
            var provider = new FakeAvatarProvider("steam");
            var destroyed = new List<Texture2D>();
            var allAllocated = new List<Texture2D>();

            // Cache capacity is 1, and the single slot is pinned with RefCount == 1.
            using var cache = new MultiplayerAvatarCache(provider, maxCachedEntries: 1);
            cache.TextureFactory = _ =>
            {
                Texture2D t = CreateTinyTexture();
                allAllocated.Add(t);
                return t;
            };
            cache.DestroyTextureAction = t => destroyed.Add(t);

            try
            {
                byte[] pixels = CreateRgba2x2(new Color32(10, 20, 30, 255), new Color32(40, 50, 60, 255));
                Assert.That(AvatarImageData.TryCreate(2, 2, pixels, topDownRowOrder: false, out AvatarImageData img, out _), Is.True);

                Task<AvatarTextureHandle> tA = cache.AcquireAsync(new PlatformUserId("pinned_A"), AvatarSize.Medium, CancellationToken.None);
                provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));
                Assert.That(await Task.WhenAny(tA, Task.Delay(TimeSpan.FromSeconds(2))), Is.SameAs(tA));
                using AvatarTextureHandle handleA = await tA;
                Assert.That(handleA.Texture, Is.Not.Null);

                // Second load exceeds maxCachedEntries=1 while A is pinned: B MUST NOT self-evict before RentHandle!
                Task<AvatarTextureHandle> tB = cache.AcquireAsync(new PlatformUserId("pinned_B"), AvatarSize.Medium, CancellationToken.None);
                provider.CompleteCurrent(OperationResult<AvatarImageData>.Success(img));
                Assert.That(await Task.WhenAny(tB, Task.Delay(TimeSpan.FromSeconds(2))), Is.SameAs(tB));
                using AvatarTextureHandle handleB = await tB;

                Assert.That(handleB, Is.Not.Null);
                Assert.That(handleB.Texture, Is.Not.Null, "Brand-new load must NEVER self-evict before RentHandle pins RefCount.");
                Assert.That(destroyed, Has.No.Member(handleA.Texture));
                Assert.That(destroyed, Has.No.Member(handleB.Texture));
            }
            finally
            {
                cache.Clear();
                for (int i = 0; i < allAllocated.Count; i++)
                {
                    if (allAllocated[i] != null) UnityEngine.Object.DestroyImmediate(allAllocated[i]);
                }
            }
        }

        #endregion

        #region MultiplayerPointerOverlayBinder & MultiplayerHardwareCursorScope Tests

        [Test]
        public void PointerOverlay_World3D_CullsBehindCameraAndNaNPoints()
        {
            var camGo = new GameObject("PointerCam3D");
            try
            {
                Camera cam = camGo.AddComponent<Camera>();
                cam.orthographic = false;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.identity; // Looking along +Z.

                Assert.That(
                    MultiplayerPointerOverlayBinder.TryProjectWorldPoint(cam, PointerCoordinateSpace.World3D, new Vector3(0f, 0f, 10f), out _),
                    Is.True,
                    "Point directly in front of camera must project.");

                Assert.That(
                    MultiplayerPointerOverlayBinder.TryProjectWorldPoint(cam, PointerCoordinateSpace.World3D, new Vector3(0f, 0f, -5f), out _),
                    Is.False,
                    "Point behind camera (vp.z <= 0.001f) must be culled.");

                Assert.That(
                    MultiplayerPointerOverlayBinder.TryProjectWorldPoint(cam, PointerCoordinateSpace.World3D, new Vector3(float.NaN, 0f, 10f), out _),
                    Is.False,
                    "NaN world coordinate must be rejected.");

                Assert.That(
                    MultiplayerPointerOverlayBinder.TryProjectWorldPoint(cam, PointerCoordinateSpace.World3D, new Vector3(0f, float.PositiveInfinity, 10f), out _),
                    Is.False,
                    "Infinite world coordinate must be rejected.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(camGo);
            }
        }

        [Test]
        public void PointerOverlay_RemoteCursor_EnforcesRaycastTargetFalse_RichTextFalse_PaletteBadge_AndSemanticAnchor()
        {
            var canvasGo = CreateOverlayCanvas(out RectTransform contentRect);
            var anchorGo = new GameObject("SemanticAnchor", typeof(RectTransform));
            anchorGo.transform.SetParent(contentRect, false);
            var anchorRect = (RectTransform)anchorGo.transform;
            anchorRect.anchoredPosition = new Vector2(120f, -60f);
            anchorRect.sizeDelta = new Vector2(80f, 40f);

            try
            {
                var binder = canvasGo.AddComponent<MultiplayerPointerOverlayBinder>();
                var mirror = new PointerPresenceMirror();
                mirror.BeginSession(new SessionId("sess-ui-1"), stateEpoch: 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: 1u);

                var sampler = new LegacyPointerInputSampler();
                binder.SeatDisplayNameResolver = seat => seat == 1 ? "<size=999><b>Evil</b></size>" : "Host";
                binder.Bind(mirror, sampler, contentRect);
                binder.RegisterSemanticTarget(42u, anchorRect);

                // Push normalized pose with semantic target ID 0 first.
                Assert.That(PointerQuantizer.TryQuantizeNormalized(0.5f, out ushort qHalf), Is.True);
                var pose1 = new PointerPoseSample(
                    sequence: 1u,
                    seatIndex: 1,
                    occupancyGeneration: 10ul,
                    gateGeneration: 1u,
                    coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                    inputSource: PointerInputSourceKind.Mouse,
                    quantizedX: qHalf,
                    quantizedY: qHalf);
                Assert.That(mirror.ApplyPose(in pose1, nowSeconds: 1.0), Is.True);

                binder.StepRender(0.016f, 1.016);

                Assert.That(binder.ActiveCursorCount, Is.EqualTo(1));
                Assert.That(binder.TryGetRenderedCursor(1, out RenderedCursorSnapshot snap), Is.True);
                Assert.That(snap.AnyRaycastTargetEnabled, Is.False, "Every cursor graphic must keep raycastTarget = false.");
                Assert.That(snap.DisplayNameRichText, Is.False, "Untrusted player name must keep richText = false.");
                Assert.That(snap.DisplayNameText, Is.EqualTo("<size=999><b>Evil</b></size>"));
                Assert.That(snap.BadgeText, Is.EqualTo("P2"));

                Assert.That(binder.TryGetCursorViewComponents(1, out Graphic icon, out TMP_Text nameTmp, out TMP_Text badgeTmp), Is.True);
                Assert.That(icon.raycastTarget, Is.False);
                Assert.That(nameTmp.raycastTarget, Is.False);
                Assert.That(nameTmp.richText, Is.False);
                Assert.That(badgeTmp.raycastTarget, Is.False);

                // Push pose anchored to semantic target 42 -> cursor snaps to anchor center (120, -60).
                var pose2 = new PointerPoseSample(
                    sequence: 2u,
                    seatIndex: 1,
                    occupancyGeneration: 10ul,
                    gateGeneration: 1u,
                    coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                    inputSource: PointerInputSourceKind.GamepadFocus,
                    quantizedX: 0,
                    quantizedY: 0,
                    quantizedZ: 0,
                    semanticTargetId: 42u);
                Assert.That(mirror.ApplyPose(in pose2, nowSeconds: 1.1), Is.True);
                binder.StepRender(0.016f, 1.116);

                Assert.That(binder.TryGetRenderedCursor(1, out RenderedCursorSnapshot anchoredSnap), Is.True);
                Assert.That(anchoredSnap.LocalPosition.x, Is.EqualTo(120f).Within(1f));
                Assert.That(anchoredSnap.LocalPosition.y, Is.EqualTo(-60f).Within(1f));

                binder.Unbind();
                Assert.That(binder.ActiveCursorCount, Is.EqualTo(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvasGo);
            }
        }

        [Test]
        public void PointerOverlay_LocalFocusLoss_EmitsHideActionOnce()
        {
            var canvasGo = CreateOverlayCanvas(out RectTransform contentRect);
            try
            {
                var binder = canvasGo.AddComponent<MultiplayerPointerOverlayBinder>();
                var mirror = new PointerPresenceMirror();
                mirror.BeginSession(new SessionId("sess-ui-2"), stateEpoch: 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: 1u);

                var sampler = new LegacyPointerInputSampler();
                sampler.SampleOverride = () => PointerInputSample.Active(PointerInputSourceKind.Mouse, new Vector2(100f, 100f));

                var sampledPoses = new List<PointerPoseSample>();
                var sampledActions = new List<PointerActionEvent>();
                binder.LocalPoseSampled += p => sampledPoses.Add(p);
                binder.LocalActionSampled += a => sampledActions.Add(a);

                binder.Bind(mirror, sampler, contentRect);
                binder.SetLocalSeatContext(localSeatIndex: 0, localOccupancyGeneration: 5ul);

                binder.StepLocalSampling(nowSeconds: 1.0);
                Assert.That(sampledPoses.Count, Is.EqualTo(1));

                // Simulate focus loss on sampler -> emits exactly one Hide carrying EffectivePoseSequence.
                sampler.NotifyApplicationFocus(false);
                binder.StepLocalSampling(nowSeconds: 1.05);
                binder.StepLocalSampling(nowSeconds: 1.10);

                Assert.That(sampledActions.Count, Is.EqualTo(1));
                Assert.That(sampledActions[0].ActionKind, Is.EqualTo(PointerActionKind.Hide));
                Assert.That(sampledActions[0].EffectivePoseSequence, Is.EqualTo(sampledPoses[0].Sequence));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvasGo);
            }
        }

        [Test]
        public async Task PointerOverlay_LateHideWatermarkKeepsLiveCursorVisible_AndCancelledStyleLoadDoesNotThrow()
        {
            var canvasGo = CreateOverlayCanvas(out RectTransform contentRect);
            Texture2D tex1 = CreateTinyTexture();
            Texture2D tex2 = CreateTinyTexture();
            Sprite sprite1 = Sprite.Create(tex1, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f));
            Sprite sprite2 = Sprite.Create(tex2, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f));

            try
            {
                var binder = canvasGo.AddComponent<MultiplayerPointerOverlayBinder>();
                var mirror = new PointerPresenceMirror();
                mirror.BeginSession(new SessionId("sess-ui-latehide"), stateEpoch: 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: 1u);

                var pendingLoads = new Dictionary<string, TaskCompletionSource<Sprite>>(StringComparer.Ordinal);
                binder.StyleSpriteLoader = (key, _) =>
                {
                    var tcs = new TaskCompletionSource<Sprite>();
                    pendingLoads[key] = tcs;
                    return tcs.Task;
                };

                binder.Bind(mirror, new LegacyPointerInputSampler(), contentRect);

                // Newer pose seq=101 arrives first -> cursor visible.
                Assert.That(PointerQuantizer.TryQuantizeNormalized(0.5f, out ushort qHalf), Is.True);
                var pose101 = new PointerPoseSample(
                    sequence: 101u,
                    seatIndex: 1,
                    occupancyGeneration: 10ul,
                    gateGeneration: 1u,
                    coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                    inputSource: PointerInputSourceKind.Mouse,
                    quantizedX: qHalf,
                    quantizedY: qHalf);
                Assert.That(mirror.ApplyPose(in pose101, nowSeconds: 1.0), Is.True);
                binder.StepRender(0.016f, 1.016);
                Assert.That(binder.ActiveCursorCount, Is.EqualTo(1));

                // Late Hide referencing older pose watermark seq=100 arrives after seq=101 -> cursor MUST stay visible!
                var lateHide = new PointerActionEvent(
                    actionSequence: 1u,
                    seatIndex: 1,
                    occupancyGeneration: 10ul,
                    gateGeneration: 1u,
                    actionKind: PointerActionKind.Hide,
                    coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                    inputSource: PointerInputSourceKind.Mouse,
                    quantizedX: 0,
                    quantizedY: 0,
                    effectivePoseSequence: 100u);
                Assert.That(mirror.ApplyAction(in lateHide, nowSeconds: 1.05), Is.True);
                Assert.That(binder.ActiveCursorCount, Is.EqualTo(1), "Late Hide(seq=100) after Pose(seq=101) must NOT release live cursor.");

                // Start style v1 load, then supersede with v2 (which cancels & disposes v1 CTS), then complete v1 without ObjectDisposedException.
                var styleV1 = new PointerStyleUpdate(1, 10ul, styleVersion: 1u, styleKey: "style_v1");
                var styleV2 = new PointerStyleUpdate(1, 10ul, styleVersion: 2u, styleKey: "style_v2");
                Assert.That(mirror.ApplyStyle(in styleV1), Is.True);
                Assert.That(mirror.ApplyStyle(in styleV2), Is.True);

                Assert.That(pendingLoads.ContainsKey("style_v1"), Is.True);
                Assert.That(pendingLoads.ContainsKey("style_v2"), Is.True);

                // Resolve v2 first, then resolve cancelled v1 (whose CTS is already disposed) -> v2 sprite must remain and no exception!
                pendingLoads["style_v2"].SetResult(sprite2);
                Assert.DoesNotThrow(() => pendingLoads["style_v1"].SetResult(sprite1));
                await Task.Yield();

                Assert.That(binder.TryGetRenderedCursor(1, out RenderedCursorSnapshot snap), Is.True);
                Assert.That(snap.StyleVersion, Is.EqualTo(2u));
                Assert.That(snap.IconSprite, Is.SameAs(sprite2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(sprite1);
                UnityEngine.Object.DestroyImmediate(sprite2);
                UnityEngine.Object.DestroyImmediate(tex1);
                UnityEngine.Object.DestroyImmediate(tex2);
                UnityEngine.Object.DestroyImmediate(canvasGo);
            }
        }

        [Test]
        public void HardwareCursorScope_DefaultOff_MacOsForceSoftware_AndTeardownOrderSetCursorNullBeforeDestroy()
        {
            Texture2D source = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            Texture2D scaled = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            var callOrder = new List<string>();
            CursorMode capturedMode = CursorMode.Auto;
            Vector2 capturedHotspot = Vector2.zero;

            try
            {
                using var scope = new MultiplayerHardwareCursorScope
                {
                    PlatformProvider = () => RuntimePlatform.OSXPlayer,
                    ScaleTextureFunc = (_, __) => scaled,
                    SetCursorAction = (tex, hotspot, mode) =>
                    {
                        capturedMode = mode;
                        capturedHotspot = hotspot;
                        callOrder.Add(tex == null ? "SetCursor(null)" : "SetCursor(tex)");
                    },
                    DestroyTextureAction = obj =>
                    {
                        if (ReferenceEquals(obj, scaled))
                        {
                            callOrder.Add("Destroy(scaled)");
                        }
                    }
                };

                // Strictly opt-in default OFF.
                Assert.That(scope.IsEnabled, Is.False);
                Assert.That(scope.ApplyCursor(source, new Vector2(4f, 8f), "sword"), Is.False);
                Assert.That(callOrder.Count, Is.EqualTo(0));

                // Opt in -> macOS Retina uses ForceSoftware and proportional hotspot scaling (32 -> 64 doubles hotspot).
                scope.IsEnabled = true;
                scope.TargetCursorSize = 64;
                Assert.That(scope.ApplyCursor(source, new Vector2(4f, 8f), "sword"), Is.True);
                Assert.That(capturedMode, Is.EqualTo(CursorMode.ForceSoftware));
                Assert.That(capturedHotspot.x, Is.EqualTo(8f).Within(0.01f));
                Assert.That(capturedHotspot.y, Is.EqualTo(16f).Within(0.01f));

                // Teardown MUST invoke SetCursor(null) strictly BEFORE Destroy(scaled).
                scope.RestoreSystemCursor();
                Assert.That(callOrder, Is.EqualTo(new[] { "SetCursor(tex)", "SetCursor(null)", "Destroy(scaled)" }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
                UnityEngine.Object.DestroyImmediate(scaled);
            }
        }

        #endregion

        #region MultiplayerChatAndDanmakuBinder Tests

        [Test]
        public void ChatBinder_RendersPooledRowsWithRichTextFalseOnUntrustedSenderAndBody()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out _, out _, out _);
            try
            {
                var store = new ChatClientStore();
                binder.Bind(store);
                binder.SetPanelOpen(true);

                var envelope = new ChatEnvelope(
                    messageId: 1ul,
                    stateEpoch: 1u,
                    senderSeatIndex: 1,
                    senderDisplayName: "<color=red>EvilName</color>",
                    channel: ChatChannelKind.Room,
                    messageKind: ChatMessageKind.FreeText,
                    contentOrKey: "<size=500><b>Injection</b></size>");

                Assert.That(store.TryIngest(in envelope, out bool toChat, out _), Is.True);
                Assert.That(toChat, Is.True);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(1));
                Assert.That(binder.TryGetRenderedRow(0, out ChatMessageRowView row), Is.True);

                Assert.That(row.SenderNameLabel.richText, Is.False);
                Assert.That(row.BodyLabel.richText, Is.False);
                Assert.That(row.SenderNameLabel.text, Is.EqualTo("<color=red>EvilName</color>"));
                Assert.That(row.BodyLabel.text, Is.EqualTo("<size=500><b>Injection</b></size>"));
                Assert.That(row.MetaLabel.text, Is.EqualTo("[P2]"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChatBinder_FailClosedPrivilegePolicy_HidesFreeTextInputAndAllowsPresets()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out GameObject freeTextRoot, out GameObject presetRoot, out GameObject noticeRoot);
            try
            {
                var store = new ChatClientStore();
                var policy = ConfigurableCommunicationPrivilegePolicy.CreateFailClosed();
                var user = new UserIdentityKey("console", new PlatformUserId("player_1"));

                var sentRequests = new List<ChatSendRequest>();
                binder.SendRequested += req => sentRequests.Add(req);
                binder.Bind(store, privilegePolicy: policy, localUser: user);

                Assert.That(binder.CanSendFreeText, Is.False);
                Assert.That(freeTextRoot.activeSelf, Is.False, "Free-text input must be hidden under fail-closed privilege policy.");
                Assert.That(presetRoot.activeSelf, Is.True, "Preset quick-chat bar must remain visible.");
                Assert.That(noticeRoot.activeSelf, Is.True);

                Assert.That(binder.SubmitFreeText("Blocked text"), Is.False);
                Assert.That(sentRequests.Count, Is.EqualTo(0));

                Assert.That(binder.SubmitPreset(presetId: 7, fallbackLabel: "Good luck!"), Is.True);
                Assert.That(sentRequests.Count, Is.EqualTo(1));
                Assert.That(sentRequests[0].MessageKind, Is.EqualTo(ChatMessageKind.PresetEmote));
                Assert.That(sentRequests[0].PresetId, Is.EqualTo(7));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChatBinder_ChannelSwitchPersistsScrollPosition_AndInputHistoryMovesCaretToEnd()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out ScrollRect scrollRect, out TMP_InputField inputField, out _, out _, out _);
            try
            {
                var store = new ChatClientStore();
                binder.Bind(store);
                binder.SendRequested += _ => { };
                binder.SetPanelOpen(true);

                // Switch to Room, scroll to 0.42, switch to Team, scroll to 0.78, switch back to Room.
                binder.SwitchChannel(ChatChannelKind.Room);
                scrollRect.verticalNormalizedPosition = 0.42f;
                binder.SwitchChannel(ChatChannelKind.Team);
                scrollRect.verticalNormalizedPosition = 0.78f;
                binder.SwitchChannel(ChatChannelKind.Room);

                Assert.That(scrollRect.verticalNormalizedPosition, Is.EqualTo(0.42f).Within(0.01f));
                Assert.That(binder.GetSavedScrollPosition(ChatChannelKind.Team), Is.EqualTo(0.78f).Within(0.01f));

                // Input history Up/Down moves caret to end of restored entry.
                Assert.That(binder.SubmitFreeText("first message"), Is.True);
                Assert.That(binder.SubmitFreeText("second"), Is.True);

                Assert.That(binder.NavigateHistoryUp(), Is.True);
                Assert.That(inputField.text, Is.EqualTo("second"));
                Assert.That(inputField.selectionStringAnchorPosition, Is.EqualTo("second".Length));
                Assert.That(inputField.selectionStringFocusPosition, Is.EqualTo("second".Length));

                Assert.That(binder.NavigateHistoryUp(), Is.True);
                Assert.That(inputField.text, Is.EqualTo("first message"));
                Assert.That(inputField.selectionStringAnchorPosition, Is.EqualTo("first message".Length));
                Assert.That(inputField.selectionStringFocusPosition, Is.EqualTo("first message".Length));

                Assert.That(binder.NavigateHistoryDown(), Is.True);
                Assert.That(inputField.text, Is.EqualTo("second"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChatBinder_OfflineFallback_SanitizesBodyAndDisplayName()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out _, out _, out _);
            try
            {
                var store = new ChatClientStore();
                binder.Bind(store, localDisplayName: "Bob\u202E\u0007Name");
                binder.SetPanelOpen(true);

                // Offline mode (SendRequested == null): Bidi overrides, C0 controls, and newlines must be sanitized.
                Assert.That(binder.SubmitFreeText("Hello\u202E\u0007\nWorld", mirrorToDanmaku: false), Is.True);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(1));
                Assert.That(binder.TryGetRenderedRow(0, out ChatMessageRowView row), Is.True);
                Assert.That(row.BodyLabel.text, Is.EqualTo(ChatTextSanitizer.SanitizeBody("Hello\u202E\u0007\nWorld", store.Policy)));
                Assert.That(row.BodyLabel.text.IndexOf('\u202E'), Is.LessThan(0));
                Assert.That(row.BodyLabel.text.IndexOf('\u0007'), Is.LessThan(0));
                Assert.That(row.SenderNameLabel.text.IndexOf('\u202E'), Is.LessThan(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChatBinder_ClearAllAndClearChannel_RemoveStaleRenderedRowsAcrossActiveAndAllTabs()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out _, out _, out _);
            try
            {
                var store = new ChatClientStore();
                store.SetLocalSeatIndex(0);
                binder.Bind(store);
                binder.SetPanelOpen(true);

                var roomEnv = new ChatEnvelope(1ul, 1u, 1, "Alice", ChatChannelKind.Room, ChatMessageKind.FreeText, "Room hello");
                var teamEnv = new ChatEnvelope(2ul, 1u, 2, "Bob", ChatChannelKind.Team, ChatMessageKind.FreeText, "Team hello");
                Assert.That(store.TryIngest(in roomEnv, out _, out _), Is.True);
                Assert.That(store.TryIngest(in teamEnv, out _, out _), Is.True);

                // Viewing Room channel: ClearChannel(Room) immediately drops rendered rows to 0.
                binder.SwitchChannel(ChatChannelKind.Room);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(1));
                store.ClearChannel(ChatChannelKind.Room);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(0));

                // Re-ingest Room message and view All channel: ClearChannel(Room) removes Room row while keeping Team row.
                var roomEnv2 = new ChatEnvelope(3ul, 1u, 1, "Alice", ChatChannelKind.Room, ChatMessageKind.FreeText, "Room again");
                Assert.That(store.TryIngest(in roomEnv2, out _, out _), Is.True);
                binder.SwitchChannel(ChatChannelKind.All);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(2));

                store.ClearChannel(ChatChannelKind.Room);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(1));
                Assert.That(binder.TryGetRenderedRow(0, out ChatMessageRowView remainingRow), Is.True);
                Assert.That(remainingRow.BoundChannel, Is.EqualTo(ChatChannelKind.Team));

                // ClearAll clears every remaining rendered row immediately.
                store.ClearAll();
                Assert.That(binder.RenderedRowCount, Is.EqualTo(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
        [Test]
        public void ChatBinder_SingleFeedDeliversOnceToChatAndOnceToDanmaku_AndOfflineFallbackWorks()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out _, out _, out _);
            var overlay = DanmakuOverlay.CreateStandalone();
            overlay.WidthMeasurerOverride = _ => 120f;
            var overlayRect = (RectTransform)overlay.transform;
            overlayRect.sizeDelta = new Vector2(1280f, 720f);

            try
            {
                var store = new ChatClientStore();
                store.SetLocalSeatIndex(0);
                binder.Bind(store);
                binder.BindDanmakuOverlay(overlay);
                binder.SetPanelOpen(true);

                // Ingest same (Epoch=1, MessageId=10) twice with MirrorToDanmaku -> must appear ONCE in Chat and ONCE in Danmaku.
                var env = new ChatEnvelope(
                    messageId: 10ul,
                    stateEpoch: 1u,
                    senderSeatIndex: 1,
                    senderDisplayName: "Alice",
                    channel: ChatChannelKind.Room,
                    messageKind: ChatMessageKind.FreeText,
                    contentOrKey: "Hello Danmaku!",
                    deliveryFlags: ChatDeliveryFlags.MirrorToDanmaku);

                Assert.That(store.TryIngest(in env, out bool firstChat, out bool firstDanmaku), Is.True);
                Assert.That(firstChat, Is.True);
                Assert.That(firstDanmaku, Is.True);

                Assert.That(store.TryIngest(in env, out bool dupChat, out bool dupDanmaku), Is.False);
                Assert.That(dupChat, Is.False);
                Assert.That(dupDanmaku, Is.False);

                Assert.That(binder.RenderedRowCount, Is.EqualTo(1));
                Assert.That(overlay.ActiveCount, Is.EqualTo(1));

                // Offline local fallback (SendRequested == null) still feeds single Chat + Danmaku pipeline cleanly.
                Assert.That(binder.SubmitFreeText("Local offline test", mirrorToDanmaku: true), Is.True);
                Assert.That(binder.RenderedRowCount, Is.EqualTo(2));
                Assert.That(overlay.ActiveCount, Is.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(overlay.gameObject);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChatBinder_UnreadBadge_TracksUnreadAndSuppressesWhilePanelOpen()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out _, out _, out _);
            var badgeGo = new GameObject("UnreadBadge", typeof(RectTransform), typeof(CanvasGroup));
            badgeGo.transform.SetParent(root.transform, false);
            var badge = badgeGo.AddComponent<UnreadBadgeView>();

            try
            {
                var store = new ChatClientStore();
                store.SetLocalSeatIndex(0);
                binder.Bind(store);
                binder.BindUnreadBadge(badge);
                binder.SetPanelOpen(false);

                var remoteMsg = new ChatEnvelope(
                    messageId: 1ul,
                    stateEpoch: 1u,
                    senderSeatIndex: 1,
                    senderDisplayName: "Bob",
                    channel: ChatChannelKind.Room,
                    messageKind: ChatMessageKind.FreeText,
                    contentOrKey: "Ping!");
                store.TryIngest(in remoteMsg, out _, out _);

                Assert.That(badge.Count, Is.EqualTo(1));
                Assert.That(badge.IsSuppressed, Is.False);
                Assert.That(badge.IsVisible, Is.True);

                // Opening panel marks channel read and suppresses badge.
                binder.SetPanelOpen(true);
                Assert.That(badge.IsSuppressed, Is.True);
                Assert.That(badge.Count, Is.EqualTo(0));
                Assert.That(badge.IsVisible, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ChatBinder_ImeCommitFrameAndMobileKeyboardGuards_SuppressAccidentalAndDuplicateSubmits()
        {
            var root = CreateChatRig(out MultiplayerChatAndDanmakuBinder binder, out _, out _, out _, out _, out _);
            try
            {
                var store = new ChatClientStore();
                var sent = new List<ChatSendRequest>();
                binder.SendRequested += r => sent.Add(r);
                binder.Bind(store);

                // Frame 10: actively composing IME; Frame 11: composition clears (commit frame) -> Enter MUST NOT submit!
                binder.SubmitGuard.BeginEditSession();
                binder.ObserveImeComposition("ni", frameCount: 10);
                binder.ObserveImeComposition(string.Empty, frameCount: 11);

                Assert.That(
                    binder.TrySubmitFromInput("你好", TextInputEndReason.SubmitKey, frameCount: 11, monotonicSeconds: 1.0),
                    Is.False,
                    "IME candidate-selection Enter on commit frame must NOT submit chat.");
                Assert.That(sent.Count, Is.EqualTo(0));

                // Frame 12: subsequent Enter commits cleanly.
                Assert.That(
                    binder.TrySubmitFromInput("你好", TextInputEndReason.SubmitKey, frameCount: 12, monotonicSeconds: 1.1),
                    Is.True);
                Assert.That(sent.Count, Is.EqualTo(1));

                // Mobile keyboard Canceled suppresses submission.
                binder.SubmitGuard.BeginEditSession();
                Assert.That(
                    binder.TrySubmitFromInput("draft", TextInputEndReason.KeyboardCanceled, frameCount: 20, monotonicSeconds: 2.0),
                    Is.False);
                Assert.That(sent.Count, Is.EqualTo(1));

                // Mobile keyboard Done followed immediately by SubmitKey deduplicates to ONE send.
                binder.SubmitGuard.BeginEditSession();
                Assert.That(
                    binder.TrySubmitFromInput("mobile hi", TextInputEndReason.KeyboardDone, frameCount: 30, monotonicSeconds: 3.0),
                    Is.True);
                Assert.That(
                    binder.TrySubmitFromInput("mobile hi", TextInputEndReason.SubmitKey, frameCount: 31, monotonicSeconds: 3.02),
                    Is.False,
                    "Duplicate mobile Done + SubmitKey pair must deduplicate to a single submission.");
                Assert.That(sent.Count, Is.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void CoexistingLobbyAndChatBinders_LobbyUnbindDoesNotStealChatTextInputLock()
        {
            var esGo = new GameObject("SharedEventSystem", typeof(EventSystem));
            var eventSystem = esGo.GetComponent<EventSystem>();
            eventSystem.sendNavigationEvents = true;

            var lobbyGo = new GameObject("LobbyBinder");
            var chatRoot = CreateChatRig(out MultiplayerChatAndDanmakuBinder chatBinder, out _, out _, out _, out _, out _);

            try
            {
                var lobbyBinder = lobbyGo.AddComponent<MultiplayerLobbyViewBinder>();
                var vm = new MultiplayerLobbyViewModel(new MinimalSettings());
                lobbyBinder.Bind(vm, commands: null, textResolver: null, eventSystem: eventSystem);

                var store = new ChatClientStore();
                chatBinder.Bind(store, eventSystem: eventSystem);
                chatBinder.SetPanelOpen(true);

                // Chat acquires owner-scoped navigation hold.
                chatBinder.AcquireTextInputFocusLock();
                Assert.That(eventSystem.sendNavigationEvents, Is.False);
                Assert.That(UITextInputGuard.GetActiveScopeCount(eventSystem), Is.GreaterThanOrEqualTo(1));

                // Lobby unbinding must NOT unlock navigation while Chat holds its scope!
                lobbyBinder.Unbind();
                Assert.That(eventSystem.sendNavigationEvents, Is.False, "LobbyViewBinder.Unbind must never steal ChatBinder's UITextInputGuard lock.");
                Assert.That(UITextInputGuard.GetActiveScopeCount(eventSystem), Is.GreaterThanOrEqualTo(1));

                // Unbinding Chat restores navigation cleanly.
                chatBinder.Unbind();
                Assert.That(eventSystem.sendNavigationEvents, Is.True);
                Assert.That(UITextInputGuard.GetActiveScopeCount(eventSystem), Is.EqualTo(0));
            }
            finally
            {
                UITextInputGuard.Release(eventSystem);
                UnityEngine.Object.DestroyImmediate(chatRoot);
                UnityEngine.Object.DestroyImmediate(lobbyGo);
                UnityEngine.Object.DestroyImmediate(esGo);
            }
        }

        [Test]
        public void ChatBinder_PrivilegeRevocationOrSystemChannelWhileFocused_ReleasesTextInputLock()
        {
            var esGo = new GameObject("PrivRevokeES", typeof(EventSystem));
            var eventSystem = esGo.GetComponent<EventSystem>();
            eventSystem.sendNavigationEvents = true;
            var chatRoot = CreateChatRig(out MultiplayerChatAndDanmakuBinder chatBinder, out _, out _, out _, out _, out _);

            try
            {
                var store = new ChatClientStore();
                var user = new UserIdentityKey("steam", new PlatformUserId("u1"));
                var permissive = ConfigurableCommunicationPrivilegePolicy.CreatePermissive();
                chatBinder.Bind(store, privilegePolicy: permissive, localUser: user, eventSystem: eventSystem);
                chatBinder.SetPanelOpen(true);

                // Focus lock held -> navigation disabled.
                chatBinder.AcquireTextInputFocusLock();
                Assert.That(chatBinder.HasActiveTextInputScope, Is.True);
                Assert.That(eventSystem.sendNavigationEvents, Is.False);

                // Switching to System channel (CanSendFreeText == false) immediately releases text-input lock.
                chatBinder.SwitchChannel(ChatChannelKind.System);
                Assert.That(chatBinder.HasActiveTextInputScope, Is.False);
                Assert.That(eventSystem.sendNavigationEvents, Is.True);

                // Switch back to Room, re-acquire focus lock, then revoke free-text privilege mid-focus.
                chatBinder.SwitchChannel(ChatChannelKind.Room);
                chatBinder.AcquireTextInputFocusLock();
                Assert.That(eventSystem.sendNavigationEvents, Is.False);

                chatBinder.SetCommunicationPrivilege(ConfigurableCommunicationPrivilegePolicy.CreateFailClosed(), user);
                Assert.That(chatBinder.HasActiveTextInputScope, Is.False);
                Assert.That(eventSystem.sendNavigationEvents, Is.True, "Revoking free-text privilege while focused must release UITextInputGuard lock.");
            }
            finally
            {
                UITextInputGuard.Release(eventSystem);
                UnityEngine.Object.DestroyImmediate(chatRoot);
                UnityEngine.Object.DestroyImmediate(esGo);
            }
        }
#endif

        #endregion

        #region MultiplayerLobbyViewBinder Compat & Presence Tests

        [Test]
        public void LobbyViewBinder_LegacyCommandHandler_RemainsCompatible_AndPresenceExtensionsWork()
        {
            var root = new GameObject("LobbyPresenceRoot", typeof(RectTransform));
            var codeDisplayGo = new GameObject("RoomCodeDisplay", typeof(RectTransform), typeof(TextMeshProUGUI));
            codeDisplayGo.transform.SetParent(root.transform, false);
            var copyBtnGo = new GameObject("CopyCodeBtn", typeof(RectTransform), typeof(Button));
            copyBtnGo.transform.SetParent(root.transform, false);
            var codeInputGo = new GameObject("RoomCodeInput", typeof(RectTransform), typeof(TMP_InputField));
            codeInputGo.transform.SetParent(root.transform, false);
            var joinCodeBtnGo = new GameObject("JoinCodeBtn", typeof(RectTransform), typeof(Button));
            joinCodeBtnGo.transform.SetParent(root.transform, false);
            var quickJoinBtnGo = new GameObject("QuickJoinBtn", typeof(RectTransform), typeof(Button));
            quickJoinBtnGo.transform.SetParent(root.transform, false);
            var latencyTextGo = new GameObject("LatencyText", typeof(RectTransform), typeof(TextMeshProUGUI));
            latencyTextGo.transform.SetParent(root.transform, false);
            var dropdownGo = new GameObject("EmptySlotDropdown", typeof(RectTransform), typeof(TMP_Dropdown));
            dropdownGo.transform.SetParent(root.transform, false);
            var dropdownPlaceholderGo = new GameObject("Placeholder", typeof(RectTransform), typeof(TextMeshProUGUI));
            dropdownPlaceholderGo.transform.SetParent(dropdownGo.transform, false);
            dropdownGo.GetComponent<TMP_Dropdown>().placeholder = dropdownPlaceholderGo.GetComponent<Graphic>();
            var localFocusGo = new GameObject("LocalFocus");
            localFocusGo.transform.SetParent(root.transform, false);
            var remoteFocusGo = new GameObject("RemoteFocus");
            remoteFocusGo.transform.SetParent(root.transform, false);

            try
            {
                var binder = root.AddComponent<MultiplayerLobbyViewBinder>();
                var legacyHandler = new LegacyOnlyLobbyHandler();
                var presenceHandler = new SpyLobbyPresenceHandler();
                var vm = new MultiplayerLobbyViewModel(new MinimalSettings());

                string copiedCode = null;
                binder.ClipboardCopyAction = s => copiedCode = s;
                binder.ConfigurePresenceControls(
                    targetRoomCodeDisplayText: codeDisplayGo.GetComponent<TMP_Text>(),
                    targetCopyRoomCodeButton: copyBtnGo.GetComponent<Button>(),
                    targetRoomCodeInput: codeInputGo.GetComponent<TMP_InputField>(),
                    targetJoinByCodeButton: joinCodeBtnGo.GetComponent<Button>(),
                    targetQuickJoinButton: quickJoinBtnGo.GetComponent<Button>(),
                    targetSelectedRoomLatencyText: latencyTextGo.GetComponent<TMP_Text>(),
                    targetEmptySlotDropdown: dropdownGo.GetComponent<TMP_Dropdown>(),
                    targetLocalWatchingIndicator: localFocusGo,
                    targetRemoteWatchingIndicator: remoteFocusGo);

                // Legacy Bind signature works unchanged with legacy-only handler.
                binder.Bind(vm, legacyHandler);
                binder.BindPresenceCommands(presenceHandler);

                // Latency formatting helper.
                Assert.That(MultiplayerLobbyViewBinder.FormatLatencyBadge(RoomLatencyEstimate.Unknown(new RoomId("r0"))), Is.EqualTo("--"));
                var localEst = RoomLatencyEstimate.Create(new RoomId("r1"), default, default, LatencyRouteKind.Loopback, 0, 100L);
                Assert.That(MultiplayerLobbyViewBinder.FormatLatencyBadge(localEst), Is.EqualTo("Local"));
                var goodEst = RoomLatencyEstimate.Create(new RoomId("r2"), default, default, LatencyRouteKind.Direct, 34, 100L);
                Assert.That(MultiplayerLobbyViewBinder.FormatLatencyBadge(goodEst), Is.EqualTo("34 ms"));

                // Browse mode: QuickJoin + JoinByCode + Latency display.
                var hostUser = new PlatformUser(new PlatformUserId("host_1"), "Host");
                vm.ApplySnapshot(new MultiplayerSessionSnapshot(
                    SessionPhase.Idle,
                    null,
                    hostUser,
                    false,
                    false,
                    RetryOperationKind.None,
                    OperationResult.Success(),
                    TimeSpan.Zero));
                vm.ApplyRoomListings(new[]
                {
                    new RoomListing(
                        new RoomId("room_fast"),
                        hostUser,
                        memberCount: 1,
                        maxMembers: 4,
                        isLocked: false,
                        roomCode: "ABCD-2345",
                        latency: goodEst,
                        createdAtUnixMs: 1000L,
                        topology: SessionTopology.ListenHost,
                        botCount: 0)
                });

                Assert.That(latencyTextGo.GetComponent<TMP_Text>().text, Is.EqualTo("34 ms"));
                Assert.That(quickJoinBtnGo.GetComponent<Button>().interactable, Is.True);
                quickJoinBtnGo.GetComponent<Button>().onClick.Invoke();
                Assert.That(presenceHandler.QuickJoinedRoomId, Is.EqualTo(new RoomId("room_fast")));

                vm.SetRoomCodeInput("ABCD-2345");
                Assert.That(joinCodeBtnGo.GetComponent<Button>().interactable, Is.True);
                joinCodeBtnGo.GetComponent<Button>().onClick.Invoke();
                Assert.That(presenceHandler.JoinedRoomCode, Is.EqualTo("ABCD-2345"));

                // In-room Host: RoomCode display/copy + EmptySlotDropdown resets to -1 after every selection.
                var room = new RoomSnapshot(
                    new RoomId("room_host"),
                    hostUser.Id,
                    new[]
                    {
                        new RoomMember(hostUser, MemberConnectionPhase.Ready, isHost: true, seatIndex: 0)
                    },
                    maxMembers: 4,
                    visibility: RoomVisibility.FriendsOnly,
                    isJoinable: true,
                    productId: "test",
                    protocolVersion: "1",
                    gameProtocolVersion: "1",
                    contentRevision: "1",
                    buildVersion: "1",
                    gameRoomId: "room_host",
                    sessionId: new SessionId("sess-1"),
                    sessionGeneration: 1L,
                    phase: SessionPhase.InRoom,
                    hasStarted: false,
                    connectionAddress: "127.0.0.1:7777",
                    passwordAccess: default,
                    metadata: new RoomSnapshotMetadata("WXYZ-6789"));

                vm.ApplySnapshot(new MultiplayerSessionSnapshot(
                    SessionPhase.InRoom,
                    room,
                    hostUser,
                    false,
                    false,
                    RetryOperationKind.None,
                    OperationResult.Success(),
                    TimeSpan.Zero));

                TMP_Text codeText = codeDisplayGo.GetComponent<TMP_Text>();
                Assert.That(codeText.richText, Is.False);
                Assert.That(codeText.text, Is.EqualTo("WXYZ-6789"));
                copyBtnGo.GetComponent<Button>().onClick.Invoke();
                Assert.That(copiedCode, Is.EqualTo("WXYZ-6789"));

                // EmptySlotDropdown: option 0 = Invite, option 1 = Add Bot; value must reset to -1 after each select!
                TMP_Dropdown dropdown = dropdownGo.GetComponent<TMP_Dropdown>();
                Assert.That(dropdown.options.Count, Is.EqualTo(2));
                Assert.That(dropdown.value, Is.EqualTo(-1));

                dropdown.value = 0;
                Assert.That(legacyHandler.InviteCalls, Is.EqualTo(1));
                Assert.That(dropdown.value, Is.EqualTo(-1), "EmptySlotDropdown must reset to -1 so option 0 can be picked again.");

                dropdown.value = 0;
                Assert.That(legacyHandler.InviteCalls, Is.EqualTo(2));

                dropdown.value = 1;
                Assert.That(presenceHandler.AddedBotProfileId, Is.EqualTo("bot_default"));
                Assert.That(dropdown.value, Is.EqualTo(-1));

                // Dual focus indicators distinguish local watcher vs remote watcher count (excluding self).
                var focusRegistry = new SeatFocusRegistry();
                focusRegistry.BeginSession(new SessionId("sess-1"), 1u);
                focusRegistry.OnSeatBound(0, 1ul);
                focusRegistry.OnSeatBound(1, 2ul);
                focusRegistry.OnSeatBound(2, 3ul);

                // Case 1: ONLY local Seat 0 watches Seat 1 -> local ON, remote MUST stay OFF!
                Assert.That(focusRegistry.TrySetFocus(0, 1ul, 1, 2ul, out _), Is.True);
                binder.UpdateFocusIndicators(focusRegistry, localSeatIndex: 0, inspectedSeatIndex: 1);
                Assert.That(localFocusGo.activeSelf, Is.True);
                Assert.That(remoteFocusGo.activeSelf, Is.False, "Local player watching target must NOT light up remoteWatchingIndicator.");

                // Case 2: Remote Seat 2 ALSO watches Seat 1 -> BOTH local and remote ON.
                Assert.That(focusRegistry.TrySetFocus(2, 3ul, 1, 2ul, out _), Is.True);
                binder.UpdateFocusIndicators(focusRegistry, localSeatIndex: 0, inspectedSeatIndex: 1);
                Assert.That(localFocusGo.activeSelf, Is.True);
                Assert.That(remoteFocusGo.activeSelf, Is.True);

                // Case 3: Local Seat 0 clears focus while Seat 2 still watches Seat 1 -> local OFF, remote ON.
                Assert.That(focusRegistry.ClearFocus(0, 1ul), Is.True);
                binder.UpdateFocusIndicators(focusRegistry, localSeatIndex: 0, inspectedSeatIndex: 1);
                Assert.That(localFocusGo.activeSelf, Is.False);
                Assert.That(remoteFocusGo.activeSelf, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        #endregion

        #region Test Helpers

        private static GameObject CreateOverlayCanvas(out RectTransform contentRect)
        {
            var canvasGo = new GameObject("TestOverlayCanvas", typeof(RectTransform), typeof(Canvas));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            contentRect = (RectTransform)canvasGo.transform;
            contentRect.sizeDelta = new Vector2(1000f, 600f);
            return canvasGo;
        }

        private static GameObject CreateChatRig(
            out MultiplayerChatAndDanmakuBinder binder,
            out ScrollRect scrollRect,
            out TMP_InputField inputField,
            out GameObject freeTextRoot,
            out GameObject presetRoot,
            out GameObject noticeRoot)
        {
            var root = new GameObject("ChatRig", typeof(RectTransform));
            var panel = new GameObject("Panel", typeof(RectTransform));
            panel.transform.SetParent(root.transform, false);

            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(panel.transform, false);
            var scrollRectTransform = (RectTransform)scrollGo.transform;
            scrollRectTransform.sizeDelta = new Vector2(400f, 200f);
            scrollRect = scrollGo.GetComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.viewport = scrollRectTransform;

            var contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(scrollGo.transform, false);
            var contentRect = (RectTransform)contentGo.transform;
            contentRect.sizeDelta = new Vector2(400f, 1000f);
            scrollRect.content = contentRect;

            freeTextRoot = new GameObject("FreeTextRoot", typeof(RectTransform));
            freeTextRoot.transform.SetParent(panel.transform, false);

            var inputGo = new GameObject("InputField", typeof(RectTransform), typeof(TMP_InputField));
            inputGo.transform.SetParent(freeTextRoot.transform, false);
            var inputTextGo = new GameObject("InputText", typeof(RectTransform), typeof(TextMeshProUGUI));
            inputTextGo.transform.SetParent(inputGo.transform, false);
            inputField = inputGo.GetComponent<TMP_InputField>();
            inputField.textComponent = inputTextGo.GetComponent<TMP_Text>();

            var sendBtnGo = new GameObject("SendBtn", typeof(RectTransform), typeof(Button));
            sendBtnGo.transform.SetParent(freeTextRoot.transform, false);
            var sendBtn = sendBtnGo.GetComponent<Button>();

            presetRoot = new GameObject("PresetQuickBar", typeof(RectTransform));
            presetRoot.transform.SetParent(panel.transform, false);

            noticeRoot = new GameObject("RestrictedNotice", typeof(RectTransform));
            noticeRoot.transform.SetParent(panel.transform, false);

            binder = root.AddComponent<MultiplayerChatAndDanmakuBinder>();
            binder.ConfigureControls(
                panelRoot: panel,
                scrollRect: scrollRect,
                listContent: contentRect,
                chatInputField: inputField,
                chatSendButton: sendBtn,
                freeTextRoot: freeTextRoot,
                presetBarRoot: presetRoot,
                restrictedNotice: noticeRoot);
            return root;
        }

        private static Texture2D CreateTinyTexture()
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            tex.Apply(false, false);
            return tex;
        }

        private static byte[] CreateRgba2x2(Color32 topRowColor, Color32 bottomRowColor)
        {
            return new byte[]
            {
                topRowColor.r, topRowColor.g, topRowColor.b, topRowColor.a,
                topRowColor.r, topRowColor.g, topRowColor.b, topRowColor.a,
                bottomRowColor.r, bottomRowColor.g, bottomRowColor.b, bottomRowColor.a,
                bottomRowColor.r, bottomRowColor.g, bottomRowColor.b, bottomRowColor.a
            };
        }

        private sealed class FakeAvatarProvider : IPlayerAvatarProvider
        {
            private TaskCompletionSource<OperationResult<AvatarImageData>> _pending;

            public FakeAvatarProvider(string providerId)
            {
                ProviderId = providerId;
            }

            public string ProviderId { get; }
            public int CallCount { get; private set; }
            public CancellationToken LastToken { get; private set; }

            public Task<OperationResult<AvatarImageData>> GetAvatarAsync(
                PlatformUserId userId,
                AvatarSize size,
                CancellationToken cancellationToken)
            {
                CallCount++;
                LastToken = cancellationToken;
                _pending = new TaskCompletionSource<OperationResult<AvatarImageData>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                if (cancellationToken.CanBeCanceled)
                {
                    cancellationToken.Register(() => _pending.TrySetCanceled(cancellationToken));
                }

                return _pending.Task;
            }

            public void CompleteCurrent(OperationResult<AvatarImageData> result)
            {
                _pending?.TrySetResult(result);
            }
        }

        private sealed class LegacyOnlyLobbyHandler : IMultiplayerLobbyCommandHandler
        {
            public int InviteCalls { get; private set; }
            public void OnCreateRoom(string password) { }
            public void OnContinueRoom(string password) { }
            public void OnRefreshRooms() { }
            public void OnJoinRoom(RoomId roomId, string password) { }
            public void OnOpenInviteOverlay() => InviteCalls++;
            public void OnToggleReady(bool targetReady) { }
            public void OnStartSession() { }
            public void OnRequestRematch() { }
            public void OnAcceptInvite(RoomId roomId) { }
            public void OnDeclineInvite(RoomId roomId) { }
            public void OnLeaveRoom() { }
            public void OnCloseLobby() { }
        }

        private sealed class SpyLobbyPresenceHandler : IMultiplayerLobbyPresenceCommandHandler
        {
            public string JoinedRoomCode { get; private set; }
            public RoomId QuickJoinedRoomId { get; private set; }
            public KickTargetDescriptor KickedTarget { get; private set; }
            public string AddedBotProfileId { get; private set; }
            public int RemovedBotSeat { get; private set; } = -1;
            public int FocusTargetSeat { get; private set; } = -1;

            public void OnJoinByRoomCode(string roomCode, string password) => JoinedRoomCode = roomCode;
            public void OnQuickJoin(RoomId bestRoomId, string password) => QuickJoinedRoomId = bestRoomId;
            public void OnKickSeat(KickTargetDescriptor target) => KickedTarget = target;
            public void OnAddBotSeat(string botProfileId) => AddedBotProfileId = botProfileId;
            public void OnRemoveBotSeat(int seatIndex, ulong expectedOccupancyGeneration) => RemovedBotSeat = seatIndex;
            public void OnSetFocusTarget(int targetSeatIndex) => FocusTargetSeat = targetSeatIndex;
        }

        private sealed class MinimalSettings : IMultiplayerSessionSettings
        {
            public RoomVisibility DefaultVisibility => RoomVisibility.FriendsOnly;
            public int MaxPlayers => 4;
            public int MinimumPlayersToStart => 2;
            public bool AllowJoinInProgress => false;
            public TimeSpan CreateTimeout => TimeSpan.FromSeconds(10);
            public TimeSpan JoinTimeout => TimeSpan.FromSeconds(10);
            public TimeSpan ConnectionTimeout => TimeSpan.FromSeconds(10);
            public TimeSpan InitialSyncTimeout => TimeSpan.FromSeconds(10);
            public TimeSpan StartTimeout => TimeSpan.FromSeconds(10);
            public TimeSpan LeaveTimeout => TimeSpan.FromSeconds(5);
            public bool ReconnectEnabled => true;
            public TimeSpan ReconnectGracePeriod => TimeSpan.FromSeconds(30);
            public int ReconnectMaxAttempts => 3;
            public TimeSpan ReconnectAttemptTimeout => TimeSpan.FromSeconds(5);
            public IReadOnlyList<TimeSpan> ReconnectRetryIntervals => new[] { TimeSpan.FromSeconds(1) };
            public TimeSpan ReconnectHardDeadline => TimeSpan.FromSeconds(30);
            public string ProtocolVersion => "1";
            public BuildMatchPolicy BuildMatchPolicy => BuildMatchPolicy.Exact;
        }

        #endregion
    }
}
#endif
