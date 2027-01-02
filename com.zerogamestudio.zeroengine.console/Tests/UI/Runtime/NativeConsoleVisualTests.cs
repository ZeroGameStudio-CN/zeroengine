using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using ZeroEngine.Console.Unity;
using Object = UnityEngine.Object;

namespace ZeroEngine.Console.UI.Tests
{
    public sealed class NativeConsoleVisualTests
    {
        private enum VisualTestMode { Classic, Tactics }

        [UnityTest]
        public IEnumerator VisualModes_AreLazyCreated_SyncWithSession_AndReleaseOnClose()
        {
            var root = new GameObject("NativeConsole_VisualModes");
            IDisposable cmdLease = null;
            IDisposable quickLease = null;
            string lastTp = null;
            string lastBattle = null;
            int pingCount = 0;

            try
            {
                var host = root.AddComponent<ConsoleHost>();
                host.StartupMode = ConsoleStartupMode.OnDemand;
                var view = root.AddComponent<NativeConsole>();
                view.ReleaseViewOnClose = true;
                view.KeyboardShortcutEnabled = false;

                host.Initialize();
                cmdLease = host.Registry.Register("vis", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("vis.ping", "dev-world-ping", "vis", "测试同步回显命令"),
                        (_, _, _) => { pingCount++; return Task.FromResult(ConsoleResult.Success("pong-" + pingCount)); }),
                    new ConsoleBinding(
                        new ConsoleCommand("vis.tp", "dev-world-tp", "vis", "传送坐标",
                            new[]
                            {
                                new ConsoleParameter("x", typeof(float)),
                                new ConsoleParameter("y", typeof(float)),
                                new ConsoleParameter("z", typeof(float)),
                                new ConsoleParameter("snap", typeof(bool), optional: true, defaultValue: true)
                            }),
                        (_, args, _) =>
                        {
                            lastTp = $"{args.Get<float>(0)},{args.Get<float>(1)},{args.Get<float>(2)}:{args.Get<bool>(3)}";
                            return Task.FromResult(ConsoleResult.Success("tp " + lastTp));
                        }),
                    new ConsoleBinding(
                        new ConsoleCommand("vis.battle", "dev-battle-start", "vis", "开启战斗测试",
                            new[]
                            {
                                new ConsoleParameter("enemyId", typeof(string), optional: true, defaultValue: "bandit"),
                                new ConsoleParameter("mode", typeof(VisualTestMode), optional: true, defaultValue: VisualTestMode.Classic)
                            }),
                        (_, args, _) =>
                        {
                            lastBattle = $"{args.Get<string>(0)}|{args.Get<VisualTestMode>(1)}";
                            return Task.FromResult(ConsoleResult.Success("battle " + lastBattle));
                        },
                        (ctx, _) =>
                        {
                            if (ctx.ParameterIndex == 0)
                            {
                                return Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(new[]
                                {
                                    new ConsoleCompletionItem("bandit", "bandit", "山贼", "普通山贼"),
                                    new ConsoleCompletionItem("boss_wolf", "boss_wolf", "雪狼头领", "精英首领")
                                });
                            }
                            return Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(null);
                        })
                });

                quickLease = host.RegisterQuickTab("vis", new ConsoleQuickTab(
                    "vis.world",
                    "场景与传送",
                    order: 10,
                    description: "快捷场景和坐标传送",
                    sections: new[]
                    {
                        new ConsoleQuickSection("sec.actions", "快捷动作", items: new[]
                        {
                            ConsoleQuickItem.Action("一键 Ping", "dev-world-ping", "验证与终端同步", "同步", ConsoleQuickItemAccent.Primary),
                            ConsoleQuickItem.CommandForm("坐标瞬移", "dev-world-tp", "三栏 XYZ 坐标表单", new[] { "12", "0", "-5", "true" }, "传送")
                        })
                    }));

