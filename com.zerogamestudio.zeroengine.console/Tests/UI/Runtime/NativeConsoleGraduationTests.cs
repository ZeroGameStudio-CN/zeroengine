using System;
using System.Collections;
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
        public IEnumerator Persistence_RestoresHistoryPinsLayoutAndLogFilterAcrossInstances()
        {
            var store = new InMemoryConsolePreferencesStore();
            var firstRoot = new GameObject("NativeConsole_First");
            GameObject secondRoot = null;
            try
            {
                var firstHost = firstRoot.AddComponent<ConsoleHost>();
                var firstView = firstRoot.AddComponent<NativeConsole>();
                firstView.EnablePersistence("test-profile", store);
                firstView.Open();
                yield return null;

                var exec = firstView.SubmitAsync("ze-session");
                while (!exec.IsCompleted) yield return null;
                firstView.PinCommand("快照|ze-snapshot");
                firstView.SetOutputLevelFilter(ConsoleOutputLevelFilter.WarningsAndErrors);
                firstView.SetPanelPosition(new Vector2(90f, 64f));
                firstView.ResizePanel(new Vector2(720f, 410f));
                firstView.Close();
                Object.DestroyImmediate(firstRoot);
                firstRoot = null;

                Assert.That(store.SaveCount, Is.GreaterThan(0));

                secondRoot = new GameObject("NativeConsole_Second");
                var secondHost = secondRoot.AddComponent<ConsoleHost>();
                var secondView = secondRoot.AddComponent<NativeConsole>();
                secondView.EnablePersistence("test-profile", store);
                secondView.Open();
                yield return null;
                yield return null;

                Assert.That(secondHost.Session.GetHistory(), Does.Contain("ze-session"));
                Assert.That(secondView.PinnedCommands, Is.EqualTo(new[] { "快照|ze-snapshot" }));
                Assert.That(secondView.OutputLevelFilter, Is.EqualTo(ConsoleOutputLevelFilter.WarningsAndErrors));
                Assert.That(secondView.PreferredSize, Is.EqualTo(new Vector2(720f, 410f)));
                Assert.That(secondView.PanelPosition.x, Is.EqualTo(90f).Within(2f));
                Assert.That(secondView.PanelPosition.y, Is.EqualTo(64f).Within(2f));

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
        public IEnumerator PinnedQuickBar_LogFilter_AndOutputRowClickCopyOrRerun_WorkEndToEnd()
        {
            var root = new GameObject("NativeConsole_UxSuite");
            IDisposable module = null;
            int pingCount = 0;
            try
            {
                var host = root.AddComponent<ConsoleHost>();
                var view = root.AddComponent<NativeConsole>();
                host.Initialize();
                module = host.Registry.Register("ux", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("ux.ping", "ux-ping", "ux", "无敌测试回显命令", effect: ConsoleCommandEffect.ReadOnly),
                        (ctx, _, _) =>
                        {
                            pingCount++;
                            ctx.Write("ping-info-" + pingCount, ConsoleOutputLevel.Info);
                            ctx.Write("ping-warn-" + pingCount, ConsoleOutputLevel.Warning);
                            ctx.Write("ping-err-" + pingCount, ConsoleOutputLevel.Error);
                            return Task.FromResult(ConsoleResult.Success("ok-" + pingCount));
                        })
                });
                view.SetDefaultPinnedCommands(new[] { "测试|ux-ping" });
                view.Open();
                yield return null;

                // 1) Click pinned chip executes command in 1 click.
                var chip = view.GetComponentsInChildren<UnityEngine.UI.Button>(true)
                    .FirstOrDefault(b => b.name == "PinnedChip_0");
                Assert.That(chip, Is.Not.Null);
                Assert.That(chip.GetComponentInChildren<UnityEngine.UI.Text>(true).text, Is.EqualTo("★ 测试"));
                chip.onClick.Invoke();
                yield return null;
                yield return null;
                Assert.That(pingCount, Is.EqualTo(1));

                // 2) Log level filter restricts both view and GetFilteredOutputText().
                view.SetOutputLevelFilter(ConsoleOutputLevelFilter.ErrorsOnly);
                yield return null;
                string errOnly = view.GetFilteredOutputText();
                Assert.That(errOnly, Does.Contain("ping-err-1"));
                Assert.That(errOnly, Does.Not.Contain("ping-warn-1"));
                Assert.That(errOnly, Does.Not.Contain("ping-info-1"));

                // 3) Click normal output row copies exact line; click '> ux-ping' refills; double-click reruns.
                view.ClickOutputRow(0, doubleClick: false);
                Assert.That(GUIUtility.systemCopyBuffer, Is.EqualTo("ping-err-1"));

                view.SetOutputLevelFilter(ConsoleOutputLevelFilter.All);
                yield return null;
                // Row 0 is "> ux-ping"
                view.ClickOutputRow(0, doubleClick: false);
                Assert.That(view.InputField.text, Is.EqualTo("ux-ping"));
                Assert.That(pingCount, Is.EqualTo(1));

                view.ClickOutputRow(0, doubleClick: true);
                yield return null;
                yield return null;
                Assert.That(pingCount, Is.EqualTo(2));

                // 4) Chinese description fuzzy completion shows Chinese summary and applies command.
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
                Assert.That(suggestion.GetComponent<UnityEngine.UI.RectMask2D>(), Is.Not.Null,
                    "Completion rows must mask horizontally so long CJK descriptions stay single-line.");
                var suggestionLabel = suggestion.GetComponentInChildren<UnityEngine.UI.Text>();
                Assert.That(suggestionLabel.horizontalOverflow, Is.EqualTo(HorizontalWrapMode.Overflow),
                    "Completion row label must use HorizontalWrapMode.Overflow so unbroken CJK descriptions never wrap onto a clipped line.");
                Assert.That(suggestionLabel.supportRichText, Is.True);
                Assert.That(suggestionLabel.text, Does.Contain("无敌测试回显命令"));

                // 4b) Layered Esc dismisses open completion menu first without closing the console,
                // then closes log search bar, and only then closes the console.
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

                // Re-trigger completion and click to apply.
                view.InputField.text = "无";
                view.InputField.text = "无敌";
                view.InputField.caretPosition = 2;
                deadline = Time.realtimeSinceStartupAsDouble + 3d;
                suggestion = null;
                while (!suggestion && Time.realtimeSinceStartupAsDouble < deadline)
                {
                    suggestion = view.GetComponentsInChildren<UnityEngine.UI.Button>()
                        .FirstOrDefault(b => b.name == "Completion" &&
                            b.GetComponentInChildren<UnityEngine.UI.Text>().text.Contains("ux-ping"));
                    yield return null;
                }
                Assert.That(suggestion, Is.Not.Null);
                suggestion.onClick.Invoke();
                Assert.That(view.InputField.text, Is.EqualTo("ux-ping"));

                // 5) Reopening with retained text keeps caret at end without opening a caret=0 dropdown.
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

                // 6) Maximize / restore expands panel across canvas and persists cleanly.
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
