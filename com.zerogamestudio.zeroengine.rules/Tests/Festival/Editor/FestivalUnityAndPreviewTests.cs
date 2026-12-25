using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Festival.Editor;
using ZeroEngine.Festival.Unity;
using Object = UnityEngine.Object;

namespace ZeroEngine.Festival.Tests
{
    public sealed class FestivalUnityAndPreviewTests
    {
        private readonly List<Object> _createdObjects = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            FestivalEditorPreviewController.StopEditPreview();
            FestivalEditorExtensions.SetEditorPrefabResolver(null);

            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            }
            _createdObjects.Clear();
        }

        private T Track<T>(T obj) where T : Object
        {
            _createdObjects.Add(obj);
            return obj;
        }

        private sealed class DummyThemeExtension : ScriptableObject
        {
            public string ThemeTag;
        }

        private sealed class DelayedAssetLoader : IFestivalAssetLoader
        {
            public readonly List<TaskCompletionSource<IFestivalMountedHandle>> Pending = new List<TaskCompletionSource<IFestivalMountedHandle>>();
            public int ReleaseCount;

            public Task<IFestivalMountedHandle> MountAsync(
                string assetKey,
                GameObject directPrefab,
                Transform parent,
                CancellationToken cancellationToken)
            {
                var tcs = new TaskCompletionSource<IFestivalMountedHandle>();
                Pending.Add(tcs);
                return tcs.Task;
            }

            public IFestivalMountedHandle CreateHandle(string name, Transform parent)
            {
                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                return new CountingHandle(go, () => ReleaseCount++);
            }

            private sealed class CountingHandle : IFestivalMountedHandle
            {
                private readonly Action _onRelease;
                public GameObject Instance { get; private set; }

                public CountingHandle(GameObject go, Action onRelease)
                {
                    Instance = go;
                    _onRelease = onRelease;
                }

                public void Release()
                {
                    if (Instance != null)
                    {
                        Object.DestroyImmediate(Instance);
                        Instance = null;
                        _onRelease?.Invoke();
                    }
                }
            }
        }

        private sealed class RecordingPreviewHook : IFestivalEditorPreviewHook
        {
            public int BeginCount;
            public int ApplyCount;
            public int EndCount;
            public string LastPrimaryId;

            public void OnBeginEditorPreview(FestivalCatalogAsset catalog) => BeginCount++;

            public void OnApplyEditorPreview(FestivalCatalogAsset catalog, FestivalSnapshot snapshot)
            {
                ApplyCount++;
                LastPrimaryId = snapshot?.PrimaryFestivalId;
            }

            public void OnEndEditorPreview() => EndCount++;
        }

        private FestivalCatalogAsset CreateSampleCatalog(out FestivalDefinitionAsset xmas, out FestivalDefinitionAsset spring)
        {
            xmas = Track(ScriptableObject.CreateInstance<FestivalDefinitionAsset>());
            var ext = Track(ScriptableObject.CreateInstance<DummyThemeExtension>());
            ext.ThemeTag = "deep_sea_xmas";
            xmas.ConfigureForScript(
                "christmas",
                "圣诞节",
                100,
                true,
                new[]
                {
                    new FestivalDateRuleConfig
                    {
                        kind = FestivalDateRuleKind.FixedGregorian,
                        startMonth = 12, startDay = 20, endMonth = 12, endDay = 26, peakMonth = 12, peakDay = 25
                    }
                },
                new ScriptableObject[] { ext });

            spring = Track(ScriptableObject.CreateInstance<FestivalDefinitionAsset>());
            spring.ConfigureForScript(
                "spring_festival",
                "春节",
                110,
                true,
                new[]
                {
                    new FestivalDateRuleConfig
                    {
                        kind = FestivalDateRuleKind.ChineseLunar,
                        lunarMonth = 1, lunarDay = 1, daysBefore = 5, daysAfter = 7
                    }
                });

            var catalog = Track(ScriptableObject.CreateInstance<FestivalCatalogAsset>());
            catalog.SetFestivalsForScript(new[] { xmas, spring });
            return catalog;
        }

        [Test]
        public void DefinitionAsset_ResolvesTypedExtension()
        {
            CreateSampleCatalog(out var xmas, out var spring);

            Assert.IsTrue(xmas.TryGetExtension<DummyThemeExtension>(out var found));
            Assert.That(found.ThemeTag, Is.EqualTo("deep_sea_xmas"));
            Assert.IsFalse(spring.TryGetExtension<DummyThemeExtension>(out _));
        }

        [Test]
        public void MountPoint_MountsSwitchesReleasesAndFencesLateAsyncCompletions()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var service = new FestivalService(catalog.BuildRuleDefinitions());

            var anchorGo = Track(new GameObject("MountAnchor"));
            var mount = anchorGo.AddComponent<FestivalMountPoint>();

            var xmasPrefab = Track(new GameObject("StandaloneXmasTree"));
            var springPrefab = Track(new GameObject("StandaloneLantern"));

            mount.SetEntriesForScript(new[]
            {
                new FestivalMountPoint.MountEntry
                {
                    festivalId = "christmas",
                    directPrefab = xmasPrefab,
                    localPosition = new Vector3(1f, 2f, 0f)
                },
                new FestivalMountPoint.MountEntry
                {
                    festivalId = "spring_festival",
                    assetKey = "pob/festival/lantern",
                    directPrefab = springPrefab
                }
            });

            // Synchronous default loader mount & switch.
            var runtimeCtx = new FestivalApplyContext(isEditorPreview: false, assetLoader: DefaultPrefabFestivalAssetLoader.Instance);
            mount.ApplySnapshot(service.EvaluateDate(new DateTime(2026, 12, 25)), runtimeCtx);
            Assert.That(mount.MountedInstance, Is.Not.Null);
            Assert.That(mount.MountedInstance.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 0f)));
            Assert.That(mount.MountedFestivalId, Is.EqualTo("christmas"));

            // Leaving holiday destroys mounted instance cleanly.
            mount.ApplySnapshot(service.EvaluateDate(new DateTime(2026, 6, 1)), runtimeCtx);
            Assert.That(mount.MountedInstance, Is.Null);
            Assert.That(anchorGo.transform.childCount, Is.EqualTo(0));

            // Late async completion fence.
            var delayedLoader = new DelayedAssetLoader();
            var asyncCtx = new FestivalApplyContext(isEditorPreview: false, assetLoader: delayedLoader);
            mount.ApplySnapshot(service.EvaluateDate(new DateTime(2027, 2, 6)), asyncCtx);
            Assert.That(delayedLoader.Pending.Count, Is.EqualTo(1));

            // Switch away before async load completes.
            mount.ApplySnapshot(service.EvaluateDate(new DateTime(2026, 6, 1)), asyncCtx);

            // Now complete stale handle; MountPoint must release it immediately.
            var staleHandle = delayedLoader.CreateHandle("StaleLantern", anchorGo.transform);
            delayedLoader.Pending[0].SetResult(staleHandle);
            Assert.That(delayedLoader.ReleaseCount, Is.EqualTo(1));
            Assert.That(anchorGo.transform.childCount, Is.EqualTo(0));
        }

        private sealed class FailOnceFestivalLoader : IFestivalAssetLoader
        {
            public int Attempts;
            public Task<IFestivalMountedHandle> MountAsync(string assetKey, GameObject directPrefab, Transform parent, CancellationToken cancellationToken)
            {
                Attempts++;
                if (Attempts == 1)
                    return Task.FromResult<IFestivalMountedHandle>(null);
                return DefaultPrefabFestivalAssetLoader.Instance.MountAsync(assetKey, directPrefab, parent, cancellationToken);
            }
        }

        [Test]
        public void PresentationControlLease_OverridesAndSuppressesMountPoint_AndMountPointRetriesAfterFailure()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var service = new FestivalService(catalog.BuildRuleDefinitions());
            var roomRoot = Track(new GameObject("HubRoomRoot"));
            var anchorGo = Track(new GameObject("MountAnchor"));
            anchorGo.transform.SetParent(roomRoot.transform, false);
            var mount = anchorGo.AddComponent<FestivalMountPoint>();
            var xmasPrefab = Track(new GameObject("XmasTree"));
            mount.SetEntriesForScript(new[]
            {
                new FestivalMountPoint.MountEntry { festivalId = "christmas", directPrefab = xmasPrefab }
            }, customSlotId: "evergreen");

            // I25: First mount fails (returns null) -> second ApplySnapshot for same festival MUST retry & succeed!
            var failOnce = new FailOnceFestivalLoader();
            var xmasSnap = service.EvaluateDate(new DateTime(2026, 12, 25));
            var failCtx = new FestivalApplyContext(isEditorPreview: false, assetLoader: failOnce);
            mount.ApplySnapshot(xmasSnap, failCtx);
            Assert.IsNull(mount.MountedInstance);
            Assert.That(failOnce.Attempts, Is.EqualTo(1));
            mount.ApplySnapshot(xmasSnap, failCtx);
            Assert.IsNotNull(mount.MountedInstance, "MountPoint must retry same festival after transient failure.");
            Assert.That(failOnce.Attempts, Is.EqualTo(2));

            // I24: Presentation lease suppresses specific mount slot ID without mutating FestivalService
            var runtimeCtx = new FestivalApplyContext(isEditorPreview: false, assetLoader: DefaultPrefabFestivalAssetLoader.Instance);
            using (var lease = FestivalPresentationControl.PushLease(FestivalPresentationPolicy.FollowLocal(roomRoot.transform, new[] { "evergreen" })))
            {
                mount.ApplySnapshot(xmasSnap, runtimeCtx);
                Assert.IsNull(mount.MountedInstance, "Suppressed slot ID must unmount.");
                Assert.IsTrue(xmasSnap.HasActiveFestival, "Local FestivalService snapshot must remain untouched.");

                // Force Christmas presentation during off-season June snapshot (e.g. Guest mirroring Host)
                var juneSnap = service.EvaluateDate(new DateTime(2026, 6, 1));
                lease.Update(FestivalPresentationPolicy.Force("christmas", isPeakDay: true, scopeRoot: roomRoot.transform));
                mount.ApplySnapshot(juneSnap, runtimeCtx);
                Assert.IsNotNull(mount.MountedInstance, "Forced presentation lease must mount host's festival even off-season.");
            }

            // Disposing lease cleanly restores normal off-season behavior
            mount.ApplySnapshot(service.EvaluateDate(new DateTime(2026, 6, 1)), runtimeCtx);
            Assert.IsNull(mount.MountedInstance);
        }

        [Test]
        public void PresentationControl_DestroyedScopedRoomLeaseDoesNotBecomeGlobal()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var service = new FestivalService(catalog.BuildRuleDefinitions());
            var xmasSnap = service.EvaluateDate(new DateTime(2026, 12, 25));
            Assert.IsTrue(xmasSnap.HasActiveFestival);

            var roomA = new GameObject("DestroyedScopedRoomA");
            var roomB = Track(new GameObject("IndependentRoomB"));

            var lease = FestivalPresentationControl.PushLease(FestivalPresentationPolicy.Suppress(roomA.transform));
            try
            {
                Assert.IsFalse(FestivalPresentationControl.ResolveEffectiveSnapshot(xmasSnap, roomA.transform).HasActiveFestival);
                Assert.IsTrue(FestivalPresentationControl.ResolveEffectiveSnapshot(xmasSnap, roomB.transform).HasActiveFestival);

                // Destroy Room A BEFORE disposing the lease -> must NOT degrade into a global SuppressAll lease!
                UnityEngine.Object.DestroyImmediate(roomA);
                var resolvedB = FestivalPresentationControl.ResolveEffectiveSnapshot(xmasSnap, roomB.transform);
                Assert.IsTrue(resolvedB.HasActiveFestival && resolvedB.PrimaryFestivalId == "christmas",
                    "Destroyed scoped room lease must never apply globally to independent Room B.");
                Assert.IsFalse(FestivalPresentationControl.HasActiveLeases,
                    "Destroyed scoped lease must be pruned automatically.");
            }
            finally
            {
                lease.Dispose();
            }
        }

        [Test]
        public void ActiveToggleAndVisualSwap_RestorePristineStateAfterPreview()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var service = new FestivalService(catalog.BuildRuleDefinitions());

            var root = Track(new GameObject("BaseRoot"));
            var legacyXmasNode = Track(new GameObject("CatBar_Christmas0"));
            legacyXmasNode.transform.SetParent(root.transform, false);
            legacyXmasNode.SetActive(false);

            var toggle = root.AddComponent<FestivalActiveToggle>();
            toggle.ConfigureForScript(legacyXmasNode, new[] { "christmas" });

            var lightGo = Track(new GameObject("PillarLight"));
            lightGo.transform.SetParent(root.transform, false);
            var light = lightGo.AddComponent<Light>();
            light.color = Color.blue;
            light.intensity = 1.5f;

            var swap = lightGo.AddComponent<FestivalVisualSwap>();
            swap.ConfigureForScript(null, null, light, new[]
            {
                new FestivalVisualSwap.VisualEntry
                {
                    festivalId = "spring_festival",
                    swapLight = true,
                    lightColor = Color.red,
                    lightIntensity = 3.2f
                }
            });

            var previewCtx = new FestivalApplyContext(isEditorPreview: true);

            toggle.BeginEditorPreview();
            toggle.ApplySnapshot(service.EvaluateDate(new DateTime(2026, 12, 25)), previewCtx);
            Assert.IsTrue(legacyXmasNode.activeSelf);

            toggle.EndEditorPreview();
            Assert.IsFalse(legacyXmasNode.activeSelf, "Toggle must restore original inactive state.");

            swap.BeginEditorPreview();
            swap.ApplySnapshot(service.EvaluateDate(new DateTime(2027, 2, 6)), previewCtx);
            Assert.That(light.color, Is.EqualTo(Color.red));
            Assert.That(light.intensity, Is.EqualTo(3.2f).Within(0.001f));

            swap.EndEditorPreview();
            Assert.That(light.color, Is.EqualTo(Color.blue));
            Assert.That(light.intensity, Is.EqualTo(1.5f).Within(0.001f));
        }

        [Test]
        public void EasterEggNode_CountsTriggersAndRespectsPerYearClaimLedger()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var clock = new FixedFestivalClock(new DateTime(2026, 12, 25));
            var service = new FestivalService(catalog.BuildRuleDefinitions(), clock);

            var prop = Track(new GameObject("ChristmasTreeProp"));
            var node = prop.AddComponent<FestivalEasterEggNode>();
            node.ConfigureForScript("christmas", "tree_shake", triggersRequired: 3, onceOnly: true);

            int progressed = 0;
            int claimed = 0;
            int already = 0;
            node.OnProgressed.AddListener(_ => progressed++);
            node.OnClaimed.AddListener(() => claimed++);
            node.OnAlreadyClaimed.AddListener(() => already++);

            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Progressed));
            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Progressed));
            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Claimed));
            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.AlreadyClaimed));

            Assert.That(progressed, Is.EqualTo(2));
            Assert.That(claimed, Is.EqualTo(1));
            Assert.That(already, Is.EqualTo(1));

            // Next year Christmas is claimable again.
            clock.CurrentDate = new DateTime(2027, 12, 25);
            service.Refresh();
            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Progressed));
            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Progressed));
            Assert.That(node.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Claimed));
            Assert.That(claimed, Is.EqualTo(2));

            // Strict easter egg rejects unverified offline clock, then succeeds once verified.
            var strictProp = Track(new GameObject("StrictGiftProp"));
            var strictNode = strictProp.AddComponent<FestivalEasterEggNode>();
            strictNode.ConfigureForScript("christmas", "strict_gift", triggersRequired: 1, onceOnly: true, verifiedClockRequired: true);

            var unverifiedClock = new FixedFestivalClock(new DateTime(2026, 12, 25), FestivalClockTrust.UnverifiedOffline);
            var strictService = new FestivalService(catalog.BuildRuleDefinitions(), unverifiedClock);
            Assert.That(strictNode.Trigger(strictService), Is.EqualTo(FestivalEasterEggResult.UnverifiedClock));

            unverifiedClock.Trust = FestivalClockTrust.Verified;
            strictService.Refresh();
            Assert.That(strictNode.Trigger(strictService), Is.EqualTo(FestivalEasterEggResult.Claimed));
        }

        [Test]
        public void EditorPreviewController_SpawnsDontSavePreviewAndRestoresOnSaveGuard()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var prefab = Track(new GameObject("StandaloneDecorPrefab"));
            var hostGo = Track(new GameObject("HubPreviewTestRoot"));
            var mount = hostGo.AddComponent<FestivalMountPoint>();
            mount.SetEntriesForScript(new[]
            {
                new FestivalMountPoint.MountEntry
                {
                    festivalId = "christmas",
                    assetKey = "virtual/xmas_tree"
                }
            });

            FestivalEditorExtensions.SetEditorPrefabResolver(key => key == "virtual/xmas_tree" ? prefab : null);
            var hook = new RecordingPreviewHook();
            FestivalEditorPreviewController.RegisterPreviewHook(hook);

            try
            {
                FestivalEditorPreviewController.PreviewFestival("christmas", catalog);
                Assert.IsTrue(FestivalEditorPreviewController.IsEditPreviewActive);
                Assert.That(mount.MountedInstance, Is.Not.Null);
                Assert.IsTrue((mount.MountedInstance.hideFlags & HideFlags.DontSaveInEditor) != 0);
                Assert.IsTrue((mount.MountedInstance.hideFlags & HideFlags.DontSaveInBuild) != 0);
                Assert.That(hook.BeginCount, Is.EqualTo(1));
                Assert.That(hook.LastPrimaryId, Is.EqualTo("christmas"));

                // Simulate pre-save guard: preview instance must disappear before disk save.
                FestivalEditorPreviewController.SuspendForSave();
                Assert.That(mount.MountedInstance, Is.Null);
                Assert.That(hostGo.transform.childCount, Is.EqualTo(0));
                Assert.That(hook.EndCount, Is.EqualTo(1));

                FestivalEditorPreviewController.StopEditPreview();
                Assert.IsFalse(FestivalEditorPreviewController.IsEditPreviewActive);
            }
            finally
            {
                FestivalEditorPreviewController.UnregisterPreviewHook(hook);
            }
        }

        private sealed class RejectingClaimStore : IFestivalCheckedClaimStore
        {
            public bool HasClaim(string claimKey) => false;
            public void SetClaim(string claimKey) { }
            public bool TrySetClaim(string claimKey) => false;
            public void ClearClaim(string claimKey) { }
        }

        [Test]
        public void EasterEggNode_BlocksPreviewClaims_DistinguishesWriteFailure_AndPreservesRepeatableToys()
        {
            var catalog = CreateSampleCatalog(out _, out _);
            var clock = new FixedFestivalClock(new DateTime(2026, 12, 25));
            var service = new FestivalService(catalog.BuildRuleDefinitions(), clock);

            var rewardGo = Track(new GameObject("RewardEgg"));
            var rewardNode = rewardGo.AddComponent<FestivalEasterEggNode>();
            rewardNode.ConfigureForScript("christmas", "annual_gift", triggersRequired: 2, onceOnly: true);

            int claimed = 0;
            int already = 0;
            int progressed = 0;
            rewardNode.OnClaimed.AddListener(() => claimed++);
            rewardNode.OnAlreadyClaimed.AddListener(() => already++);
            rewardNode.OnProgressed.AddListener(_ => progressed++);

            // Forced preference blocks claimOnce without progressing or firing events.
            service.SetPreference(FestivalPreferenceState.Force("christmas"));
            Assert.That(rewardNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.PreviewBlocked));
            Assert.That(rewardNode.TriggerCount, Is.EqualTo(0));
            Assert.That(claimed + already + progressed, Is.EqualTo(0));

            // Debug date override also blocks claimOnce.
            service.SetPreference(FestivalPreferenceState.Auto);
            service.SetDebugDateOverride(new DateTime(2026, 12, 25));
            Assert.That(rewardNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.PreviewBlocked));
            Assert.That(claimed + already + progressed, Is.EqualTo(0));

            // Repeatable toys (claimOnce == false) still work during debug preview.
            var toyGo = Track(new GameObject("FireworkToy"));
            var toyNode = toyGo.AddComponent<FestivalEasterEggNode>();
            toyNode.ConfigureForScript("christmas", "firework", triggersRequired: 1, onceOnly: false);
            int toyFires = 0;
            toyNode.OnClaimed.AddListener(() => toyFires++);
            Assert.That(toyNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Claimed));
            Assert.That(toyNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Claimed));
            Assert.That(toyFires, Is.EqualTo(2));

            // Write failure returns ClaimFailed without firing OnClaimed or OnAlreadyClaimed.
            service.ClearDebugOverride();
            service.SetClaimStore(new RejectingClaimStore());
            Assert.That(rewardNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.Progressed));
            Assert.That(rewardNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.ClaimFailed));
            Assert.That(claimed, Is.EqualTo(0));
            Assert.That(already, Is.EqualTo(0));
        }

        [Test]
        public void RuntimeHost_SchedulesMidnightRolloverAndReschedulesOnSameDayDebugTimeChange()
        {
            var newYear = new FestivalRuleDefinition(
                "new_year", "元旦", 105, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) });
            var service = new FestivalService(new[] { newYear });

            TimeSpan simElapsed = TimeSpan.Zero;
            service.SetDebugTimeOverride(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.FromHours(8)), () => simElapsed);

            var hostGo = Track(new GameObject("RuntimeHostTest"));
            var host = hostGo.AddComponent<FestivalRuntimeHost>();

            host.TickAt(100.0, service);
            Assert.That(host.NextRefreshRealtime, Is.EqualTo(130.0).Within(0.001));
            Assert.IsFalse(service.IsPeakDay("new_year"));

            // Jump simulated time within the same day to 10s before midnight -> host must reschedule without waiting 30s.
            simElapsed = TimeSpan.Zero;
            service.SetDebugTimeOverride(new DateTimeOffset(2026, 12, 31, 23, 59, 50, TimeSpan.FromHours(8)), () => simElapsed);
            host.TickAt(101.0, service);
            Assert.That(host.NextRefreshRealtime, Is.EqualTo(111.05).Within(0.001));

            // Advance past scheduled rollover -> host refreshes and transitions to Jan 1 peak day.
            simElapsed = TimeSpan.FromSeconds(10.05);
            host.TickAt(111.05, service);
            Assert.IsTrue(service.IsPeakDay("new_year"));
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2027, 1, 1)));
        }

        [Test]
        public void RuntimeHost_DueMidnightRefreshIsNotSwallowedByDirtyReschedule()
        {
            var newYear = new FestivalRuleDefinition(
                "new_year", "元旦", 105, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) });
            var service = new FestivalService(new[] { newYear });

            TimeSpan simElapsed = TimeSpan.Zero;
            service.SetDebugTimeOverride(new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero), () => simElapsed);

            var hostGo = Track(new GameObject("RuntimeHostDirtyRolloverTest"));
            var host = hostGo.AddComponent<FestivalRuntimeHost>();

            host.TickAt(100.0, service);
            Assert.That(host.NextRefreshRealtime, Is.EqualTo(101.05).Within(0.001));
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2026, 12, 31)));

            // 50ms before midnight, a same-day debug override marks the host dirty.
            simElapsed = TimeSpan.Zero;
            service.SetDebugTimeOverride(new DateTimeOffset(2026, 12, 31, 23, 59, 59, 950, TimeSpan.Zero), () => simElapsed);

            // Next tick arrives after midnight past the old 101.05 deadline: must refresh immediately instead of deferring 30s.
            simElapsed = TimeSpan.FromMilliseconds(150);
            host.TickAt(101.10, service);
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2027, 1, 1)));
            Assert.IsTrue(service.IsPeakDay("new_year"));
        }

        [Test]
        public void EasterEggNode_RefreshesLiveClockBeforeAuthorizingStrictVerifiedReward()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas", "圣诞节", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, peakMonth: 12, peakDay: 25) });

            DateTime xmasUtc = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
            DateTime? platformUtc = xmasUtc;
            TimeSpan elapsed = TimeSpan.FromSeconds(500);

            var sharedUtc = new ZeroEngine.Clock.TrustedUtcClock(
                platformUtc: () => platformUtc,
                store: null,
                options: null,
                deviceUtc: () => xmasUtc,
                elapsed: () => elapsed);

            var festClock = TrustedFestivalClock.FromShared(sharedUtc, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                FixedUtcOffsetMinutes = 0
            });
            var service = new FestivalService(new[] { christmas }, festClock);
            Assert.IsTrue(service.Current.IsClockVerified);

            var rewardGo = Track(new GameObject("StrictVerifiedRewardEgg"));
            var rewardNode = rewardGo.AddComponent<FestivalEasterEggNode>();
            rewardNode.ConfigureForScript("christmas", "strict_gift", triggersRequired: 1, onceOnly: true, verifiedClockRequired: true);
            int claimed = 0;
            rewardNode.OnClaimed.AddListener(() => claimed++);

            // Platform goes offline and verified anchor is invalidated (e.g. timer fault),
            // while service.Current still cached the older Verified snapshot.
            platformUtc = null;
            sharedUtc.InvalidateVerifiedAnchor();
            Assert.IsFalse(sharedUtc.TryGetVerifiedUtc(out _));
            Assert.IsTrue(service.Current.IsClockVerified);

            // Trigger must re-evaluate live clock trust and reject strict reward instead of trusting stale snapshot.
            Assert.That(rewardNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.UnverifiedClock));
            Assert.That(claimed, Is.EqualTo(0));
            Assert.IsFalse(service.Current.IsClockVerified);
        }

        [Test]
        public void EasterEggNode_ReEntrantOnChangedDowngrade_RejectsStrictVerifiedReward()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas", "圣诞节", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, peakMonth: 12, peakDay: 25) });

            var clock = new FixedFestivalClock(new DateTime(2026, 12, 24), FestivalClockTrust.Verified);
            var service = new FestivalService(new[] { christmas }, clock);

            // Advance date without notifying, and downgrade trust synchronously inside OnChanged during Trigger's Refresh.
            clock.CurrentDate = new DateTime(2026, 12, 25);
            bool downgraded = false;
            service.OnChanged += snap =>
            {
                if (!downgraded && snap.IsClockVerified && snap.EvaluatedDate == new DateTime(2026, 12, 25))
                {
                    downgraded = true;
                    clock.Trust = FestivalClockTrust.UnverifiedOffline;
                    clock.SetDateAndNotify(new DateTime(2026, 12, 25));
                }
            };

            var rewardGo = Track(new GameObject("ReentrantDowngradeEgg"));
            var rewardNode = rewardGo.AddComponent<FestivalEasterEggNode>();
            rewardNode.ConfigureForScript("christmas", "reentrant_gift", triggersRequired: 1, onceOnly: true, verifiedClockRequired: true);
            int claimed = 0;
            rewardNode.OnClaimed.AddListener(() => claimed++);

            Assert.That(rewardNode.Trigger(service), Is.EqualTo(FestivalEasterEggResult.UnverifiedClock));
            Assert.That(claimed, Is.EqualTo(0));
            Assert.IsFalse(rewardNode.IsClaimed(service));
        }

        [Test]
        public void RuntimeHost_SingleReadRefreshAndSchedule_DoesNotMissMidnightBetweenCalls()
        {
            var newYear = new FestivalRuleDefinition(
                "new_year", "元旦", 105, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) });
            var service = new FestivalService(new[] { newYear });

            int reads = 0;
            // First read after SetDebugTimeOverride is 23:59:59.999 (1ms before midnight);
            // a hypothetical second read would already be 00:00:00.001 (Jan 1).
            service.SetDebugTimeOverride(
                new DateTimeOffset(2026, 12, 31, 23, 59, 59, 999, TimeSpan.Zero),
                () =>
                {
                    reads++;
                    return reads <= 3 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(2);
                });

            var hostGo = Track(new GameObject("RuntimeHostSingleReadTest"));
            var host = hostGo.AddComponent<FestivalRuntimeHost>();

            reads = 2; // Next read inside TickAt returns 0ms (Dec 31 23:59:59.999); a second read would cross midnight.
            host.TickAt(100.0, service);

            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2026, 12, 31)));
            // Must schedule tightly at 100.0 + 0.051s instead of taking a second read across midnight and deferring 30s.
            Assert.That(host.NextRefreshRealtime, Is.EqualTo(100.051).Within(0.002));

            host.TickAt(100.06, service);
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2027, 1, 1)));
            Assert.IsTrue(service.IsPeakDay("new_year"));
        }

        private sealed class StagedTrustedClock : IFestivalTrustedClock
        {
            private readonly DateTimeOffset[] _readings;
            public int Index;
            public int Reads;
            public event Action OnClockUpdated { add { } remove { } }

            public StagedTrustedClock(params DateTimeOffset[] readings) => _readings = readings;

            public DateTime GetCurrentLocalDate() => GetReading().ResolvedDate;

            public FestivalClockReading GetReading()
            {
                Reads++;
                DateTimeOffset current = _readings[Math.Min(Index, _readings.Length - 1)];
                Index++;
                return new FestivalClockReading(
                    current, current.UtcDateTime,
                    FestivalClockSource.FixedTest, FestivalClockTrust.Verified, "Staged");
            }
        }

        [Test]
        public void RuntimeHost_ReentrantRefreshInsideOnChanged_SchedulesFromSettledSnapshotWithoutExtraRead()
        {
            var newYear = new FestivalRuleDefinition(
                "new_year", "元旦", 105, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) });

            // Constructor evaluates twice (ReplaceDefinitions + initial CommitEvaluation), both on Dec 30.
            // Then TickAt(100) reads Dec 31 23:59:59.999 -> fires OnChanged -> nested Refresh reads Dec 31 23:59:59.999.
            // The next entry (Jan 1 00:00:00.001) must NOT be consumed until TickAt(100.06)!
            var staged = new StagedTrustedClock(
                new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 12, 31, 23, 59, 59, 999, TimeSpan.Zero),
                new DateTimeOffset(2026, 12, 31, 23, 59, 59, 999, TimeSpan.Zero),
                new DateTimeOffset(2027, 1, 1, 0, 0, 0, 1, TimeSpan.Zero));
            var service = new FestivalService(new[] { newYear }, staged);
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2026, 12, 30)));

            bool reentered = false;
            service.OnChanged += _ =>
            {
                if (!reentered)
                {
                    reentered = true;
                    service.Refresh();
                }
            };

            var hostGo = Track(new GameObject("RuntimeHostReentrantScheduleTest"));
            var host = hostGo.AddComponent<FestivalRuntimeHost>();

            staged.Reads = 0;
            host.TickAt(100.0, service);

            Assert.IsTrue(reentered, "OnChanged must fire on Dec 30 -> Dec 31 transition and re-enter Refresh.");
            Assert.That(staged.Reads, Is.EqualTo(2), "Must not perform a 3rd clock read after reentrant Refresh settles.");
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2026, 12, 31)));
            Assert.That(host.NextRefreshRealtime, Is.EqualTo(100.051).Within(0.002));

            host.TickAt(100.06, service);
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2027, 1, 1)));
            Assert.IsTrue(service.IsPeakDay("new_year"));
        }
    }
}