                // 1) Opening Terminal must NOT eagerly build QuickPanel or CommandsPanel (zero overhead).
                view.Open();
                yield return null;
                Assert.That(view.ViewMode, Is.EqualTo(ConsoleViewMode.Terminal));
                Assert.That(view.transform.Find("ZE Console/Panel/QuickPanel"), Is.Null);
                Assert.That(view.transform.Find("ZE Console/Panel/CommandsPanel"), Is.Null);

                // 2) Switch to Quick mode -> lazy builds QuickPanel, executes action & XYZ form, syncs output + status bar.
                view.SetViewMode(ConsoleViewMode.Quick);
                yield return null;
                Assert.That(view.transform.Find("ZE Console/Panel/QuickPanel"), Is.Not.Null);
                Assert.That(view.transform.Find("ZE Console/Panel/CommandsPanel"), Is.Null);

                var pingBtn = view.GetComponentsInChildren<Button>(false)
                    .Single(b => b.name == "QuickAction_一键 Ping");
                pingBtn.onClick.Invoke();
                yield return null;
                yield return null;
                Assert.That(pingCount, Is.EqualTo(1));
                Assert.That(host.Session.GetHistory(), Does.Contain("dev-world-ping"));

                var statusCmd = view.transform.Find("ZE Console/Panel/VisualStatusBar/LastCommand").GetComponent<Text>();
                var statusRes = view.transform.Find("ZE Console/Panel/VisualStatusBar/LastResult").GetComponent<Text>();
                Assert.That(statusCmd.text, Does.Contain("dev-world-ping"));
                Assert.That(statusRes.text, Does.Contain("pong-1"));

                var execFormBtn = view.GetComponentsInChildren<Button>(false)
                    .Single(b => b.name == "ExecuteForm");
                execFormBtn.onClick.Invoke();
                yield return null;
                yield return null;
                Assert.That(lastTp, Is.EqualTo("12,0,-5:True"));

                // 3) Switch to Commands mode -> auto-generates form with enum + async dynamic candidate chips.
                view.SetViewMode(ConsoleViewMode.Commands);
                yield return null;
                Assert.That(view.transform.Find("ZE Console/Panel/CommandsPanel"), Is.Not.Null);

                var battleRow = view.GetComponentsInChildren<Button>(false)
                    .Single(b => b.name == "CmdRow_vis.battle");
                battleRow.onClick.Invoke();
                yield return null;

                // Wait for async dynamic completion chip "雪狼头领"
                double deadline = Time.realtimeSinceStartupAsDouble + 3d;
                Button bossChip = null;
                while (!bossChip && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    bossChip = view.GetComponentsInChildren<Button>(false)
                        .FirstOrDefault(b => b.name.StartsWith("Cand_", StringComparison.Ordinal)
                            && b.GetComponentInChildren<Text>(true).text.Contains("雪狼头领"));
                    yield return null;
                }
                Assert.That(bossChip, Is.Not.Null, "Async completer candidates must render as clickable chips in Commands mode.");
                bossChip.onClick.Invoke();

                var tacticsBtn = view.GetComponentsInChildren<Button>(false)
                    .Single(b => b.name == "Enum_Tactics");
                tacticsBtn.onClick.Invoke();

                var cmdExecBtn = view.GetComponentsInChildren<Button>(false)
                    .Single(b => b.name == "ExecuteForm");
                cmdExecBtn.onClick.Invoke();
                yield return null;
                yield return null;
                Assert.That(lastBattle, Is.EqualTo("boss_wolf|Tactics"));

                // 4) Toggle(sameMode) closes and releases the entire visual view tree.
                view.Toggle(ConsoleViewMode.Commands);
                yield return null;
                Assert.That(view.IsOpen, Is.False);
                Assert.That(root.GetComponentsInChildren<Canvas>(true), Is.Empty);

