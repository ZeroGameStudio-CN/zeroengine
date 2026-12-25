using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Formula.Editor;
using UnityObject = UnityEngine.Object;

namespace ZeroEngine.Formula.Tests.Editor
{
    [TestFixture]
    public sealed class FormulaEditorPreviewTests
    {
        [Test]
        public void TryEvaluate_WithProfileProvider_UsesProfilePreviewValue()
        {
            var formula = ScriptableObject.CreateInstance<FormulaAsset>();

            try
            {
                SetFormulaAsset(formula, 1f, new[]
                {
                    FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Provider("preview.value")),
                });

                var profile = new FormulaEditorProfile(
                    "test",
                    "测试公式",
                    string.Empty,
                    string.Empty,
                    "测试公式",
                    new[]
                    {
                        new FormulaProviderDescriptor(
                            "preview.value",
                            "预览值",
                            "测试",
                            "预览 provider。",
                            4f,
                            Array.Empty<FormulaParameterDescriptor>()),
                    },
                    Array.Empty<FormulaPreviewInputDescriptor>());

                var success = FormulaEditorPreview.TryEvaluate(
                    formula,
                    profile,
                    FormulaDictionaryEvaluationContext.Empty,
                    out var value,
                    out var report);

                Assert.IsTrue(success, string.Join("\n", report.Diagnostics));
                Assert.AreEqual(5f, value);
                Assert.AreEqual(0, report.Diagnostics.Count);
            }
            finally
            {
                if (formula != null)
                    UnityObject.DestroyImmediate(formula);
            }
        }

        [Test]
        public void EvaluateCases_WithProviderParameterPreviewOverride_UsesScopedSnapshotValue()
        {
            var formula = ScriptableObject.CreateInstance<FormulaAsset>();
            var source = FormulaValueSource.Provider("stat.current", FormulaParameter.Int("statType", 5));

            try
            {
                SetFormulaAsset(formula, 1f, new[]
                {
                    FormulaStep.Create(FormulaOperationType.Add, source),
                });

                var profile = new FormulaEditorProfile(
                    "test",
                    "测试公式",
                    string.Empty,
                    string.Empty,
                    "测试公式",
                    new[]
                    {
                        new FormulaProviderDescriptor(
                            "stat.current",
                            "当前属性",
                            "属性",
                            "属性预览 provider。",
                            10f,
                            new[]
                            {
                                new FormulaParameterDescriptor(
                                    "statType",
                                    "属性类型",
                                    FormulaEditorParameterKind.Enum,
                                    true,
                                    "属性类型。"),
                            }),
                    },
                    Array.Empty<FormulaPreviewInputDescriptor>());

                var previewCase = new FormulaPreviewCase(
                    "runtime",
                    "运行时",
                    new FormulaPreviewValueSet(new[]
                    {
                        new FormulaPreviewValue("provider:stat.current|statType=i:5", 42f),
                    }),
                    string.Empty);

                var report = FormulaPreviewRunner.EvaluateCases(formula, profile, new[] { previewCase });

                Assert.AreEqual(1, report.Results.Count);
                Assert.IsTrue(report.Results[0].Succeeded, string.Join("\n", report.Results[0].Report.Diagnostics));
                Assert.AreEqual(43f, report.Results[0].Value);
            }
            finally
            {
                if (formula != null)
                    UnityObject.DestroyImmediate(formula);
            }
        }

        [Test]
        public void PreviewState_ResetToDefaults_RestoresProfileDefaultValues()
        {
            var profile = new FormulaEditorProfile(
                "test",
                "测试公式",
                string.Empty,
                string.Empty,
                "测试公式",
                Array.Empty<FormulaProviderDescriptor>(),
                new[]
                {
                    new FormulaPreviewInputDescriptor(
                        "level",
                        "等级",
                        FormulaPreviewInputKind.Int,
                        5f,
                        "玩家等级"),
                    new FormulaPreviewInputDescriptor(
                        "ratio",
                        "倍率",
                        FormulaPreviewInputKind.Float,
                        1.5f,
                        "倍率"),
                });
            var state = new FormulaEditorPreviewState();
            state.SetValue("level", 99f);
            state.SetValue("ratio", 8f);

            state.ResetToDefaults(profile);
            var values = state.ToValueSet(profile);

            Assert.AreEqual(5f, values.TryGetValue("level", out var level) ? level : -1f);
            Assert.AreEqual(1.5f, values.TryGetValue("ratio", out var ratio) ? ratio : -1f);
        }

