using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.Console.Unity;
using Object = UnityEngine.Object;

namespace ZeroEngine.Console.UI.Tests
{
    public sealed class NativeConsoleGraduationTests
    {
        [UnityTest]
        public IEnumerator Preferences_PersistAcrossSessions_SurviveOnDemandPreStart_AndIsolateProfiles()
        {
            var storeA = new InMemoryConsolePreferencesStore();
            var storeB = new InMemoryConsolePreferencesStore();
            GameObject firstRoot = null;
            GameObject secondRoot = null;
            try
            {
                firstRoot = new GameObject("NativeConsole_First");
                var firstHost = firstRoot.AddComponent<ConsoleHost>();
                var firstView = firstRoot.AddComponent<NativeConsole>();
                firstHost.Initialize();
                firstView.EnablePersistence("test-a", storeA);
                firstView.Open();
                yield return null;

                var run = firstView.SubmitAsync("ze-session");
                while (!run.IsCompleted) yield return null;

                // I2: Explicit labeled pin + raw command containing '|' must NOT split on '|'.
                Assert.That(firstView.PinCommand("快照", "ze-snapshot"), Is.True);
                Assert.That(firstView.PinCommand("ze-help a|ze-session"), Is.True);
                Assert.That(firstView.PinnedEntries.Select(p => p.Command),
                    Is.EqualTo(new[] { "ze-snapshot", "ze-help a|ze-session" }));

                firstView.SetOutputLevelFilter(ConsoleOutputLevelFilter.WarningsAndErrors);
                firstView.ResizePanel(new Vector2(720f, 410f));
                firstView.SetPanelPosition(new Vector2(90f, 64f));
                yield return null;
                firstView.Close();

                // I7: OnDemand host modifying settings BEFORE Open() must NOT overwrite persisted history with empty list.
                secondRoot = new GameObject("NativeConsole_Second");
                secondRoot.SetActive(false);
                var secondHost = secondRoot.AddComponent<ConsoleHost>();
                secondHost.StartupMode = ConsoleStartupMode.OnDemand;
                var secondView = secondRoot.AddComponent<NativeConsole>();
                secondRoot.SetActive(true);
                secondView.EnablePersistence("test-a", storeA);
                secondView.SetMaximized(true);
                secondView.SetMaximized(false);
                secondView.Open();
                yield return null;
                yield return null;

                Assert.That(secondHost.Session.GetHistory(), Does.Contain("ze-session"));
                Assert.That(secondView.PinnedEntries.Select(p => p.Command),
                    Is.EqualTo(new[] { "ze-snapshot", "ze-help a|ze-session" }));
                Assert.That(secondView.OutputLevelFilter, Is.EqualTo(ConsoleOutputLevelFilter.WarningsAndErrors));
                Assert.That(secondView.PreferredSize, Is.EqualTo(new Vector2(720f, 410f)));
                Assert.That(secondView.PanelPosition.x, Is.EqualTo(90f).Within(2f));
                Assert.That(secondView.PanelPosition.y, Is.EqualTo(64f).Within(2f));

                // M5: Unpinning all pins persists empty list across reload (does not resurrect defaults).
                secondView.SetDefaultPinnedCommands(new[] { "默认|ze-help" });
                Assert.That(secondView.UnpinCommand("ze-snapshot"), Is.True);
                Assert.That(secondView.UnpinCommand("ze-help a|ze-session"), Is.True);
                Assert.That(secondView.PinnedEntries, Is.Empty);

                secondView.EnablePersistence("test-a", storeA);
                Assert.That(secondView.PinnedEntries, Is.Empty, "Emptying all pins must survive reload.");

                // I7: Switching to clean profile B resets in-memory state cleanly without bleeding A's state.
                secondView.EnablePersistence("test-b", storeB);
                Assert.That(secondView.OutputLevelFilter, Is.EqualTo(ConsoleOutputLevelFilter.All));
                Assert.That(secondView.PinnedEntries.Select(p => p.Command), Is.EqualTo(new[] { "ze-help" }));

                secondView.SetMaximized(true);
                yield return null;
                Assert.That(secondView.IsMaximized, Is.True);
                secondView.ResetPanelLayout();
                yield return null;
                Assert.That(secondView.IsMaximized, Is.False);
                Assert.That(secondView.PreferredSize, Is.EqualTo(new Vector2(ConsolePreferencesData.DefaultPanelWidth, ConsolePreferencesData.DefaultPanelHeight)));
                Assert.That(secondView.PanelPosition.x, Is.EqualTo(16f).Within(2f));
                Assert.That(secondView.PanelPosition.y, Is.EqualTo(16f).Within(2f));
            }
            finally
            {
                if (firstRoot) Object.DestroyImmediate(firstRoot);
                if (secondRoot) Object.DestroyImmediate(secondRoot);
            }
        }

