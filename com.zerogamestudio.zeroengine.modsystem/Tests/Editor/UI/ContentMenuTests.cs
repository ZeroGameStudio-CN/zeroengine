using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.ModSystem.UI.Tests
{
    public sealed class ContentMenuTests
    {
        private static ContentItem Pack(string id, bool canOpen = false) =>
            new ContentItem(ContentPage.Dlc, id, id, null, "Ready", ContentTone.Ready, "Description",
                action:ContentCommand.OpenStore, actionLabel:"Store", enabled:canOpen);
        private static ContentItem Mod(string id) =>
            new ContentItem(ContentPage.Mods, id, id, "Mod", "Disabled", ContentTone.Neutral, "Example",
                action:ContentCommand.EnableMod, actionLabel:"Enable");

        [Test]
        public void RefreshRemembersEachPageAcrossReorderingAndFollowsVisibility()
        {
            var model=new ContentMenuModel();
            var entries=new[]{Pack("a"),Pack("b"),Mod("a"),Mod("c"),Mod("a")};
            model.Refresh(new ContentSnapshot(entries,true,true));
            Assert.That(model.Select(1),Is.True);
            Assert.That(model.SelectPage(ContentPage.Mods),Is.True);
            Assert.That(model.Rows.Count,Is.EqualTo(2));
            Assert.That(model.Select(1),Is.True);
            model.Refresh(new ContentSnapshot(entries.Reverse(),true,true));
            Assert.That(model.Selected.Id,Is.EqualTo("c"));
            model.SelectPage(ContentPage.Dlc);
            Assert.That(model.Selected.Id,Is.EqualTo("b"));
            model.Refresh(new ContentSnapshot(entries,false,true));
            Assert.That(model.Page,Is.EqualTo(ContentPage.Mods));
            Assert.That(model.SelectPage(ContentPage.Dlc),Is.False);
            Assert.That(model.Snapshot.Dlc,Is.Empty);
            model.Refresh(new ContentSnapshot(entries,false,false));
            Assert.That(model.Selected,Is.Null);
        }

        [TestCase(ContentPage.Dlc,ContentCommand.DisableMod)]
        [TestCase(ContentPage.Dlc,ContentCommand.EnableMod)]
        [TestCase(ContentPage.Mods,ContentCommand.OpenStore)]
        public void AnItemCannotIssueActionsForAnotherContentType(ContentPage page,ContentCommand command)
        {
            Assert.Throws<ArgumentException>(()=>new ContentItem(page,"item","Test",null,"",ContentTone.Neutral,"",action:command));
        }

        [Test]
        public void UntrustedStringsAreBoundedAndSingleLine()
        {
            var row=Mod("value\r\n\t"+new string('a',680));
            Assert.That(row.Title.Length,Is.LessThanOrEqualTo(512));
            Assert.That(row.Title,Does.Not.Contain("\n"));
            Assert.That(row.Title,Does.Not.Contain("\t"));
        }

        [Test]
        public void EmbeddedListRevealsSelectionAndKeepsModFieldsBounded()
        {
            var host=new GameObject("Device",typeof(RectTransform));
            var mount=(RectTransform)host.transform;
            mount.sizeDelta=new Vector2(1280,636);
            try
            {
                using var view=new ContentMenuView(mount,new ContentMenuTheme { Embedded=true },(_,__)=>{});
                var fields=Enumerable.Range(1,5).Select(i=>new System.Collections.Generic.KeyValuePair<string,string>("key",i+"\nline"));
                var item=new ContentItem(ContentPage.Mods,"last","Last",null,"Loaded",ContentTone.Ready,"",
                    fields:fields);
                var mods=Enumerable.Range(1,10).Select(i=>Mod(i.ToString())).Append(item);
                view.Bind(new ContentSnapshot(mods,false,true));
                var initial=view.Viewport.parent.GetComponent<ScrollRect>();
                view.RowButton(10).onClick.Invoke();
                Assert.That(view.Model.Selected,Is.SameAs(item));
                Assert.That(initial.content.anchoredPosition.y,Is.GreaterThan(0));
                Assert.That(item.Fields.Count,Is.EqualTo(4));
                StringAssert.DoesNotContain("\n",item.Fields[0].Value);
                Assert.That(view.DlcTab.gameObject.activeSelf,Is.False);
                view.RowButton(0).onClick.Invoke();
                Assert.That(initial.content.anchoredPosition.y,Is.EqualTo(0).Within(.1f));
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void StandardTemplateRoutesOnlySelectedAvailableActionAndKeepsEmptyStateNavigable()
        {
            var root=new GameObject("Mount",typeof(RectTransform));
            var parent=(RectTransform)root.transform;
            parent.sizeDelta=new Vector2(1920,1080);
            int calls=0;
            ContentCommand current=ContentCommand.None;
            string key=null;
            try
            {
                using var view=new ContentMenuView(parent,new ContentMenuTheme(),(op,id)=>{calls++;current=op;key=id;});
                view.Bind(new ContentSnapshot(new[]{Pack("demo"),Mod("mod")},true,true));
                view.Primary.onClick.Invoke();
                Assert.That(calls,Is.Zero);
                view.ModsTab.onClick.Invoke();
                view.Primary.onClick.Invoke();
                Assert.That(current,Is.EqualTo(ContentCommand.EnableMod));
                Assert.That(key,Is.EqualTo("mod"));
                view.Bind(new ContentSnapshot(new[]{Pack("store",true)},true,false));
                view.Primary.onClick.Invoke();
                Assert.That(current,Is.EqualTo(ContentCommand.OpenStore));
                Assert.That(key,Is.EqualTo("store"));
                view.Bind(new ContentSnapshot(null,false,true));
                Assert.That(view.RowButton(0),Is.Null);
                Assert.That(view.RefreshButton.navigation.selectOnRight,Is.SameAs(view.Close));
                Assert.That(view.Close.navigation.selectOnLeft,Is.SameAs(view.RefreshButton));
                view.Primary.onClick.Invoke();
                Assert.That(calls,Is.EqualTo(2));
                view.Close.onClick.Invoke();
                Assert.That(current,Is.EqualTo(ContentCommand.Close));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }
    }
}