        [Test]
        public void CollectPreviewFields_FindsNormalAndParameterizedNestedDependencies()
        {
            var root = ScriptableObject.CreateInstance<FormulaAsset>();
            var nested = ScriptableObject.CreateInstance<FormulaAsset>();

            try
            {
                SetFormulaAsset(nested, 0f, new[]
                {
                    FormulaStep.Create(
                        FormulaOperationType.Add,
                        FormulaValueSource.Provider("stat.current", FormulaParameter.Int("statType", 5))),
                });
                SetFormulaAsset(root, 0f, new[]
                {
                    FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Provider("resource.coin")),
                    FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Nested(nested)),
                });

                var profile = new FormulaEditorProfile(
                    "test",
                    "测试公式",
                    string.Empty,
                    string.Empty,
                    "测试公式",
                    new[]
                    {
                        new FormulaProviderDescriptor(
                            "resource.coin",
                            "金币",
                            "资源",
                            "金币。",
                            0f,
                            Array.Empty<FormulaParameterDescriptor>(),
                            "coin",
                            FormulaPreviewInputKind.Int),
                        new FormulaProviderDescriptor(
                            "stat.current",
                            "当前属性",
                            "属性",
                            "当前属性。",
                            10f,
                            new[]
                            {
                                new FormulaParameterDescriptor(
                                    "statType",
                                    "属性类型",
                                    FormulaEditorParameterKind.Enum,
                                    true,
                                    "属性类型。"),
                            }),
                    },
                    new[]
                    {
                        new FormulaPreviewInputDescriptor(
                            "coin", "金币", FormulaPreviewInputKind.Int, 0f, "金币。"),
                        new FormulaPreviewInputDescriptor(
                            "level", "等级", FormulaPreviewInputKind.Int, 1f, "等级。"),
                    });

                var related = FormulaEditorPreview.CollectPreviewFields(profile, new[] { root }, false);
                Assert.That(related.Select(field => field.Key), Does.Contain("coin"));
                Assert.That(
                    related.Select(field => field.Key),
                    Does.Contain("provider:stat.current|statType=i:5"));
                Assert.That(related.Select(field => field.Key), Does.Not.Contain("level"));
                Assert.That(related.Single(field => field.Key == "coin").Category, Is.EqualTo("资源"));
                Assert.That(
                    related.Single(field => field.Key.StartsWith("provider:stat.current")).DisplayName,
                    Does.Contain("属性类型=5"));

                var all = FormulaEditorPreview.CollectPreviewFields(profile, new[] { root }, true);
                Assert.That(all.Select(field => field.Key), Does.Contain("level"));