        [UnityTest]
        public IEnumerator PinnedQuickBar_LogFilter_OutputReplaySafety_ResponsiveLayout_AndInputGuards_WorkEndToEnd()
        {
            var root = new GameObject("NativeConsole_UxSuite");
            IDisposable module = null;
            int pingCount = 0;
            string capturedClipboard = null;
            try
            {
                var host = root.AddComponent<ConsoleHost>();
                var view = root.AddComponent<NativeConsole>();
                // M15: Never pollute OS clipboard during tests.
                view.CopyToClipboard = text => capturedClipboard = text;
                host.Initialize();
                module = host.Registry.Register("ux", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("ux.ping", "ux-ping", "ux", "无敌测试回显命令😀🔥", ConsoleCommandEffect.ReadOnly),
                        (ctx, _, _) =>
                        {
                            pingCount++;
                            ctx.Write("ping-info-" + pingCount, ConsoleOutputLevel.Info);
                            ctx.Write("ping-warn-" + pingCount, ConsoleOutputLevel.Warning);
                            ctx.Write("ping-err-" + pingCount, ConsoleOutputLevel.Error);
                            return Task.FromResult(ConsoleResult.Success("ok-" + pingCount));
                        }),
                    new ConsoleBinding(
                        new ConsoleCommand("ux.confirm", "ux-confirm", "ux", "待确认测试", ConsoleCommandEffect.MutatesSession),
                        async (ctx, _, _) =>
                        {
                            bool ok = await ctx.ConfirmAsync("Confirm action?");
                            return ok ? ConsoleResult.Success("confirmed") : ConsoleResult.Failure("declined", "declined");
                        })
                });
                view.SetDefaultPinnedCommands(new[] { "测试|ux-ping" });
                view.Open();
                yield return null;

                // 1) Click pinned chip executes command in 1 click without wiping existing draft.
                view.InputField.text = "draft-kept";
                var chip = view.GetComponentsInChildren<UnityEngine.UI.Button>(true)
                    .FirstOrDefault(b => b.name == "PinnedChip_0");
                Assert.That(chip, Is.Not.Null);
                Assert.That(chip.GetComponentInChildren<UnityEngine.UI.Text>(true).text, Is.EqualTo("★ 测试"));
                chip.onClick.Invoke();
                yield return null;
                yield return null;
                Assert.That(pingCount, Is.EqualTo(1));
                Assert.That(view.InputField.text, Is.EqualTo("draft-kept"), "Clicking a pinned chip must preserve user draft.");

                // I1: Ordinary log starting with "> " must NEVER execute on double-click; only copy.
                host.Session.Write(new ConsoleOutput("unity", ConsoleOutputLevel.Info, "> ux-ping"));
                host.Session.Write(default); // M13: default(ConsoleOutput) must not throw in RenderOutput.
                yield return null;
                var allEntries = host.Session.GetOutput();
                int fakeEchoIndex = Array.FindIndex(allEntries, e => e.Message == "> ux-ping" && !e.IsCommandEcho);
                Assert.That(fakeEchoIndex, Is.GreaterThan(0));
                view.ClickOutputRow(fakeEchoIndex, doubleClick: true);
                yield return null;
                Assert.That(pingCount, Is.EqualTo(1), "Ordinary log with '> ' prefix must never execute on double-click.");
                Assert.That(capturedClipboard, Is.EqualTo("> ux-ping"));

                // 2) Log level filter restricts both view and GetFilteredOutputText().
                view.SetOutputLevelFilter(ConsoleOutputLevelFilter.ErrorsOnly);
                yield return null;
                string errOnly = view.GetFilteredOutputText();
                Assert.That(errOnly, Does.Contain("ping-err-1"));
                Assert.That(errOnly, Does.Not.Contain("ping-warn-1"));
                Assert.That(errOnly, Does.Not.Contain("ping-info-1"));

                // 3) Click normal output row copies exact line; click real '> ux-ping' echo refills; double-click reruns.
                view.ClickOutputRow(0, doubleClick: false);
                Assert.That(capturedClipboard, Is.EqualTo("ping-err-1"));

                view.SetOutputLevelFilter(ConsoleOutputLevelFilter.All);
                yield return null;
                view.ClickOutputRow(0, doubleClick: false);
                Assert.That(view.InputField.text, Is.EqualTo("ux-ping"));
                Assert.That(pingCount, Is.EqualTo(1));

                view.ClickOutputRow(0, doubleClick: true);
                yield return null;
                yield return null;
                Assert.That(pingCount, Is.EqualTo(2));

                // I9: While awaiting confirmation prompt, pinned chip & echo double-click are blocked without touching draft/history.
                var pendingConfirm = view.SubmitAsync("ux-confirm");
                yield return null;
                view.InputField.text = "keep-during-confirm";
                int historyBefore = host.Session.GetHistory().Length;
                chip.onClick.Invoke();
                view.ClickOutputRow(0, doubleClick: true);
                yield return null;
                Assert.That(pingCount, Is.EqualTo(2), "Quick submit must be blocked while confirmation prompt is active.");
                Assert.That(view.InputField.text, Is.EqualTo("keep-during-confirm"));
                Assert.That(host.Session.GetHistory().Length, Is.EqualTo(historyBefore));
                var declineBtn = view.transform.Find("ZE Console/Panel/Confirmation/Decline").GetComponent<UnityEngine.UI.Button>();
                declineBtn.onClick.Invoke();
                while (!pendingConfirm.IsCompleted) yield return null;

