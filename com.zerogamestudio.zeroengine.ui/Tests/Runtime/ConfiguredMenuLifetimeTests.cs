using System;
using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using ZeroEngine.UI.Menus;
using Object = UnityEngine.Object;

namespace ZeroEngine.UI.Tests
{
    public sealed class ConfiguredMenuLifetimeTests
    {
        private sealed class Screen : UIViewBase { }
        private sealed class Notification : UIViewBase { }
        private sealed class Modal : UIViewBase
        {
            public int Returns;
            public override bool TryHandleCancelInput() { Returns++; return true; }
        }
        private sealed class TextSource : IMenuResources
        {
            public event Action Changed;
            public string Prefix = string.Empty;
            public string Text(string key) => Prefix + key;
            public Texture Backdrop => null;
            public Texture Selection => null;
            public TMP_FontAsset Typeface;
            public TMP_FontAsset Font(bool display) => Typeface;
            public string Hints(bool title) => "OK";
            public int Listeners => Changed?.GetInvocationList().Length ?? 0;
            public void Refresh() => Changed?.Invoke();
        }

        private static IEnumerator Complete(Task operation)
        {
            var end = Time.realtimeSinceStartup + 6;
            while (!operation.IsCompleted && Time.realtimeSinceStartup < end) yield return null;
            Assert.True(operation.IsCompleted);
            operation.GetAwaiter().GetResult();
        }

