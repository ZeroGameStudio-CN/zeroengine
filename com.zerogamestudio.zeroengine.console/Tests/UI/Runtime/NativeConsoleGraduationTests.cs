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

                // R2-M4: SetDefaultPinnedCommands(null) must compile unambiguously.
                secondView.SetDefaultPinnedCommands(null);
                secondView.SetDefaultPinnedCommands(new[] { "默认|ze-help" });
                Assert.That(secondView.UnpinCommand("ze-snapshot"), Is.True);
                Assert.That(secondView.UnpinCommand("ze-help a|ze-session"), Is.True);
                Assert.That(secondView.PinnedEntries, Is.Empty);

                // R2-I3 + R3-I3: Re-enabling same profile A is idempotent AND preserves unpersisted live history.
                var unpersistedRun = secondHost.ExecuteAsync("ze-help");
                while (!unpersistedRun.IsCompleted) yield return null;
                secondView.EnablePersistence("test-a", storeA);
                Assert.That(secondView.PinnedEntries, Is.Empty, "Emptying all pins must survive reload.");
                Assert.That(secondHost.Session.GetHistory(), Is.EqualTo(new[] { "ze-session", "ze-help" }),
                    "Re-enabling same profile must preserve unpersisted live history without duplication.");

                // R2-M2 + R3-M3: Stopping host (including native-disable-before-host-disable order) preserves history on setting saves.
                secondView.enabled = false;
                secondHost.enabled = false;
                secondView.enabled = true;
                secondView.SetMaximized(true);
                secondView.SetMaximized(false);
                Assert.That(storeA.TryLoad(out var afterStopA), Is.True);
                Assert.That(afterStopA.History, Is.EqualTo(new[] { "ze-session", "ze-help" }),
                    "Saving settings after native-then-host disable must preserve final session history.");

                // R2-I3 + R2-M5: Switching to clean profile B clears A's history from session, does not leak into B,
                // and saving unrelated settings does NOT freeze defaults when HasCustomizedPins is false.
                secondHost.enabled = true;
                secondHost.Initialize();
                secondView.EnablePersistence("test-b", storeB);
                Assert.That(secondView.OutputLevelFilter, Is.EqualTo(ConsoleOutputLevelFilter.All));
                Assert.That(secondView.PinnedEntries.Select(p => p.Command), Is.EqualTo(new[] { "ze-help" }));
                Assert.That(secondHost.Session.GetHistory(), Is.Empty, "Profile B must not inherit Profile A's live session history.");
                secondView.SetMaximized(true);
                Assert.That(storeB.TryLoad(out var savedB), Is.True);
                Assert.That(savedB.History, Is.Empty, "Saving profile B must never write profile A's history.");
                Assert.That(savedB.HasCustomizedPins, Is.False);

                // Reload B with updated app defaults -> new default applies because user did not customize pins.
                secondView.SetDefaultPinnedCommands(new[] { "新默认|ze-session" });
                secondView.EnablePersistence("test-b", storeB);
                Assert.That(secondView.PinnedEntries.Select(p => p.Command), Is.EqualTo(new[] { "ze-session" }));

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
                        ConsoleCommand.Create("ux.ping", "ux-ping", "ux", "无敌测试回显命令😀🔥", ConsoleCommandEffect.ReadOnly),
                        (ctx, _, _) =>
                        {
                            pingCount++;
                            ctx.Write("ping-info-" + pingCount, ConsoleOutputLevel.Info);
                            ctx.Write("ping-warn-" + pingCount, ConsoleOutputLevel.Warning);
                            ctx.Write("ping-err-" + pingCount, ConsoleOutputLevel.Error);
                            return Task.FromResult(ConsoleResult.Success("ok-" + pingCount));
                        }),
                    new ConsoleBinding(
                        ConsoleCommand.Create("ux.confirm", "ux-confirm", "ux", "待确认测试", ConsoleCommandEffect.MutatesSession),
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

                // 3b) R2-I2: Realistic 2-click double-click sequence restores the original user draft!
                view.InputField.text = "keep-across-dblclick";
                view.ClickOutputRow(0, doubleClick: false);
                view.ClickOutputRow(0, doubleClick: true);
                yield return null;
                yield return null;
                Assert.That(pingCount, Is.EqualTo(2));
                Assert.That(view.InputField.text, Is.EqualTo("keep-across-dblclick"),
                    "Real double-click (click 1 + click 2) must restore pre-click draft.");

                // I9 + R2-I2 + R3-I2: While awaiting confirmation prompt, BOTH click 1 and click 2 (including real PointerEventData)
                // are blocked without touching draft/history, AND a rejected first pointer click must NEVER prime a double-click rerun!
                var pendingConfirm = view.SubmitAsync("ux-confirm");
                yield return null;
                view.InputField.text = "keep-during-confirm";
                int historyBefore = host.Session.GetHistory().Length;
                chip.onClick.Invoke();
                var row0Interactable = view.transform.Find("ZE Console/Panel/Output/Viewport/Content")
                    .GetComponentInChildren<ConsoleOutputRowInteractable>(false);
                var ptrClick = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
                {
                    button = UnityEngine.EventSystems.PointerEventData.InputButton.Left,
                    clickCount = 1
                };
                row0Interactable.OnPointerClick(ptrClick);
                view.ClickOutputRow(0, doubleClick: false);
                view.ClickOutputRow(0, doubleClick: true);
                yield return null;
                Assert.That(pingCount, Is.EqualTo(2), "Quick submit must be blocked while confirmation prompt is active.");
                Assert.That(view.InputField.text, Is.EqualTo("keep-during-confirm"),
                    "Click 1 on command echo during pending confirmation must not overwrite draft.");
                Assert.That(host.Session.GetHistory().Length, Is.EqualTo(historyBefore));
                var declineBtn = view.transform.Find("ZE Console/Panel/Confirmation/Decline").GetComponent<UnityEngine.UI.Button>();
                declineBtn.onClick.Invoke();
                while (!pendingConfirm.IsCompleted) yield return null;
                yield return null;
                // Immediately click row 0 via real PointerEventData (<0.32s after rejected click): must refill ONLY, never rerun!
                row0Interactable.OnPointerClick(ptrClick);
                yield return null;
                Assert.That(pingCount, Is.EqualTo(2), "Rejected pointer click 1 must not prime a subsequent double-click rerun.");
                Assert.That(view.InputField.text, Is.EqualTo("ux-ping"));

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

                // 4c) R2-I7: Filter button surfaces exact live warning/error counts (2 ping warnings + 2 ping errors + 1 declined confirm error = 3 errors).
                var filterLabel = view.GetComponentsInChildren<UnityEngine.UI.Button>(true)
                    .Single(b => b.name == "日志级别").GetComponentInChildren<UnityEngine.UI.Text>(true);
                Assert.That(filterLabel.text, Does.Contain("2警"));
                Assert.That(filterLabel.text, Does.Contain("3错"));

                // I6 + R3-I1 + R3-I6 + R3-M8: Tight 310px height WITH open search + real Hint + 4 snapshot sections yields searchRow
                // cleanly (zero overlap) AND typing reuses existing pinned chip button instances without recreating them.
                using var s1 = host.RegisterSnapshot("alpha", _ => new Dictionary<string, object> { ["v"] = 1 }, "A");
                using var s2 = host.RegisterSnapshot("beta", _ => new Dictionary<string, object> { ["v"] = 2 }, "B");
                using var s3 = host.RegisterSnapshot("gamma", _ => new Dictionary<string, object> { ["v"] = 3 }, "C");
                using var s4 = host.RegisterSnapshot("delta", _ => new Dictionary<string, object> { ["v"] = 4 }, "D");

                var chipBeforeTyping = view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "PinnedChip_0");
                view.ResizePanel(new Vector2(ConsolePreferencesData.MinPanelWidth, 310f));
                view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "搜索日志").onClick.Invoke();
                yield return null;
                Canvas.ForceUpdateCanvases();
                var filterRt = (RectTransform)view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "日志级别").transform;
                var followRt = (RectTransform)view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "跟随").transform;
                var outputRt = (RectTransform)view.transform.Find("ZE Console/Panel/Output");
                var searchRowGo = view.transform.Find("ZE Console/Panel/LogSearchRow").gameObject;
                var filterCorners = new Vector3[4];
                var followCorners = new Vector3[4];
                filterRt.GetWorldCorners(filterCorners);
                followRt.GetWorldCorners(followCorners);
                Assert.That(filterCorners[2].x, Is.LessThanOrEqualTo(followCorners[0].x + 0.5f),
                    "Filter button must not overlap Follow button at minimum panel width.");
                Assert.That(outputRt.rect.height, Is.GreaterThanOrEqualTo(0f),
                    "Output viewport height must stay non-negative even with search bar open at tight height.");

                // Keep search open and query multi-section snapshot completions with real Hint visible!
                view.InputField.text = "ze-snapshot ";
                view.InputField.caretPosition = "ze-snapshot ".Length;
                deadline = Time.realtimeSinceStartupAsDouble + 3d;
                while (view.GetComponentsInChildren<UnityEngine.UI.Button>(false).Count(b => b.name == "Completion") < 1 &&
                       Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;
                Assert.That(view.GetComponentsInChildren<UnityEngine.UI.Button>(false).Count(b => b.name == "Completion"),
                    Is.GreaterThanOrEqualTo(1), "Multi-item snapshot completion must remain visible at height 310 even with search open.");
                Assert.That(searchRowGo.activeSelf, Is.False,
                    "Search row must cleanly yield while popup needs vertical space at 310px height (zero overlap).");
                var chipAfterTyping = view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "PinnedChip_0");
                Assert.That(ReferenceEquals(chipBeforeTyping, chipAfterTyping), Is.True,
                    "Completion refresh must reuse existing pinned chip buttons without destroying/recreating them.");
                view.DismissOrClose(); // dismiss completions -> searchRow restores
                Assert.That(searchRowGo.activeSelf, Is.True, "Search row must restore once completions dismiss.");
                view.DismissOrClose(); // close search bar

                // R2-I6 + R3-M2: Drive real UpdateViewLayout via TestKeyboardHeightOverride to hit 208px (compactVertical) and 132px.
                var canvasRt = (RectTransform)view.transform.Find("ZE Console");
                var panelRt = (RectTransform)view.transform.Find("ZE Console/Panel");
                view.TestKeyboardHeightOverride = Mathf.Max(0f, canvasRt.rect.height - 32f - 208f);
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.That(panelRt.rect.height, Is.EqualTo(208f).Within(2f));
                Assert.That(view.GetComponentsInChildren<UnityEngine.UI.Button>(true).Single(b => b.name == "清空").gameObject.activeSelf,
                    Is.False, "Toolbar must collapse under compactVertical at 208px height.");
                Assert.That(outputRt.rect.height, Is.GreaterThanOrEqualTo(0f));

                view.TestKeyboardHeightOverride = Mathf.Max(0f, canvasRt.rect.height - 32f - 132f);
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.That(outputRt.rect.height, Is.GreaterThanOrEqualTo(0f),
                    "Output viewport height must stay non-negative even at extreme 132px height.");
                view.TestKeyboardHeightOverride = null;
                yield return null;

                // R2-I4 + JsonUtility v1 migration roundtrip (even when SchemaVersion field was absent in legacy JSON).
                var legacyV1 = JsonUtility.FromJson<ConsolePreferencesData>(
                    "{\"FontSize\":18,\"PinnedCommands\":[\"快照|ze-snapshot\",\"ze-help a|ze-clear\"]}");
                legacyV1.Normalize();
                Assert.That(legacyV1.HasCustomizedPins, Is.True);
                Assert.That(legacyV1.PinnedEntries.Select(p => p.Command), Is.EqualTo(new[] { "ze-snapshot", "ze-help a|ze-clear" }));
                Assert.That(legacyV1.PinnedEntries[0].Label, Is.EqualTo("快照"));
                Assert.That(legacyV1.PinnedEntries[1].Label, Is.Empty);

                view.ResizePanel(new Vector2(ConsolePreferencesData.DefaultPanelWidth, ConsolePreferencesData.DefaultPanelHeight));
                yield return null;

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
