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
    }
}