                // 5) Open(Quick) reopens directly into Quick mode.
                view.Open(ConsoleViewMode.Quick);
                yield return null;
                Assert.That(view.IsOpen, Is.True);
                Assert.That(view.ViewMode, Is.EqualTo(ConsoleViewMode.Quick));
                Assert.That(view.transform.Find("ZE Console/Panel/QuickPanel").gameObject.activeSelf, Is.True);
            }
            finally
            {
                quickLease?.Dispose();
                cmdLease?.Dispose();
                Object.DestroyImmediate(root);
            }
        }

        [UnityTest]
        public IEnumerator QuickMode_InPlaceDynamicRefresh_PreservesStaticFormInput()
        {
            var root = new GameObject("NativeConsole_DynamicRefresh");
            IDisposable cmdLease = null;
            IDisposable quickLease = null;
            int stepCount = 0;

            try
            {
                var host = root.AddComponent<ConsoleHost>();
                host.StartupMode = ConsoleStartupMode.OnDemand;
                var view = root.AddComponent<NativeConsole>();
                view.ReleaseViewOnClose = true;
                view.KeyboardShortcutEnabled = false;
                host.Initialize();

                cmdLease = host.Registry.Register("dyn", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("dyn.step", "dev-dyn-step", "dyn", "递增状态计数"),
                        (_, _, _) => { stepCount++; return Task.FromResult(ConsoleResult.Success("step-" + stepCount)); }),
                    new ConsoleBinding(
                        new ConsoleCommand("dyn.echo", "dev-dyn-echo", "dyn", "回显文本",
                            new[] { new ConsoleParameter("text", typeof(string)) }),
                        (_, args, _) => Task.FromResult(ConsoleResult.Success(args.Get<string>(0))))
                });

                quickLease = host.RegisterQuickTab("dyn", new ConsoleQuickTab(
                    "dyn.tab",
                    "动态刷新",
                    order: 1,
                    sections: new[]
                    {
                        new ConsoleQuickSection(
                            "dyn.sec",
                            "混合区块",
                            items: new[]
                            {
                                ConsoleQuickItem.Action("递增", "dev-dyn-step", "触发动态区刷新"),
                                ConsoleQuickItem.CommandForm("静态表单", "dev-dyn-echo", "不应被动态刷新清空", new[] { "init" })
                            },
                            dynamicItemsProvider: _ => new[]
                            {
                                ConsoleQuickItem.LiveReadout("计数", "count=" + stepCount, ConsoleQuickItemAccent.Primary)
                            })
                    }));

                view.Open(ConsoleViewMode.Quick);
                yield return null;

                var formInput = view.GetComponentsInChildren<InputField>(false)
                    .Single(f => f.text == "init");
                formInput.text = "user-edited-value";

                var stepBtn = view.GetComponentsInChildren<Button>(false)
                    .Single(b => b.name == "QuickAction_递增");
                stepBtn.onClick.Invoke();
                yield return null;
                yield return null;

                Assert.That(stepCount, Is.EqualTo(1));
                Assert.That(formInput != null, Is.True, "Static form input must survive dynamic section refresh in place.");
                Assert.That(formInput.text, Is.EqualTo("user-edited-value"));
                Assert.That(
                    view.GetComponentsInChildren<Text>(false).Any(t => t.text.Contains("count=1")),
                    Is.True,
                    "Dynamic readout must update to count=1 after command execution.");
            }
            finally
            {
                quickLease?.Dispose();
                cmdLease?.Dispose();
                Object.DestroyImmediate(root);
            }
        }

        [UnityTest]
        public IEnumerator BackdropBlur_GracefulFallbackAndCleanReleaseOnClose()
        {
            var root = new GameObject("NativeConsole_BackdropBlur");
            var camGo = new GameObject("BackdropTestCam", typeof(Camera));
            try
            {
                var cam = camGo.GetComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.22f, 0.35f, 0.48f, 1f);

                var host = root.AddComponent<ConsoleHost>();
                host.StartupMode = ConsoleStartupMode.OnDemand;
                var view = root.AddComponent<NativeConsole>();
                view.ReleaseViewOnClose = true;
                view.KeyboardShortcutEnabled = false;
                view.BackdropBlurEnabled = true;

                view.Open(ConsoleViewMode.Terminal);
                yield return null;

                var panelBackdrop = view.transform.Find("ZE Console/Panel").GetComponent<ConsoleSurface>();
                var panelGlassTint = view.transform.Find("ZE Console/Panel/GlassTint").GetComponent<ConsoleSurface>();
                Assert.That(panelBackdrop, Is.Not.Null);
                Assert.That(panelGlassTint, Is.Not.Null);
                Assert.That(panelGlassTint.BorderWidth, Is.GreaterThan(0f));
                Assert.That(panelGlassTint.BorderColor.a, Is.GreaterThan(0f));

                // Disabling blur clears BackdropTexture and restores dark fallback tint cleanly.
                view.BackdropBlurEnabled = false;
                view.RefreshBackdropBlur(cam);
                Assert.That(panelBackdrop.BackdropTexture, Is.Null);
                Assert.That(panelGlassTint.color.a, Is.GreaterThanOrEqualTo(0.85f));

                // Re-enabling blur with explicit camera works (or gracefully falls back in null-gfx headless).
                view.BackdropBlurEnabled = true;
                view.RefreshBackdropBlur(cam);

                // Closing releases canvas and any GPU backdrop resources.
                view.Close();
                yield return null;
                Assert.That(view.IsOpen, Is.False);
                Assert.That(root.GetComponentsInChildren<Canvas>(true), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(root);
            }
        }

        [UnityTest]
        public IEnumerator Polish162_RichTextSanitize_DuplicateCollapse_GhostAccept_DefaultPos_AndDistinctChips()
        {
            var root = new GameObject("NativeConsole_Polish162");
            IDisposable cmdLease = null;
            string capturedClipboard = null;
            try
            {
                var host = root.AddComponent<ConsoleHost>();
                host.StartupMode = ConsoleStartupMode.OnDemand;
                var view = root.AddComponent<NativeConsole>();
                view.ReleaseViewOnClose = true;
                view.KeyboardShortcutEnabled = false;
                view.CopyToClipboard = s => capturedClipboard = s;
                view.PreferredSize = new Vector2(720f, 410f);
                view.DefaultPosition = new Vector2(120f, 88f);
                host.Initialize();

                cmdLease = host.Registry.Register("p162", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("p162.weapon", "pob-add-weapon", "p162", "切换武器",
                            new[] { new ConsoleParameter("weaponId", typeof(string)) }),
                        (_, args, _) => Task.FromResult(ConsoleResult.Success("equipped " + args.Get<string>(0))),
                        (_, _) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(new[]
                        {
                            new ConsoleCompletionItem("Extraction_Weapon_Primary_Katana", "Extraction_Weapon_Primary_Katana", "Extraction_Weapon_Primary_Katana"),
                            new ConsoleCompletionItem("Extraction_Weapon_Primary_Rifle", "Extraction_Weapon_Primary_Rifle", "Extraction_Weapon_Primary_Rifle"),
                            new ConsoleCompletionItem("Extraction_Weapon_Primary_Pistol", "Extraction_Weapon_Primary_Pistol", "Extraction_Weapon_Primary_Pistol")
                        }))
                });

                host.Session.Write(new ConsoleOutput("unity", ConsoleOutputLevel.Info, "<color=#8888FF>Scene Loaded</color>"));
                host.Session.Write(new ConsoleOutput("unity", ConsoleOutputLevel.Warning, "<color=yellow>Spam Warn</color>"));
                host.Session.Write(new ConsoleOutput("unity", ConsoleOutputLevel.Warning, "<color=yellow>Spam Warn</color>"));
                host.Session.Write(new ConsoleOutput("unity", ConsoleOutputLevel.Warning, "<color=yellow>Spam Warn</color>"));

                view.Open(ConsoleViewMode.Terminal);
                yield return null;
                yield return null;

                // 1) DefaultPosition & HeaderScrim applied cleanly.
                Assert.That(view.PanelPosition.x, Is.EqualTo(120f).Within(2f));
                Assert.That(view.PanelPosition.y, Is.EqualTo(88f).Within(2f));
                Assert.That(view.transform.Find("ZE Console/Panel/HeaderScrim"), Is.Not.Null);

                // 2) Rich text sanitized and 3 consecutive identical warnings collapsed into 1 row with [×3].
                var lines = view.transform.Find("ZE Console/Panel/Output/Viewport/Content")
                    .GetComponentsInChildren<Text>(false)
                    .Select(t => t.text)
                    .ToArray();
                Assert.That(lines.Length, Is.EqualTo(2));
                Assert.That(lines[0], Is.EqualTo("Scene Loaded"));
                Assert.That(lines[1], Is.EqualTo("Spam Warn  [×3]"));
                view.ClickOutputRow(0, doubleClick: false);
                Assert.That(capturedClipboard, Is.EqualTo("Scene Loaded"));
                Assert.That(view.RowSelectInputForTests, Is.Null);
                view.ClickOutputRow(0, doubleClick: true);
                Assert.That(view.RowSelectInputForTests, Is.Not.Null);
                Assert.That(view.RowSelectInputForTests.readOnly, Is.True);
                Assert.That(view.RowSelectInputForTests.text, Is.EqualTo("Scene Loaded"));
                Assert.That(view.DismissOrClose(), Is.False, "Esc while row selection overlay is open must dismiss selection only.");
                Assert.That(view.IsOpen, Is.True);
                Assert.That(view.RowSelectInputForTests, Is.Null);

                // Row selection overlay must also dismiss cleanly on non-drag panel size changes.
                view.ClickOutputRow(0, doubleClick: true);
                Assert.That(view.RowSelectInputForTests, Is.Not.Null);
                view.ResizePanel(new Vector2(640f, 380f));
                yield return null;
                Assert.That(view.RowSelectInputForTests, Is.Null, "ResizePanel must dismiss RowSelectOverlay.");
                view.ClickOutputRow(0, doubleClick: true);
                Assert.That(view.RowSelectInputForTests, Is.Not.Null);
                view.SetMaximized(true);
                yield return null;
                Assert.That(view.RowSelectInputForTests, Is.Null, "SetMaximized must dismiss RowSelectOverlay.");
                view.SetMaximized(false);
                view.ResizePanel(new Vector2(980f, 540f));
                yield return null;

                // 3) Inline ghost text appears for prefix match and accepts on RightArrow helper.
                view.InputField.text = "pob-add-w";
                view.InputField.caretPosition = "pob-add-w".Length;
                view.InputField.selectionAnchorPosition = "pob-add-w".Length;
                view.InputField.selectionFocusPosition = "pob-add-w".Length;
                double deadline = Time.realtimeSinceStartupAsDouble + 3d;
                while (string.IsNullOrEmpty(view.ActiveGhostTextForTests) && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;
                Assert.That(view.ActiveGhostTextForTests, Does.Contain("eapon"));
                Assert.That(view.AcceptGhostCompletionForTests(), Is.True);
                Assert.That(view.InputField.text, Is.EqualTo("pob-add-weapon"));
                Assert.That(view.ActiveGhostTextForTests, Is.Empty);

                // 4) Commands mode groups pob-add-weapon under economy and renders distinct tail-preserving chips.
                view.SetViewMode(ConsoleViewMode.Commands);
                yield return null;
                Assert.That(view.GetComponentsInChildren<Button>(false).Any(b => b.name == "CmdGroup_economy"), Is.True);
                var row = view.GetComponentsInChildren<Button>(false).Single(b => b.name == "CmdRow_p162.weapon");
                row.onClick.Invoke();
                yield return null;
                deadline = Time.realtimeSinceStartupAsDouble + 3d;
                string[] chipTexts = Array.Empty<string>();
                while (chipTexts.Length < 3 && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    chipTexts = view.GetComponentsInChildren<Button>(false)
                        .Where(b => b.name.StartsWith("Cand_", StringComparison.Ordinal) && b.name != "Cand_More")
                        .Select(b => b.GetComponentInChildren<Text>(true).text)
                        .ToArray();
                    yield return null;
                }
                Assert.That(chipTexts.Length, Is.EqualTo(3));
                Assert.That(chipTexts.Distinct().Count(), Is.EqualTo(3));
                Assert.That(chipTexts.Any(t => t.EndsWith("Katana")), Is.True);
                Assert.That(chipTexts.Any(t => t.EndsWith("Rifle")), Is.True);
                Assert.That(chipTexts.Any(t => t.EndsWith("Pistol")), Is.True);

                // 5) Icon-first status bar and form footer buttons preserve names and carry hover tooltips.
                var copyLast = view.transform.Find("ZE Console/Panel/VisualStatusBar/CopyLastCmd");
                var openLogs = view.transform.Find("ZE Console/Panel/VisualStatusBar/OpenLogs");
                var pinForm = view.GetComponentsInChildren<Button>(false).Single(b => b.name == "PinForm");
                var toTerm = view.GetComponentsInChildren<Button>(false).Single(b => b.name == "ToTerminal");
                Assert.That(copyLast, Is.Not.Null);
                Assert.That(openLogs, Is.Not.Null);
                Assert.That(copyLast.GetComponentInChildren<ConsoleIcon>(true), Is.Not.Null);
                Assert.That(openLogs.GetComponentInChildren<ConsoleIcon>(true), Is.Not.Null);
                Assert.That(pinForm.GetComponentInChildren<ConsoleIcon>(true), Is.Not.Null);
                Assert.That(toTerm.GetComponentInChildren<ConsoleIcon>(true), Is.Not.Null);

                // 6) Incremental multi-frame panel resize in Commands mode must accumulate width delta and re-ellipsize long command names.
                const string longCmdName = "pob-command-smooth-resize-test";
                var longCmd = ConsoleCommand.Create("p162.longresize", longCmdName, "p162.resize", "Resize check");
                using (host.Registry.Register("p162.resize", new[]
                {
                    new ConsoleBinding(longCmd, (_, _, _) => Task.FromResult(ConsoleResult.Success("ok")))
                }))
                {
                    view.ResizePanel(new Vector2(980f, 540f));
                    yield return null;
                    var wideRow = view.GetComponentsInChildren<Button>(false).Single(b => b.name == "CmdRow_p162.longresize");
                    Assert.That(wideRow.transform.Find("Name")?.GetComponent<Text>()?.text, Is.EqualTo(longCmdName),
                        "Command name should render un-ellipsized at wide 980px layout before incremental shrink.");
                    for (float w = 960f; w >= 720f; w -= 20f)
                    {
                        view.ResizePanel(new Vector2(w, 540f));
                        yield return null;
                    }
                    var longRow = view.GetComponentsInChildren<Button>(false).Single(b => b.name == "CmdRow_p162.longresize");
                    var nameLabel = longRow.transform.Find("Name")?.GetComponent<Text>();
                    var rowHint = longRow.GetComponent<ConsoleActionHint>();
                    Assert.That(nameLabel, Is.Not.Null);
                    Assert.That(nameLabel.text, Does.EndWith("…"), "Incremental drag-resize must re-ellipsize command row labels.");
                    Assert.That(rowHint, Is.Not.Null);
                    Assert.That(rowHint.Message, Does.Contain(longCmdName));
                }
            }
            finally
            {
                cmdLease?.Dispose();
                Object.DestroyImmediate(root);
            }
        }
    }
}
