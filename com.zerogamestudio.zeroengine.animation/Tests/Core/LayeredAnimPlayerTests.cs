using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Tests.Core
{
    [TestFixture, Category("Unit")]
    public sealed class LayeredAnimPlayerTests
    {
        private static AnimLibraryDef BuildSampleLibrary()
        {
            var atlas = new AnimAtlasSpec(
                pixelsPerUnit: 32f,
                canvasWidth: 64,
                canvasHeight: 64,
                footRow: 4,
                columns: 8,
                rows: 8,
                diffuseAssetPath: "Assets/Art/Hero_Diffuse.png",
                secondaryMaps: new[]
                {
                    new AnimSecondaryMapSpec(AnimSecondaryMapKind.Normal, "Assets/Art/Hero_Normal.png", 512, 512)
                });

            // 待机：4700ms 静帧 + 85ms 眨眼帧 + 215ms 恢复帧 = 5000ms
            var idleFrames = new[]
            {
                new AnimFrameDef(0, 0, 0, 4700),
                new AnimFrameDef(1, 1, 0, 85),
                new AnimFrameDef(2, 2, 0, 215)
            };
            var idleClip = new AnimClipDef(
                AnimKnownIds.ClipIdle,
                AnimLoopMode.Loop,
                AnimDirectionMode.Four,
                new[]
                {
                    new AnimDirectionTrackDef(AnimDirection8.South, false, idleFrames),
                    new AnimDirectionTrackDef(AnimDirection8.North, false, idleFrames),
                    new AnimDirectionTrackDef(AnimDirection8.East, false, idleFrames),
                    new AnimDirectionTrackDef(AnimDirection8.West, true, idleFrames)
                });

            // 行走：4 帧 x 150ms = 600ms，步距 2.4m，含落脚事件，支持相位延续
            var walkFrames = new[]
            {
                new AnimFrameDef(0, 0, 1, 150),
                new AnimFrameDef(1, 1, 1, 150),
                new AnimFrameDef(2, 2, 1, 150),
                new AnimFrameDef(3, 3, 1, 150)
            };
            var walkClip = new AnimClipDef(
                AnimKnownIds.ClipWalk,
                AnimLoopMode.Loop,
                AnimDirectionMode.Four,
                new[]
                {
                    new AnimDirectionTrackDef(AnimDirection8.South, false, walkFrames),
                    new AnimDirectionTrackDef(AnimDirection8.North, false, walkFrames),
                    new AnimDirectionTrackDef(AnimDirection8.East, false, walkFrames),
                    new AnimDirectionTrackDef(AnimDirection8.West, true, walkFrames)
                },
                markers: new[]
                {
                    new AnimMarkerDef(AnimKnownIds.MarkerFootstep, 0.15d, 1, "left"),
                    new AnimMarkerDef(AnimKnownIds.MarkerFootstep, 0.45d, 3, "right")
                },
                metersPerCycle: 2.4d,
                phaseCarry: AnimPhaseCarryMode.CarryNormalizedPhase);

            // 奔跑：4 帧 x 100ms = 400ms，步距 3.6m，支持相位延续
            var runFrames = new[]
            {
                new AnimFrameDef(0, 0, 2, 100),
                new AnimFrameDef(1, 1, 2, 100),
                new AnimFrameDef(2, 2, 2, 100),
                new AnimFrameDef(3, 3, 2, 100)
            };
            var runClip = new AnimClipDef(
                AnimKnownIds.ClipRun,
                AnimLoopMode.Loop,
                AnimDirectionMode.Four,
                new[]
                {
                    new AnimDirectionTrackDef(AnimDirection8.South, false, runFrames),
                    new AnimDirectionTrackDef(AnimDirection8.North, false, runFrames),
                    new AnimDirectionTrackDef(AnimDirection8.East, false, runFrames),
                    new AnimDirectionTrackDef(AnimDirection8.West, true, runFrames)
                },
                metersPerCycle: 3.6d,
                phaseCarry: AnimPhaseCarryMode.CarryNormalizedPhase);

            // 攻击：带命名武器尖挂点、2D 根运动增量、命中事件、连段取消窗口 [0.20, 0.35]
            var weaponTip = AnimStableId.From("weapon.tip");
            var attackFrames = new[]
            {
                new AnimFrameDef(0, 0, 3, 100, rootDeltaX: 0.1f, rootDeltaY: 0f, sockets: new[] { new AnimSocketDef(weaponTip, 0.5f, 1.0f, 30f) }),
                new AnimFrameDef(1, 1, 3, 100, rootDeltaX: 0.3f, rootDeltaY: 0.05f, sockets: new[] { new AnimSocketDef(weaponTip, 1.2f, 0.9f, -15f) }),
                new AnimFrameDef(2, 2, 3, 200, rootDeltaX: 0f, rootDeltaY: 0f, sockets: new[] { new AnimSocketDef(weaponTip, 0.8f, 0.8f, 0f) })
            };
            var attackClip = new AnimClipDef(
                AnimKnownIds.ClipBasicAttack,
                AnimLoopMode.Once,
                AnimDirectionMode.Four,
                new[]
                {
                    new AnimDirectionTrackDef(AnimDirection8.South, false, attackFrames),
                    new AnimDirectionTrackDef(AnimDirection8.North, false, attackFrames),
                    new AnimDirectionTrackDef(AnimDirection8.East, false, attackFrames),
                    new AnimDirectionTrackDef(AnimDirection8.West, true, attackFrames)
                },
                markers: new[]
                {
                    new AnimMarkerDef(AnimKnownIds.MarkerContact, 0.15d, 1, "slash")
                },
                windows: new[]
                {
                    new AnimWindowDef(AnimKnownIds.WindowCancel, 0.20d, 0.35d),
                    new AnimWindowDef(AnimKnownIds.WindowHitbox, 0.10d, 0.22d)
                },
                isOffensive: true);

            // 连段第二击
            var combo2Id = AnimStableId.From("attack.combo2");
            var combo2Clip = new AnimClipDef(
                combo2Id,
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 4, 3, 200) }) },
                markers: new[] { new AnimMarkerDef(AnimKnownIds.MarkerContact, 0.10d, 0, "finisher") },
                isOffensive: true);

            // 三段格挡：guard.enter -> guard (HoldLast) -> guard.exit
            var guardEnterId = AnimStableId.From("guard.enter");
            var guardExitId = AnimStableId.From("guard.exit");
            var guardEnter = new AnimClipDef(
                guardEnterId,
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 0, 4, 100) }) });
            var guardExit = new AnimClipDef(
                guardExitId,
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 2, 4, 100) }) });
            var guardMain = new AnimClipDef(
                AnimKnownIds.ClipGuard,
                AnimLoopMode.HoldLast,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 1, 4, 200) }) },
                enterClipId: guardEnterId,
                exitClipId: guardExitId);

            // 破盾（高优先级打断动作）与占位动作
            var breakClip = new AnimClipDef(
                AnimKnownIds.ClipBreak,
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 0, 5, 180) }) });

            var placeholderClip = new AnimClipDef(
                AnimStableId.From("emote.bow"),
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 0, 6, 150) }) },
                isPlaceholder: true);

            return new AnimLibraryDef(
                AnimLibraryDef.CurrentSchemaVersion,
                AnimStableId.From("hero.test"),
                atlas,
                new[] { idleClip, walkClip, runClip, attackClip, combo2Clip, guardEnter, guardExit, guardMain, breakClip, placeholderClip });
        }

        [Test]
        public void NonUniformFrameDurations_AndLongSessionDoubleClock_Preserve85msBlink()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.MaxStepSeconds = 10d;
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var markers = new AnimMarkerHit[4];

            // 4.65s 仍在第 0 帧
            AnimSampleResult s0 = player.Advance(4.65d, markers, out _);
            Assert.That(s0.FrameIndex, Is.EqualTo(0));

            // 4.74s 进入 85ms 眨眼帧 (4.70s ~ 4.785s)
            AnimSampleResult s1 = player.Advance(0.09d, markers, out _);
            Assert.That(s1.FrameIndex, Is.EqualTo(1));

            // 4.82s 进入恢复帧 (4.785s ~ 5.00s)
            AnimSampleResult s2 = player.Advance(0.08d, markers, out _);
            Assert.That(s2.FrameIndex, Is.EqualTo(2));

            // 模拟挂机 10 小时（7200 轮循环，每步 5s）后，85ms 眨眼帧依然精准
            player.Advance(0.18d, markers, out _); // 归 0
            for (int i = 0; i < 7200; i++)
            {
                player.Advance(5.0d, markers, out _);
            }

            AnimSampleResult afterHours = player.Advance(4.74d, markers, out _);
            Assert.That(afterHours.FrameIndex, Is.EqualTo(1));
        }

        [Test]
        public void MirrorDirection_InvertsNormalTangentSocketXAndRootDelta()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetDirection(AnimDirection8.West); // West 显式 MirrorX = true
            player.PlayAction(AnimKnownIds.ClipBasicAttack);

            Assert.That(player.CurrentSample.MirrorX, Is.True);
            Assert.That(player.CurrentSample.InvertNormalTangentX, Is.True);
            Assert.That(player.CurrentSample.HasSecondaryNormal, Is.True);
            Assert.That(player.CurrentSample.RootDeltaX, Is.EqualTo(-0.1f).Within(1e-5f));

            bool found = player.TryGetSocket(AnimStableId.From("weapon.tip"), out AnimSocketSample socket);
            Assert.That(found, Is.True);
            Assert.That(socket.Mirrored, Is.True);
            Assert.That(socket.X, Is.EqualTo(-0.5f).Within(1e-5f));
            Assert.That(socket.Y, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(socket.RotationDeg, Is.EqualTo(-30f).Within(1e-5f));
        }

        [Test]
        public void ThreePhaseGuard_EnterHoldExit_TransitionsDeterministically()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var ended = new List<(AnimActionHandle handle, AnimEndReason reason)>();
            player.ActionEnded += (h, r) => ended.Add((h, r));
            var markers = new AnimMarkerHit[4];

            AnimActionHandle guard = player.PlayAction(AnimKnownIds.ClipGuard);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("guard.enter")));

            // 推进 120ms -> 自动从 guard.enter 切入 guard (HoldLast)
            player.Advance(0.12d, markers, out _);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipGuard));
            Assert.That(player.HasActiveAction, Is.True);

            // HoldLast 持续推进不会自动结束
            player.Advance(0.25d, markers, out _);
            player.Advance(0.25d, markers, out _);
            Assert.That(player.HasActiveAction, Is.True);
            Assert.That(ended, Is.Empty);

            // 请求退出 -> 切入 guard.exit，播完后 Completed 回落 Base
            Assert.That(player.RequestActionExit(guard), Is.True);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("guard.exit")));

            player.Advance(0.12d, markers, out _);
            Assert.That(player.HasActiveAction, Is.False);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipIdle));
            Assert.That(ended.Count, Is.EqualTo(1));
            Assert.That(ended[0], Is.EqualTo((guard, AnimEndReason.Completed)));
        }

        [Test]
        public void PriorityPreemption_AndReentrantPlayActionInCallback_NeverDeadlockOrWipeNewAction()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var events = new List<(AnimActionHandle handle, AnimEndReason reason)>();
            AnimStableId combo2 = AnimStableId.From("attack.combo2");
            AnimActionHandle reentrantHandle = default;

            player.ActionEnded += (h, r) =>
            {
                events.Add((h, r));
                if (h.ClipId == AnimKnownIds.ClipBreak && r == AnimEndReason.Completed)
                {
                    reentrantHandle = player.PlayAction(combo2, priority: 1);
                }
            };

            AnimActionHandle atk = player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 5);
            // 低优先级被拒绝
            Assert.That(player.PlayAction(combo2, priority: 1).IsValid, Is.False);

            // 高优先级破盾抢占 -> 必须收到 Interrupted，防止战斗 UniTask 死锁
            AnimActionHandle brk = player.PlayAction(AnimKnownIds.ClipBreak, priority: 10);
            Assert.That(brk.IsValid, Is.True);
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0], Is.EqualTo((atk, AnimEndReason.Interrupted)));

            // 破盾播完触发回调重入 PlayAction(combo2) -> 新动作必须保留且不被 Advance 清除
            var markers = new AnimMarkerHit[4];
            player.Advance(0.20d, markers, out _);
            Assert.That(reentrantHandle.IsValid, Is.True);
            Assert.That(player.HasActiveAction, Is.True);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(combo2));
        }

        [Test]
        public void ComboCancelBuffer_FiresOnlyWhenCancelWindowOpens()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var ended = new List<(AnimActionHandle handle, AnimEndReason reason)>();
            player.ActionEnded += (h, r) => ended.Add((h, r));
            var markers = new AnimMarkerHit[4];

            AnimActionHandle atk1 = player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 5);
            AnimStableId combo2 = AnimStableId.From("attack.combo2");
            AnimActionHandle queued = player.TryQueueCancelAction(combo2, AnimKnownIds.WindowCancel, priority: 5);
            Assert.That(queued.IsValid, Is.True);
            Assert.That(player.GetDebugSnapshot().HasQueuedCancel, Is.True);

            // 0.16s 时尚未进入取消窗 [0.20, 0.35]，应命中 contact 且保持 atk1
            player.Advance(0.16d, markers, out int hitCount);
            Assert.That(hitCount, Is.EqualTo(1));
            Assert.That(markers[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipBasicAttack));

            // 0.22s 进入取消窗，自动消费连段并通知 atk1 Interrupted
            player.Advance(0.06d, markers, out _);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(combo2));
            Assert.That(ended.Count, Is.EqualTo(1));
            Assert.That(ended[0], Is.EqualTo((atk1, AnimEndReason.Interrupted)));
        }

        [Test]
        public void SpeedLeases_ComposeMultiplicatively_SupportHitstopZero_AndExpireOnReset()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetBaseClip(AnimKnownIds.ClipWalk);
            var markers = new AnimMarkerHit[4];

            AnimSpeedLease fast = player.AcquireSpeedLease(2.0d);
            AnimSpeedLease hitstop = player.AcquireSpeedLease(0.0d);
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(0d));

            // 顿帧期间时间不推进
            player.Advance(0.20d, markers, out int c0);
            Assert.That(c0, Is.EqualTo(0));
            Assert.That(player.CurrentSample.ClipTimeSeconds, Is.EqualTo(0d));

            // 释放顿帧后恢复 2x
            hitstop.Dispose();
            hitstop.Dispose(); // 幂等
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(2.0d));

            player.Advance(0.10d, markers, out int c1); // 等效 0.20s -> 跨越 0.15s footstep
            Assert.That(c1, Is.EqualTo(1));
            Assert.That(markers[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerFootstep));

            // 回池重置后旧租约失效，无法干扰新生命期
            player.ResetForPool();
            Assert.That(fast.IsActive, Is.False);
            fast.Dispose();
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(1.0d));
        }

        [Test]
        public void DistanceDrivenLocomotion_AndCarryNormalizedPhase_PreventFootSkating()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetBaseClip(AnimKnownIds.ClipWalk); // 2.4m / cycle, 0.6s
            var markers = new AnimMarkerHit[4];

            // 行走 1.2m = 半圈 = 0.30s（应跨过 0.15s 落脚事件）
            AnimSampleResult walkHalf = player.AdvanceDistance(1.2d, markers, out int count);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(walkHalf.NormalizedTime, Is.EqualTo(0.5d).Within(1e-4d));

            // 切到 Run (CarryNormalizedPhase) -> 保持 0.5 相位 (0.20s / 0.40s)
            player.SetBaseClip(AnimKnownIds.ClipRun);
            Assert.That(player.CurrentSample.NormalizedTime, Is.EqualTo(0.5d).Within(1e-4d));
            Assert.That(player.CurrentSample.FrameIndex, Is.EqualTo(2));
        }

        [Test]
        public void ExternalOverrideLease_BlocksGameplay_SuppressesReverseMarkers_AndReleasesCleanly()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            player.PlayAction(AnimKnownIds.ClipBasicAttack);
            var markers = new AnimMarkerHit[4];

            using (AnimExternalOverrideLease lease = player.AcquireExternalOverride())
            {
                Assert.That(player.HasExternalOverride, Is.True);
                Assert.Throws<InvalidOperationException>(() => player.AcquireExternalOverride());

                // 正向播放跨越 0.15s 落脚点 -> 精确触发一次
                lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.10d, emitMarkers: true, markers, out int c0);
                Assert.That(c0, Is.EqualTo(0));
                lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.20d, emitMarkers: true, markers, out int c1);
                Assert.That(c1, Is.EqualTo(1));

                // 停在同一帧或倒拖 -> 0 触发
                lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.20d, emitMarkers: true, markers, out int cPause);
                lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.05d, emitMarkers: true, markers, out int cRev);
                Assert.That(cPause, Is.EqualTo(0));
                Assert.That(cRev, Is.EqualTo(0));

                // 覆盖期间 Gameplay Advance 不篡改画面
                AnimSampleResult duringOverride = player.Advance(0.20d, markers, out _);
                Assert.That(duringOverride.ActiveLayer, Is.EqualTo(AnimLayerKind.ExternalOverride));
            }

            // 释放后无缝归还给 Action 层
            Assert.That(player.HasExternalOverride, Is.False);
            Assert.That(player.CurrentSample.ActiveLayer, Is.EqualTo(AnimLayerKind.Action));
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipBasicAttack));
        }

        [Test]
        public void MalformedDeltas_FailClosedMissingClips_ResetAndSnapshotRoundTrip()
        {
            var player = new LayeredAnimPlayer(BuildSampleLibrary());
            var markers = new AnimMarkerHit[4];

            // 缺失动作严格 Fail-Closed，绝不伪装成 idle
            player.SetBaseClip(AnimStableId.From("nonexistent.skill"));
            Assert.That(player.CurrentSample.Status, Is.EqualTo(AnimSampleStatus.MissingClip));
            Assert.That(player.GetDebugSnapshot().MissingLookupCount, Is.GreaterThan(0));

            // 占位动作显式标记 Placeholder
            player.SetBaseClip(AnimStableId.From("emote.bow"));
            Assert.That(player.CurrentSample.Status, Is.EqualTo(AnimSampleStatus.Placeholder));

            // NaN / Infinity / 负 dt 不破坏时钟
            player.SetBaseClip(AnimKnownIds.ClipWalk);
            player.Advance(double.NaN, markers, out _);
            player.Advance(double.PositiveInfinity, markers, out _);
            player.Advance(-1.5d, markers, out _);
            Assert.That(player.CurrentSample.ClipTimeSeconds, Is.EqualTo(0d));

            // 程序化通道 + 快照恢复
            player.SetChannel(AnimKnownIds.ChannelBow, 0.82f);
            player.SetChannel(AnimStableId.From("wetness"), 0.4f);
            Assert.That(player.GetChannel(AnimKnownIds.ChannelBow), Is.EqualTo(0.82f).Within(1e-5f));
            Assert.That(player.GetChannel(AnimStableId.From("wetness")), Is.EqualTo(0.4f).Within(1e-5f));

            player.Advance(0.20d, markers, out _);
            AnimPlaybackSnapshot snap = player.CaptureSnapshot();
            player.Advance(0.20d, markers, out _);
            player.RestoreSnapshot(in snap);
            Assert.That(player.CurrentSample.ClipTimeSeconds, Is.EqualTo(0.20d).Within(1e-6d));

            // 回池重置发 Reset 原因并清零通道
            var resetReasons = new List<AnimEndReason>();
            player.ActionEnded += (_, r) => resetReasons.Add(r);
            player.PlayAction(AnimKnownIds.ClipBasicAttack);
            player.ResetForPool();
            Assert.That(resetReasons, Is.EqualTo(new[] { AnimEndReason.Reset }));
            Assert.That(player.GetChannel(AnimKnownIds.ChannelBow), Is.EqualTo(0f));
            Assert.That(player.GetChannel(AnimKnownIds.ChannelOpacity), Is.EqualTo(1f));
            Assert.That(player.GetChannel(AnimStableId.From("wetness"), -1f), Is.EqualTo(-1f));
            Assert.That(player.Direction, Is.EqualTo(AnimDirection8.South));
        }

        [Test]
        public void NeonAuditRegression_ExactDuration_BoundaryLoopZero_DirectionNormalize_QueuedCancelAndOverrideLifecycle()
        {
            // 1) 10x100ms 精确累加为 1.0d，零浮点漂移
            var tenFrames = new AnimFrameDef[10];
            for (int i = 0; i < 10; i++)
            {
                tenFrames[i] = new AnimFrameDef(i, i, 0, 100);
            }

            var exactTrack = new AnimDirectionTrackDef(AnimDirection8.South, false, tenFrames);
            Assert.That(exactTrack.TotalDurationSeconds, Is.EqualTo(1.0d));
            var exactClip = new AnimClipDef(
                AnimKnownIds.ClipIdle,
                AnimLoopMode.Loop,
                AnimDirectionMode.Single,
                new[] { exactTrack },
                markers: new[] { new AnimMarkerDef(AnimKnownIds.MarkerFootstep, 0d, 0), new AnimMarkerDef(AnimKnownIds.MarkerContact, 1.0d, 9) });
            var exactLib = new AnimLibraryDef(
                AnimLibraryDef.CurrentSchemaVersion,
                AnimStableId.From("exact.test"),
                new AnimAtlasSpec(32f, 32, 32, 0, 10, 1),
                new[] { exactClip });
            Assert.That(AnimLibraryValidator.Validate(exactLib).IsValid, Is.True);

            // 2) Loop 恰好落在周期边界 (0.75 -> 1.0) 时必须触发 t=1.0 与新周期 t==0 事件
            var exactPlayer = new LayeredAnimPlayer(exactLib);
            exactPlayer.SetBaseClip(AnimKnownIds.ClipIdle);
            var mBuf = new AnimMarkerHit[8];
            exactPlayer.Advance(0.25d, mBuf, out int step1Count);
            Assert.That(step1Count, Is.EqualTo(1));
            Assert.That(mBuf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerFootstep));
            exactPlayer.Advance(0.25d, mBuf, out int step2Count);
            Assert.That(step2Count, Is.EqualTo(0));
            exactPlayer.Advance(0.25d, mBuf, out int step3Count);
            Assert.That(step3Count, Is.EqualTo(0));
            exactPlayer.Advance(0.25d, mBuf, out int boundaryCount);
            Assert.That(boundaryCount, Is.EqualTo(2));
            Assert.That(mBuf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));
            Assert.That(mBuf[1].MarkerId, Is.EqualTo(AnimKnownIds.MarkerFootstep));

            // 3) ResolveFour 小矢量归一化不翻转 + 平手优先轴生效
            Assert.That(
                AnimDirectionResolver.ResolveFour(0.04f, -0.01f, AnimDirection8.South, tieBand: 0.1f),
                Is.EqualTo(AnimDirection8.East));
            Assert.That(
                AnimDirectionResolver.ResolveFour(1f, 1f, AnimDirection8.NorthEast, tieBand: 0.1f, tieBreak: AnimFourDirectionTieBreak.Horizontal),
                Is.EqualTo(AnimDirection8.East));

            // 4) Queued cancel 在单帧卡顿越过取消窗时仍被消费，且被替换/取消时回执 ActionEnded
            var samplePlayer = new LayeredAnimPlayer(BuildSampleLibrary());
            samplePlayer.SetBaseClip(AnimKnownIds.ClipIdle);
            var endedLog = new List<(AnimActionHandle h, AnimEndReason r)>();
            samplePlayer.ActionEnded += (h, r) => endedLog.Add((h, r));
            samplePlayer.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 5);
            AnimActionHandle q1 = samplePlayer.TryQueueCancelAction(AnimStableId.From("attack.combo2"), AnimKnownIds.WindowCancel, priority: 5);
            AnimActionHandle q2 = samplePlayer.TryQueueCancelAction(AnimKnownIds.ClipHit, AnimKnownIds.WindowCancel, priority: 5);
            Assert.That(endedLog.Count, Is.EqualTo(1));
            Assert.That(endedLog[0], Is.EqualTo((q1, AnimEndReason.Interrupted)));
            samplePlayer.MaxStepSeconds = 1.0d;
            samplePlayer.Advance(0.50d, mBuf, out _);
            Assert.That(samplePlayer.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipHit));
            Assert.That(q2.IsValid, Is.True);

            // 5) ExternalOverride 死锁判定自愈 + preview 不污染事件游标
            bool alive = true;
            AnimExternalOverrideLease lease = samplePlayer.AcquireExternalOverride(() => alive);
            lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.25d, emitMarkers: false, mBuf, out int previewCount);
            Assert.That(previewCount, Is.EqualTo(0));
            lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.10d, emitMarkers: true, mBuf, out int cBefore);
            Assert.That(cBefore, Is.EqualTo(0));
            lease.Sample(AnimKnownIds.ClipWalk, AnimDirection8.South, 0.20d, emitMarkers: true, mBuf, out int cCross);
            Assert.That(cCross, Is.EqualTo(1));
            alive = false;
            Assert.That(samplePlayer.HasExternalOverride, Is.False);

            // 6) JSON 解析拒绝数值枚举字符串（例如 "99"）
            const string badEnumJson = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""bad.enum"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""idle"", ""loopMode"": ""99"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonParser.TryParse(badEnumJson, out _, out _), Is.False);
        }
    }
}