        [UnityTest]
        public IEnumerator AddressedPageUsesOnlyItsOwnInstanceAndBindsOncePerLifetime()
        {
            var host=new GameObject("Scoped menu manager",typeof(RectTransform));
            var prefab=new GameObject(nameof(Screen),typeof(RectTransform),typeof(Screen));
            prefab.SetActive(false);
            var source=new TextSource { Typeface=TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")) };
            try
            {
                var manager=host.AddComponent<UIManager>();
                var catalog=new MenuCatalog {screens=new[]{new MenuScreen {id="window",kind="list",
                    rows=new[]{new MenuRow {id="Action",key="Start"}}}}};
                var cfg=new UIViewConfig {viewName=nameof(Screen),prefab=prefab,layer=UILayer.Screen,cache=true};
                int builds=0;
                catalog.BindPrefab<Screen>(cfg,"window",source,(_,__)=>builds++);
                manager.RegisterView(cfg);
                for (int i=0;i<2;++i)
                {
                    yield return Complete(manager.OpenAsync<Screen>(new UIOpenArgs {Immediate=true}));
                    Assert.AreEqual(1,builds);
                    Assert.IsNull(prefab.GetComponent<MenuPage>());
                    Assert.AreEqual(1,manager.GetView<Screen>().GetComponents<MenuPage>().Length);
                    Assert.AreEqual(1,source.Listeners);
                    yield return Complete(manager.CloseAsync<Screen>(new UICloseArgs {Immediate=true}));
                    Assert.Zero(source.Listeners);
                }
            }
            finally
            {
                Object.Destroy(prefab);
                Object.Destroy(host);
                foreach(var atlas in source.Typeface.atlasTextures) if(atlas) Object.Destroy(atlas);
                Object.Destroy(source.Typeface.material);
                Object.Destroy(source.Typeface);
            }
        }

        [UnityTest]
        public IEnumerator PassiveNotificationBetweenPressAndDispatchPreservesModalOwnership()
        {
            var host = new GameObject("Menu test manager",typeof(RectTransform));
            try
            {
                var ui = host.AddComponent<UIManager>();
                ui.RegisterView(new UIViewConfig {
                    viewName = nameof(Modal), layer = UILayer.Popup,
                    runtimeBuilder = (_,root) => root.gameObject.AddComponent<Modal>()
                });
                ui.RegisterView(new UIViewConfig {
                    viewName = nameof(Notification), layer = UILayer.Top, passiveOverlay = true,
                    runtimeBuilder = (_,root) => root.gameObject.AddComponent<Notification>()
                });
                yield return Complete(ui.OpenAsync<Modal>(new UIOpenArgs {Immediate=true}));
                var modal = ui.GetView<Modal>();
                Assert.AreSame(modal,ui.GetTopView());
                yield return Complete(ui.OpenAsync<Notification>(new UIOpenArgs {Immediate=true}));
                Assert.AreSame(modal,ui.GetTopView());
                var note = ui.GetView<Notification>();
                Assert.True(note.isActiveAndEnabled);
                Assert.AreSame(note,ui.GetTopView(UILayer.Top));
                Assert.False(note.GetComponent<CanvasGroup>().blocksRaycasts);
                Assert.True(ui.TryHandleCancelInput());
                Assert.AreEqual(1,modal.Returns);
                yield return Complete(ui.CloseAsync<Notification>(new UICloseArgs {Immediate=true}));
                Assert.AreSame(modal,ui.GetTopView());
            }
            finally
            {
                Object.Destroy(host);
            }
        }

        [UnityTest]
        public IEnumerator LoadingCanRunBeforeAnyViewManagerAndReusesItsStatus()
        {
            var host = new GameObject("Cover",typeof(RectTransform));
            var font = TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
            var source = new TextSource { Typeface=font };
            try
            {
                var catalog = new MenuCatalog {screens=new[] {new MenuScreen { id="initial",kind="loading" }}};
                var page = catalog.CreateCover("initial",(RectTransform)host.transform,source);
                page.BindText("Message","Loading");
                var marker = page.transform.Find("MenuSurface/Busy/Pulse");
                Assert.True(marker);
                var pos = marker.localPosition;
                yield return null;
                yield return null;
                Assert.AreNotEqual(pos,marker.localPosition);
                source.Prefix = "*";
                source.Refresh();
                Assert.AreEqual("*Loading",page.Label("Message").text);
                Assert.AreEqual(1,source.Listeners);
                host.SetActive(false);
                Assert.Zero(source.Listeners);
            }
            finally
            {
                Object.Destroy(host);
                if (font.material) Object.Destroy(font.material);
                foreach (var atlas in font.atlasTextures) if (atlas) Object.Destroy(atlas);
                Object.Destroy(font);
            }
        }

        [UnityTest]
        public IEnumerator InactivePageUnsubscribesAndReopenDoesNotDoubleSubmit()
        {
            var owner = new GameObject("Screen",typeof(RectTransform));
            owner.SetActive(false);
            var font = TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
            var source = new TextSource { Typeface=font };
            var catalog = new MenuCatalog {screens=new[] {
                new MenuScreen {id="commands",kind="title",caption="Demo",rows=new[]{
                    new MenuRow{id="First", key="First"},
                    new MenuRow{id="Second",key="Second"},
                    new MenuRow{id="Last",key="Last"}
                }}
            }};
            var config = new UIViewConfig {viewName=nameof(Screen)};
            int hits = 0;
            catalog.Bind<Screen>(config,"commands",source,(_,page)=>
                page.Control<Button>("First").onClick.AddListener(()=>hits++));
            try
            {
                var screen = config.runtimeBuilder(null,(RectTransform)owner.transform);
                screen.InternalInit(config);
                var page = owner.GetComponent<MenuPage>();
                Assert.Zero(source.Listeners);
                for (int i=1; i<=2; i++)
                {
                    yield return Complete(screen.InternalOpenAsync(new UIOpenArgs {Immediate=true}));
                    Assert.AreEqual(1,source.Listeners);
                    var first = page.Control<Button>("First");
                    page.Control<Button>("Second").interactable = false;
                    yield return null;
                    Assert.AreSame(page.Control<Button>("Last"),first.navigation.selectOnDown);
                    source.Prefix = i.ToString();
                    source.Refresh();
                    Assert.AreEqual(source.Prefix+"First",page.Label("First").text);
                    first.onClick.Invoke();
                    Assert.AreEqual(i,hits);
                    yield return Complete(screen.InternalCloseAsync(new UICloseArgs {Immediate=true}));
                    Assert.Zero(source.Listeners);
                }
            }
            finally
            {
                Object.Destroy(owner);
                if (font.material) Object.Destroy(font.material);
                foreach (var atlas in font.atlasTextures) if (atlas) Object.Destroy(atlas);
                Object.Destroy(font);
            }
        }
    }
}