                var state = new FormulaEditorPreviewState();
                var scopedField = related.Single(field => field.Key.StartsWith("provider:stat.current"));
                state.SetValue(scopedField.Key, 42f);
                var values = state.ToValueSet(profile, related);
                Assert.That(values.TryGetValue(scopedField.Key, out var scopedValue), Is.True);
                Assert.That(scopedValue, Is.EqualTo(42f));
            }
            finally
            {
                UnityObject.DestroyImmediate(root);
                UnityObject.DestroyImmediate(nested);
            }
        }

        [Test]
        public void InspectorPreview_UsesCurrentHealthMaximumHealthAndBuffStacks()
        {
            var formula = ScriptableObject.CreateInstance<FormulaAsset>();
            try
            {
                var statParameter = new FormulaParameterDescriptor(
                    "statType", "属性类型", FormulaEditorParameterKind.Int, true, string.Empty);
                var buffParameter = new FormulaParameterDescriptor(
                    "buffId", "Buff ID", FormulaEditorParameterKind.String, true, string.Empty);
                var profile = new FormulaEditorProfile(
                    "inspector-test", "预览测试", string.Empty, string.Empty, "预览测试",
                    new[]
                    {
                        new FormulaProviderDescriptor("stat.current", "当前属性", "属性", string.Empty, 10f,
                            new[] { statParameter }),
                        new FormulaProviderDescriptor("stat.max", "最大属性", "属性", string.Empty, 100f,
                            new[] { statParameter }),
                        new FormulaProviderDescriptor("buff.stacks", "Buff 层数", "Buff", string.Empty, 1f,
                            new[] { buffParameter }),
                    },
                    new[] { new FormulaPreviewInputDescriptor("coin", "金币", FormulaPreviewInputKind.Int, 0f, string.Empty) });

                var health = FormulaParameter.Int("statType", 0);
                var buff = FormulaParameter.String("buffId", "test.buff");
                var currentSource = FormulaValueSource.Provider("stat.current", health);
                var maximumSource = FormulaValueSource.Provider("stat.max", health);
                var buffSource = FormulaValueSource.Provider("buff.stacks", buff);
                SetFormulaAsset(formula, 0f, new[]
                {
                    FormulaStep.Create(FormulaOperationType.Add, currentSource),
                    FormulaStep.Create(FormulaOperationType.Add, maximumSource),
                    FormulaStep.Create(FormulaOperationType.Add, buffSource),
                });

                var currentKey = FormulaEditorPreview.GetProviderPreviewInputKey(currentSource.ProviderId, currentSource.Parameters);
                var maximumKey = FormulaEditorPreview.GetProviderPreviewInputKey(maximumSource.ProviderId, maximumSource.Parameters);
                var buffKey = FormulaEditorPreview.GetProviderPreviewInputKey(buffSource.ProviderId, buffSource.Parameters);
                var fields = FormulaAssetInspector.CollectPreviewInputs(profile, formula);
                Assert.That(fields.Select(field => field.Key), Is.EquivalentTo(new[] { "coin", currentKey, maximumKey, buffKey }));

                var state = new FormulaEditorPreviewState();
                state.SetValue(currentKey, 10f);
                state.SetValue(maximumKey, 50f);
                state.SetValue(buffKey, 4f);
                Assert.That(FormulaEditorPreview.TryEvaluate(formula, profile, state.CreateContext(profile),
                    out var result, out var report), Is.True, string.Join("\n", report.Diagnostics));
                Assert.That(report.Steps.Select(step => step.StepValue), Is.EqualTo(new[] { 10f, 50f, 4f }));
                Assert.That(result, Is.EqualTo(64f));

                state.ResetToDefaults(profile, fields);
                Assert.That(FormulaEditorPreview.TryEvaluate(formula, profile, state.CreateContext(profile),
                    out _, out var resetReport), Is.True, string.Join("\n", resetReport.Diagnostics));
                Assert.That(resetReport.Steps.Select(step => step.StepValue), Is.EqualTo(new[] { 10f, 100f, 1f }));
            }
            finally
            {
                UnityObject.DestroyImmediate(formula);
            }
        }

        [Test]
        public void InspectorPreview_FollowsPlayModeValuesAndClearsStaleReports()
        {
            var formula = ScriptableObject.CreateInstance<FormulaAsset>();
            var inspector = (FormulaAssetInspector)UnityEditor.Editor.CreateEditor(formula, typeof(FormulaAssetInspector));
            try
            {
                var source = FormulaValueSource.Provider("stat.current", FormulaParameter.Int("statType", 0));
                SetFormulaAsset(formula, 0.1f, new[] { FormulaStep.Create(FormulaOperationType.Multiply, source) });
                var profile = new FormulaEditorProfile(
                    "live-test", "预览测试", string.Empty, string.Empty, "预览测试",
                    new[] { new FormulaProviderDescriptor("stat.current", "当前属性", "属性", string.Empty, 10f,
                        new[] { new FormulaParameterDescriptor("statType", "属性", FormulaEditorParameterKind.Int, true, string.Empty) }) },
                    Array.Empty<FormulaPreviewInputDescriptor>());

                var healthKey = FormulaEditorPreview.GetProviderPreviewInputKey(source.ProviderId, source.Parameters);
                float? currentHealth = null;
                profile.PlayModePreview = asset =>
                {
                    if (!currentHealth.HasValue)
                        return null;
                    var context = FormulaEditorPreview.CreateContext(profile,
                        new System.Collections.Generic.Dictionary<string, float> { [healthKey] = currentHealth.Value });
                    FormulaEditorPreview.TryEvaluate(asset, profile, context, out _, out var report);
                    return report;
                };

                inspector.RequestPreview();
                Assert.That(inspector.RefreshPreview(profile, false, 0).Result, Is.EqualTo(1f));

                // Switch modes before clicking so the previous Edit Mode result cannot masquerade as live data.
                Assert.That(inspector.RefreshPreview(profile, true, 1), Is.Null);
                inspector.RequestPreview();
                Assert.That(inspector.RefreshPreview(profile, true, 1), Is.Null);
                Assert.That(inspector.RequiresConstantRepaint(), Is.True);

                currentHealth = 50f;
                var full = inspector.RefreshPreview(profile, true, 2);
                Assert.That(full.Steps.Single().StepValue, Is.EqualTo(50f));
                Assert.That(full.Result, Is.EqualTo(5f));

                currentHealth = 23f;
                var damaged = inspector.RefreshPreview(profile, true, 3);
                Assert.That(damaged.Steps.Single().StepValue, Is.EqualTo(23f));
                Assert.That(damaged.Result, Is.EqualTo(2.3f).Within(0.001f));

                currentHealth = null;
                Assert.That(inspector.RefreshPreview(profile, true, 4), Is.Null);
                Assert.That(inspector.RefreshPreview(profile, false, 5), Is.Null);
                Assert.That(inspector.RequiresConstantRepaint(), Is.False);
                inspector.RequestPreview();
                Assert.That(inspector.RefreshPreview(profile, false, 6).Result, Is.EqualTo(1f));
            }
            finally
            {
                UnityObject.DestroyImmediate(inspector);
                UnityObject.DestroyImmediate(formula);
            }
        }

        [Test]
        public void TryEvaluate_WithRandomInteger_IsDeterministicAcrossTopLevelPreviews()
        {
            var formula = ScriptableObject.CreateInstance<FormulaAsset>();

            try
            {
                SetFormulaAsset(formula, 0f, new[]
                {
                    FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.RandomInteger(10, 20)),
                });

                Assert.IsTrue(FormulaEditorPreview.TryEvaluate(
                    formula,
                    null,
                    FormulaDictionaryEvaluationContext.Empty,
                    out var first,
                    out var firstReport), string.Join("\n", firstReport.Diagnostics));
                Assert.IsTrue(FormulaEditorPreview.TryEvaluate(
                    formula,
                    null,
                    FormulaDictionaryEvaluationContext.Empty,
                    out var second,
                    out var secondReport), string.Join("\n", secondReport.Diagnostics));

                Assert.AreEqual(first, second);
            }
            finally
            {
                if (formula != null)
                    UnityObject.DestroyImmediate(formula);
            }
        }

        [Test]
        public void GetProviderPreviewInputKey_ObjectParameter_TracksIdentityAndDestroyedNull()
        {
            var first = ScriptableObject.CreateInstance<FormulaAsset>();
            var second = ScriptableObject.CreateInstance<FormulaAsset>();
            var parameter = FormulaParameter.Object("owner", first);

            try
            {
                first.name = second.name = "same-name";
                var firstKey = FormulaEditorPreview.GetProviderPreviewInputKey("owner.value", new[] { parameter });
                var secondKey = FormulaEditorPreview.GetProviderPreviewInputKey(
                    "owner.value", new[] { FormulaParameter.Object("owner", second) });
                var nullKey = FormulaEditorPreview.GetProviderPreviewInputKey(
                    "owner.value", new[] { FormulaParameter.Object("owner", null) });

                Assert.AreNotEqual(firstKey, secondKey);
                Assert.AreNotEqual(firstKey, nullKey);
                first.name = "renamed";
                Assert.AreEqual(firstKey, FormulaEditorPreview.GetProviderPreviewInputKey("owner.value", new[] { parameter }));

                UnityObject.DestroyImmediate(first);
                Assert.AreEqual(nullKey, FormulaEditorPreview.GetProviderPreviewInputKey("owner.value", new[] { parameter }));
                Assert.AreEqual(secondKey, FormulaEditorPreview.GetProviderPreviewInputKey(
                    "owner.value", new[] { FormulaParameter.Object("owner", second) }));
            }
            finally
            {
                if (first != null)
                    UnityObject.DestroyImmediate(first);
                if (second != null)
                    UnityObject.DestroyImmediate(second);
            }
        }

        private static void SetFormulaAsset(FormulaAsset formula, float initialValue, FormulaStep[] steps)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(FormulaAsset).GetField("initialValue", flags)?.SetValue(formula, initialValue);
            typeof(FormulaAsset).GetField("steps", flags)?.SetValue(formula, new System.Collections.Generic.List<FormulaStep>(steps));
        }
    }
}