                // 4) Chinese description fuzzy completion shows Chinese summary, escapes rich text, and never splits surrogates.
                view.InputField.text = "无敌";
                view.InputField.caretPosition = 2;
                double deadline = Time.realtimeSinceStartupAsDouble + 3d;
                UnityEngine.UI.Button suggestion = null;
                while (!suggestion && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    suggestion = view.GetComponentsInChildren<UnityEngine.UI.Button>()
                        .FirstOrDefault(b => b.name == "Completion" &&
                            b.GetComponentInChildren<UnityEngine.UI.Text>().text.Contains("ux-ping"));
                    yield return null;
                }
                Assert.That(suggestion, Is.Not.Null);
                Assert.That(suggestion.GetComponent<UnityEngine.UI.RectMask2D>(), Is.Not.Null);
                var suggestionLabel = suggestion.GetComponentInChildren<UnityEngine.UI.Text>();
                Assert.That(suggestionLabel.horizontalOverflow, Is.EqualTo(HorizontalWrapMode.Overflow));
                Assert.That(suggestionLabel.supportRichText, Is.True);
                Assert.That(suggestionLabel.text, Does.Contain("无敌测试回显命令"));

                // 4b) Layered Esc dismisses completion popup first, then search bar, and only then closes console.
                Assert.That(view.DismissOrClose(), Is.False, "First Esc must close completion popup, not console.");
                Assert.That(view.IsOpen, Is.True);
                view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "搜索日志").onClick.Invoke();
                Assert.That(view.DismissOrClose(), Is.False, "Esc while log search is open must close search bar, not console.");
                Assert.That(view.IsOpen, Is.True);

                // 4c) Filter button surfaces live warning/error counts cleanly.
                var filterLabel = view.GetComponentsInChildren<UnityEngine.UI.Button>(true)
                    .Single(b => b.name == "日志级别").GetComponentInChildren<UnityEngine.UI.Text>(true);
                Assert.That(filterLabel.text, Does.Contain("2警"));
                Assert.That(filterLabel.text, Does.Contain("2错"));

                // I6: Compact narrow window (MinPanelWidth x MinPanelHeight) with search open must have zero toolbar overlap and positive output height.
                view.ResizePanel(new Vector2(ConsolePreferencesData.MinPanelWidth, ConsolePreferencesData.MinPanelHeight));
                view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "搜索日志").onClick.Invoke();
                yield return null;
                Canvas.ForceUpdateCanvases();
                var filterRt = (RectTransform)view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "日志级别").transform;
                var followRt = (RectTransform)view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "跟随").transform;
                var outputRt = (RectTransform)view.transform.Find("ZE Console/Panel/Output");
                var filterCorners = new Vector3[4];
                var followCorners = new Vector3[4];
                filterRt.GetWorldCorners(filterCorners);
                followRt.GetWorldCorners(followCorners);
                Assert.That(filterCorners[2].x, Is.LessThanOrEqualTo(followCorners[0].x + 0.5f),
                    "Filter button must not overlap Follow button at minimum panel width.");
                Assert.That(outputRt.rect.height, Is.GreaterThan(0f),
                    "Output viewport height must stay positive even with search bar open at minimum height.");
                view.DismissOrClose(); // close search bar

                // 5) Reopening with retained text keeps caret at end without opening a caret=0 dropdown.
                view.InputField.text = "ux-ping";
                view.InputField.caretPosition = "ux-ping".Length;
                view.ReleaseViewOnClose = false;
                view.Close();
                view.Open();
                yield return null;
                yield return null;
                Assert.That(view.InputField.text, Is.EqualTo("ux-ping"));
                Assert.That(view.InputField.caretPosition, Is.EqualTo("ux-ping".Length));
                var reopenCompletions = view.GetComponentsInChildren<UnityEngine.UI.Button>(false)
                    .Where(b => b.name == "Completion")
                    .ToArray();
                Assert.That(reopenCompletions, Is.Empty,
                    "Reopening the console with retained text must not trigger a spurious caret=0 completion menu.");

                // 6) Maximize / restore expands panel cleanly and final Esc closes console.
                var panelRect = (RectTransform)view.transform.Find("ZE Console/Panel");
                float normalWidth = panelRect.sizeDelta.x;
                view.ToggleMaximized();
                yield return null;
                Assert.That(view.IsMaximized, Is.True);
                Assert.That(panelRect.sizeDelta.x, Is.GreaterThanOrEqualTo(normalWidth));
                view.ToggleMaximized();
                yield return null;
                Assert.That(view.IsMaximized, Is.False);
                Assert.That(view.DismissOrClose(), Is.True, "Esc with no popup/search must close console.");
                Assert.That(view.IsOpen, Is.False);
            }
            finally
            {
                module?.Dispose();
                Object.DestroyImmediate(root);
            }
        }
    }
}
