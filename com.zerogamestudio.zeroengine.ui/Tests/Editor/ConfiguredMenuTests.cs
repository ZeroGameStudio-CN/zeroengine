using System;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.Menus;
using Object = UnityEngine.Object;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class ConfiguredMenuTests
    {
        private sealed class Probe : UIViewBase { }

        private sealed class Strings : IMenuResources
        {
            internal string Prefix = "";
            internal TMP_FontAsset Face;
            public string Text(string key) => Prefix + key;
            public TMP_FontAsset Font(bool display) => Face;
            public Texture Backdrop => null;
            public Texture Selection => null;
            public string Hints(bool title) => title ? "Confirm" : "Confirm / Back";
            public event Action Changed;
            internal void Refresh() => Changed?.Invoke();
            internal int Listeners => Changed?.GetInvocationList().Length ?? 0;
        }

        private RectTransform _root;
        private Strings _text;
        private MenuPage _page;

        [SetUp]
        public void Setup()
        {
            _root = new GameObject("Menu", typeof(RectTransform)).GetComponent<RectTransform>();
            _root.gameObject.SetActive(false);
            _root.sizeDelta = new Vector2(1920,1080);
            _text = new Strings { Face = TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")) };
        }

        [TearDown]
        public void TearDown()
        {
            if (_root) Object.DestroyImmediate(_root.gameObject);
            if (_text?.Face)
            {
                var face = _text.Face;
                if (face.material) Object.DestroyImmediate(face.material);
                foreach (var t in face.atlasTextures) if (t) Object.DestroyImmediate(t);
                Object.DestroyImmediate(face);
            }
        }

        private void Build(MenuScreen screen)
        {
            screen.id = "page";
            var pages = new MenuCatalog { screens = new[] { screen } };
            pages.Validate();
            var cfg = new UIViewConfig { viewName = nameof(Probe), resourcePath = "must-not-load", prefab = _root.gameObject };
            Assert.False(cfg.HasRuntimeBuilder);
            pages.Bind<Probe>(cfg, "page", _text, (_, page) => _page = page);
            Assert.True(cfg.HasRuntimeBuilder);
            Assert.IsNull(cfg.prefab);
            Assert.IsNull(cfg.resourcePath);
            Assert.Throws<InvalidOperationException>(() => pages.Bind<Probe>(cfg, "page", _text, (_, __) => { }));
            var v = cfg.runtimeBuilder(null,_root);
            Assert.AreSame(_root, v.transform);
            Assert.AreSame(_root.gameObject, _page.gameObject);
            v.InternalInit(cfg);
            _root.gameObject.SetActive(true);
        }

        [TestCase("{}")]
        [TestCase("{\"screens\":[{\"id\":\"a\",\"kind\":\"unknown\"}]}")]
        [TestCase("{\"screens\":[{\"id\":\"a\",\"kind\":\"title\"}]}")]
        [TestCase("{\"screens\":[{\"id\":\"a\",\"kind\":\"dialog\"},{\"id\":\"a\",\"kind\":\"loading\"}]}")]
        [TestCase("{\"screens\":[{\"id\":\"a\",\"kind\":\"list\",\"rows\":[{\"id\":\"b\",\"key\":\"x\"},{\"id\":\"b\",\"key\":\"y\"}]}]}")]
        public void RejectsInvalidCatalogBeforeViewCreation(string json)
        {
            Assert.Throws<ArgumentException>(() => MenuCatalog.Read(json));
        }

        [Test]
        public void TemplateRetainsItsAddressAndConsumesAnExistingLabelExactlyOnce()
        {
            var screen = new MenuScreen {id="host",kind="list",rows=new[]{new MenuRow {id="Run",key="Go"}},
                labels=new[]{new MenuLabelSource {id="Run",path="Authored"}}};
            var set=new MenuCatalog {screens=new[]{screen}};
            set.Validate();
            var original=UIRuntimeObjectFactory.CreateFallbackRectChild("Authored",_root)
                .gameObject.AddComponent<TextMeshProUGUI>();
            var cfg=new UIViewConfig {viewName=nameof(Probe),resourcePath="host/panel",prefab=_root.gameObject};
            set.BindPrefab<Probe>(cfg,"host",_text,(_,page)=>_page=page);
            Assert.True(cfg.HasPrefabBinding);
            Assert.False(cfg.HasRuntimeBuilder);
            Assert.AreSame(_root.gameObject,cfg.prefab);
            Assert.AreEqual("host/panel",cfg.resourcePath);
            Assert.Throws<InvalidOperationException>(()=>set.BindPrefab<Probe>(cfg,"host",_text));
            Assert.Throws<InvalidOperationException>(()=>set.Bind<Probe>(cfg,"host",_text,(_,__)=>{}));
            var v=_root.gameObject.AddComponent<Probe>();
            v.InternalInit(cfg);
            cfg.preparePrefab(null,v);
            Assert.AreSame(original,_page.Label("Run"));
            Assert.AreEqual("Go",original.text);
            Assert.Throws<InvalidOperationException>(()=>cfg.preparePrefab(null,v));
        }

        [Test]
        public void ReusingAnAuthoredCommandPreservesItsReferenceAndAction()
        {
            var cfg=new UIViewConfig { viewName=nameof(Probe) };
            var button=UIRuntimeObjectFactory.CreateFallbackRectChild("Travel",_root).gameObject.AddComponent<Button>();
            var caption=UIRuntimeObjectFactory.CreateFallbackRectChild("Word",button.transform)
                .gameObject.AddComponent<TextMeshProUGUI>();
            int hits=0;
            button.onClick.AddListener(()=>hits++);
            var menu=new MenuCatalog {screens=new[]{new MenuScreen {
                id="flight",kind="list",rows=new[]{new MenuRow{id="Travel",key="Board"}},
                labels=new[]{new MenuLabelSource{id="Travel",path="Travel/Word",reuseButton=true}}}}};
            menu.Validate();
            menu.BindPrefab<Probe>(cfg,"flight",_text,(_,p)=>_page=p);
            var view=_root.gameObject.AddComponent<Probe>();
            view.InternalInit(cfg);
            cfg.preparePrefab(null,view);
            Assert.AreSame(button,_page.Control<Button>("Travel"));
            Assert.AreSame(caption,_page.Label("Travel"));
            Assert.AreSame(caption.transform, button.transform.Find("Caption"));
            Assert.AreEqual(1,_root.GetComponentsInChildren<Button>(true).Length);
            button.onClick.Invoke();
            Assert.AreEqual(1,hits);
        }

        [Test]
        public void PanelPreservesAuthoredControlsAndClonesOwnTheirFocus()
        {
            var set=new MenuCatalog {screens=new[]{new MenuScreen {id="window",kind="panel",panelPath="Layout/Window"}}};
            var layout=UIRuntimeObjectFactory.CreateFallbackRectChild("Layout",_root);
            var surface=UIRuntimeObjectFactory.CreateFallbackRectChild("Window",layout);
            var row=UIRuntimeObjectFactory.CreateFallbackRectChild("Row",surface);
            var control=row.gameObject.AddComponent<Button>();
            UIRuntimeObjectFactory.CreateFallbackRectChild("Word",row).gameObject.AddComponent<TextMeshProUGUI>();
            var cfg=new UIViewConfig {viewName=nameof(Probe)};
            set.Validate();
            set.BindPrefab<Probe>(cfg,"window",_text);
            var v=_root.gameObject.AddComponent<Probe>();
            v.InternalInit(cfg);
            cfg.preparePrefab(null,v);
            _root.gameObject.SetActive(true);
            _root.GetComponent<CanvasGroup>().interactable = true;
            Assert.NotNull(surface.Find("PanelArt"));
            Assert.AreSame(control,_root.GetComponentInChildren<Button>());
            var other=Object.Instantiate(row,surface);
            Assert.AreEqual(1,other.GetComponentsInChildren<MenuPanelButton>(true).Length);
            Assert.AreEqual(1,other.GetComponentsInChildren<RawImage>(true).Length);
            other.GetComponent<MenuPanelButton>().SetTheme(_root.GetComponent<MenuPage>());
            control.GetComponent<MenuPanelButton>().Refresh();
            MenuPage.SetCurrent(other.GetComponent<Button>(),true);
            Assert.AreNotEqual(control.GetComponentInChildren<TMP_Text>().color,other.GetComponentInChildren<TMP_Text>().color);
        }

        [Test]
        public void SummarySeparatesThreeActionsAndReflowsWhenOneIsWithdrawn()
        {
            Build(new MenuScreen {kind="summary",heading="Done",message="End",rows=new[]{
                new MenuRow{id="Shop",key="Shop"},new MenuRow{id="Home",key="Home"},new MenuRow{id="Again",key="Again"}}});
            var shop=_page.Control<Button>("Shop");
            var home=_page.Control<Button>("Home");
            var again=_page.Control<Button>("Again");
            Assert.Less(((RectTransform)shop.transform).anchorMax.x,((RectTransform)home.transform).anchorMin.x);
            Assert.AreSame(again,home.navigation.selectOnRight);
            shop.gameObject.SetActive(false);
            _page.RefreshContent();
            Assert.AreSame(again,home.navigation.selectOnLeft);
            Assert.AreEqual(1f,((RectTransform)home.transform).anchorMin.x+((RectTransform)again.transform).anchorMax.x,.001f);
        }

        [Test]
        public void RejectsDuplicateTemplateLabelsAndInvalidSummary()
        {
            var entry=new MenuScreen {id="panel",kind="panel"};
            var set=new MenuCatalog {screens=new[]{entry}};
            Assert.Throws<ArgumentException>(set.Validate);
            entry.kind="summary";
            Assert.Throws<ArgumentException>(set.Validate);
            entry.kind="dialog";
            entry.labels=new[] {new MenuLabelSource{id="A",path="Title"},new MenuLabelSource{id="B",path="Title"}};
            Assert.Throws<ArgumentException>(set.Validate);
        }

        [Test]
        public void TitleUsesOneCommandListAndRefreshesLabelsInPlace()
        {
            Build(new MenuScreen { kind="title", caption="Sample", rows=new[] {
                new MenuRow { id="New",key="Start" },new MenuRow { id="Quit",key="Leave",separate=true }
            }});
            Assert.AreEqual(2,_root.GetComponentsInChildren<Button>().Length);
            Assert.AreSame(_page.Control<Button>("Quit"),_page.Control<Button>("New").navigation.selectOnDown);
            Assert.AreEqual("Start", _page.Label("New").text);
            Assert.AreEqual("Sample", _page.Label("Title").text);
            _text.Prefix = "*";
            _page.RefreshContent();
            Assert.AreEqual("*Start",_page.Label("New").text);
            Assert.AreEqual(2,_root.GetComponentsInChildren<Button>().Length);
        }

        [Test]
        public void ChoiceCountAndNeighborGraphMatchAfterReuse()
        {
            Build(new MenuScreen { kind="dialog" });
            _page.ArrangeDialog(true,true);
            var cancel = _page.Control<Button>("CancelButton");
            var confirm = _page.Control<Button>("ConfirmButton");
            Assert.AreSame(confirm,cancel.navigation.selectOnRight);
            Assert.AreSame(_page.Control<Button>("AlternateButton"),confirm.navigation.selectOnRight);
            _page.ArrangeDialog(false,false);
            Assert.False(cancel.gameObject.activeSelf);
            Assert.IsNull(confirm.navigation.selectOnLeft);
            Assert.IsNull(confirm.navigation.selectOnRight);
        }

        [Test]
        public void FormUsesNativeSelectablesWithOneVisibleTabAndASeparateOverlay()
        {
            Build(new MenuScreen { kind="form",tabs=new[] { "First","Second" },onKey="on",offKey="off",rows=new[] {
                new MenuRow {id="Volume",key="Volume",kind="slider",max=1},
                new MenuRow {id="Mode",key="Mode",tab=1,kind="toggle"},
                new MenuRow {id="Options",key="Options",tab=1,kind="dropdown"},
                new MenuRow {id="Accept",key="OK",tab=-1},
                new MenuRow {id="Close",key="Close",tab=-2}
            }});
            _page.ActivateTab(1,false);
            Assert.AreEqual(1,_page.ActiveTab);
            Assert.False(_page.Control<Slider>("Volume").transform.parent.GetComponent<CanvasGroup>().blocksRaycasts);
            Assert.True(_page.Control<Toggle>("Mode").transform.parent.GetComponent<CanvasGroup>().blocksRaycasts);
            Assert.AreSame(_page.Control<TMP_Dropdown>("Options"),_page.Control<Toggle>("Mode").navigation.selectOnDown);
            Assert.AreSame(_page.Control<Button>("Accept"),_page.Control<TMP_Dropdown>("Options").navigation.selectOnDown);
            Assert.False(_page.Control<RectTransform>("Overlay").gameObject.activeSelf);
            _page.Control<Toggle>("Mode").isOn = true;
            Assert.AreEqual("on",_page.Label("Mode").text);
        }

        [Test]
        public void EmptyRecordCannotReceiveRemoveIntentAndFooterWraps()
        {
            Build(new MenuScreen { kind="records",emptyKey="Empty",removeKey="Remove",backKey="Back" });
            var rows = Enumerable.Range(0,12).Select(_ => _page.CreateRecord()).ToArray();
            Assert.True(rows.All(row=>!row.Root.gameObject.activeSelf));
            foreach (var row in rows) row.Root.gameObject.SetActive(true);
            rows[0].Remove.gameObject.SetActive(false);
            _page.BindRecordNavigation(12);
            Assert.IsNull(rows[0].Primary.navigation.selectOnRight);
            Assert.AreSame(rows[1].Remove,rows[1].Primary.navigation.selectOnRight);
            Assert.AreSame(rows[1].Primary,rows[1].Remove.navigation.selectOnLeft);
            Assert.AreSame(rows[0].Primary,rows[11].Primary.navigation.selectOnDown.navigation.selectOnDown);
            Assert.True(rows[0].Thumbnail.preserveAspect);
            foreach (var height in new[] { 1080, 800, 3020, 1080 })
            {
                _root.sizeDelta = new Vector2(1920,height);
                var viewport = _page.RecordList.viewport;
                Assert.Greater(viewport.rect.height, 0);
                Assert.That(rows[0].Root.rect.height,Is.EqualTo(viewport.rect.height/4).Within(.1f));
                Assert.That(_page.RecordList.content.rect.height,Is.EqualTo(viewport.rect.height*3).Within(.1f));
            }
            Assert.Throws<ArgumentOutOfRangeException>(()=>_page.BindRecordNavigation(13));
        }
    }
}
