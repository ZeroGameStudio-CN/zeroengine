using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using ZeroEngine.Narrative.Editor.QuestProduction;

namespace ZeroEngine.Narrative.Tests.Editor.QuestProduction
{
    public sealed class ZEQuestAuditRunnerTests
    {
        [Test]
        public void Run_AggregatesProviderScannerAndLocalizationIssues()
        {
            var quest = new ZEQuestDescriptor
            {
                QuestId = "quest.alpha",
                TitleLocalizationKey = "Quest.quest.alpha.Title",
                Objectives = new[]
                {
                    new ZEQuestObjectiveDescriptor
                    {
                        ProgressKey = "kill.slime",
                        ExpectedLocalizationKey = "Quest.quest.alpha.Objective.kill.slime"
                    }
                }
            };

            var providerIssue = ZEQuestIssue.Create(
                ZEQuestIssueSeverity.Warning,
                ZEQuestIssueKind.QuestConfig,
                "quest.alpha",
                "provider issue");
            var scannerIssue = ZEQuestIssue.Create(
                ZEQuestIssueSeverity.Error,
                ZEQuestIssueKind.Trigger,
                "quest.alpha",
                "scanner issue");
            var scanner = new FakeScanner(
                scannerIssue,
                new ZEQuestReference { QuestId = "quest.alpha", Kind = ZEQuestReferenceKind.Accept });
            var backend = new FakeLocalizationBackend(new Dictionary<string, ZEQuestLocalizationStatus>
            {
                ["Quest.quest.alpha.Title"] = new ZEQuestLocalizationStatus(true, true),
                ["Quest.quest.alpha.Objective.kill.slime"] = new ZEQuestLocalizationStatus(false, false)
            });

            var report = new ZEQuestAuditRunner().Run(new ZEQuestAuditContext
            {
                QuestProvider = new FakeProvider(new[] { quest }, providerIssue),
                ReferenceScanners = new IZEQuestReferenceScanner[] { scanner },
                LocalizationBackend = backend,
                ReleasePolicy = new ZEQuestDefaultReleasePolicy()
            });

            Assert.That(report.Quests.Count, Is.EqualTo(1));
            Assert.That(report.References.Count, Is.EqualTo(1));
            Assert.That(report.Issues.Count, Is.EqualTo(3));
            Assert.That(report.CountIssues(ZEQuestIssueSeverity.Error), Is.EqualTo(2));
            Assert.That(report.CountIssues(ZEQuestIssueSeverity.Warning), Is.EqualTo(1));
        }

        [Test]
        public void Run_DoesNotAskLocalizationBackendForHiddenObjectiveKeys()
        {
            var quest = new ZEQuestDescriptor
            {
                QuestId = "quest.hidden",
                TitleLocalizationKey = "Quest.quest.hidden.Title",
                Objectives = new[]
                {
                    new ZEQuestObjectiveDescriptor
                    {
                        ProgressKey = "hidden.counter",
                        ExpectedLocalizationKey = "Quest.quest.hidden.Objective.hidden.counter",
                        IsHidden = true
                    }
                }
            };

            var backend = new RecordingLocalizationBackend();

            _ = new ZEQuestAuditRunner().Run(new ZEQuestAuditContext
            {
                QuestProvider = new FakeProvider(new[] { quest }),
                LocalizationBackend = backend,
                ReleasePolicy = new ZEQuestDefaultReleasePolicy()
            });

            CollectionAssert.Contains(backend.RequestedKeys, "Quest.quest.hidden.Title");
            CollectionAssert.DoesNotContain(backend.RequestedKeys, "Quest.quest.hidden.Objective.hidden.counter");
        }

        [Test]
        public void LocalizationAudit_EnumeratesTitleVisibleObjectiveAndGlobalKeys()
        {
            var quest = new ZEQuestDescriptor
            {
                QuestId = "quest.localization",
                TitleLocalizationKey = "Quest.quest.localization.Title",
                Objectives = new[]
                {
                    new ZEQuestObjectiveDescriptor
                    {
                        ProgressKey = "visible",
                        ExpectedLocalizationKey = "Quest.quest.localization.Objective.visible"
                    },
                    new ZEQuestObjectiveDescriptor
                    {
                        ProgressKey = "hidden",
                        ExpectedLocalizationKey = "Quest.quest.localization.Objective.hidden",
                        IsHidden = true
                    }
                }
            };

            var globalKeys = new[]
            {
                new ZEQuestLocalizationKey("Quest.Alert.Accepted", string.Empty, ZEQuestLocalizationKeyKind.Alert),
                new ZEQuestLocalizationKey("Quest.State.Active", string.Empty, ZEQuestLocalizationKeyKind.State)
            };

            var keys = ZEQuestLocalizationAudit.EnumerateExpectedKeys(new[] { quest }, globalKeys);

            CollectionAssert.AreEqual(
                new[]
                {
                    "Quest.quest.localization.Title",
                    "Quest.quest.localization.Objective.visible",
                    "Quest.Alert.Accepted",
                    "Quest.State.Active"
                },
                ToKeyArray(keys));
        }

        [Test]
        public void LocalizationAudit_EnsureExpectedKeysDelegatesToBackend()
        {
            var quest = new ZEQuestDescriptor
            {
                QuestId = "quest.sync",
                TitleLocalizationKey = "Quest.quest.sync.Title",
                Objectives = new[]
                {
                    new ZEQuestObjectiveDescriptor
                    {
                        ProgressKey = "visible",
                        ExpectedLocalizationKey = "Quest.quest.sync.Objective.visible"
                    }
                }
            };
            var backend = new RecordingLocalizationBackend();

            var result = ZEQuestLocalizationAudit.EnsureExpectedKeys(
                new[] { quest },
                backend,
                Array.Empty<ZEQuestLocalizationKey>(),
                ZEQuestLocalizationSyncMode.CsvAndTable);

            Assert.That(result.CsvKeysAdded, Is.EqualTo(2));
            Assert.That(backend.LastSyncMode, Is.EqualTo(ZEQuestLocalizationSyncMode.CsvAndTable));
            CollectionAssert.AreEqual(
                new[] { "Quest.quest.sync.Title", "Quest.quest.sync.Objective.visible" },
                ToKeyArray(backend.SyncedKeys));
        }

        [Test]
        public void GraphBuilder_BuildsQuestReferenceAndLocalizationEdges()
        {
            var quest = new ZEQuestDescriptor
            {
                QuestId = "quest.alpha",
                TitleLocalizationKey = "Quest.quest.alpha.Title",
                Objectives = new[]
                {
                    new ZEQuestObjectiveDescriptor
                    {
                        ProgressKey = "kill.slime",
                        EventName = "Quest.EntityKilled",
                        TargetId = "slime",
                        ExpectedLocalizationKey = "Quest.quest.alpha.Objective.kill.slime"
                    }
                }
            };
            var reference = new ZEQuestReference
            {
                Kind = ZEQuestReferenceKind.Progress,
                SourceKind = ZEQuestReferenceSourceKind.Prefab,
                QuestId = "quest.alpha",
                EventName = "Quest.EntityKilled",
                TargetId = "slime",
                AssetPath = "Assets/Room.prefab",
                ObjectPath = "Room/Trigger"
            };

            var graph = new ZEQuestGraphBuilder().Build(
                new[] { quest },
                new[] { reference },
                Array.Empty<ZEQuestLocalizationKey>());

            Assert.That(graph.Nodes.Count(node => node.Kind == ZEQuestNodeKind.Quest), Is.EqualTo(1));
            Assert.That(graph.Nodes.Any(node => node.Kind == ZEQuestNodeKind.Objective), Is.True);
            Assert.That(graph.Nodes.Any(node => node.Kind == ZEQuestNodeKind.Trigger), Is.True);
            Assert.That(graph.Nodes.Any(node => node.Kind == ZEQuestNodeKind.LocalizationKey), Is.True);
            Assert.That(graph.Edges.Any(edge => edge.Kind == ZEQuestEdgeKind.Progresses), Is.True);
            Assert.That(graph.Edges.Any(edge => edge.Kind == ZEQuestEdgeKind.Localizes), Is.True);
        }

        [Test]
        public void GraphBuilder_ReportsMissingReferenceAndDependencyCycle()
        {
            var first = new ZEQuestDescriptor
            {
                QuestId = "quest.first",
                Dependencies = new[]
                {
                    new ZEQuestDependency
                    {
                        Kind = "NextQuest",
                        QuestId = "quest.first",
                        TargetQuestId = "quest.second"
                    }
                }
            };
            var second = new ZEQuestDescriptor
            {
                QuestId = "quest.second",
                Dependencies = new[]
                {
                    new ZEQuestDependency
                    {
                        Kind = "NextQuest",
                        QuestId = "quest.second",
                        TargetQuestId = "quest.first"
                    }
                }
            };
            var missingReference = new ZEQuestReference
            {
                Kind = ZEQuestReferenceKind.Accept,
                QuestId = "quest.missing",
                AssetPath = "Assets/Missing.prefab"
            };

            var graph = new ZEQuestGraphBuilder().Build(
                new[] { first, second },
                new[] { missingReference },
                Array.Empty<ZEQuestLocalizationKey>());

            Assert.That(graph.Issues.Any(issue => issue.Kind == ZEQuestIssueKind.Dependency), Is.True);
            Assert.That(graph.Issues.Any(issue => issue.Kind == ZEQuestIssueKind.RuntimeReference), Is.True);
        }

        private static string[] ToKeyArray(IReadOnlyList<ZEQuestLocalizationKey> keys)
        {
            var result = new string[keys.Count];
            for (var i = 0; i < keys.Count; i++)
                result[i] = keys[i].Key;
            return result;
        }

        private sealed class FakeProvider : IZEQuestDescriptorProvider
        {
            private readonly IReadOnlyList<ZEQuestDescriptor> quests;
            private readonly ZEQuestIssue[] issues;

            public FakeProvider(IReadOnlyList<ZEQuestDescriptor> quests, params ZEQuestIssue[] issues)
            {
                this.quests = quests;
                this.issues = issues ?? Array.Empty<ZEQuestIssue>();
            }

            public IReadOnlyList<ZEQuestDescriptor> GetQuests()
            {
                return quests;
            }

            public IReadOnlyList<ZEQuestIssue> GetIssues(IReadOnlyList<ZEQuestDescriptor> descriptors)
            {
                return issues;
            }
        }

        private sealed class FakeScanner : IZEQuestReferenceScanner
        {
            private readonly ZEQuestIssue issue;
            private readonly ZEQuestReference reference;

            public FakeScanner(ZEQuestIssue issue, ZEQuestReference reference)
            {
                this.issue = issue;
                this.reference = reference;
            }

            public IReadOnlyList<ZEQuestReference> Scan(IReadOnlyList<ZEQuestDescriptor> descriptors)
            {
                return new[] { reference };
            }

            public IReadOnlyList<ZEQuestIssue> GetIssues(
                IReadOnlyList<ZEQuestDescriptor> descriptors,
                IReadOnlyList<ZEQuestReference> references)
            {
                return new[] { issue };
            }
        }

        private class FakeLocalizationBackend : IZEQuestLocalizationBackend
        {
            private readonly IReadOnlyDictionary<string, ZEQuestLocalizationStatus> statuses;

            public FakeLocalizationBackend(IReadOnlyDictionary<string, ZEQuestLocalizationStatus> statuses)
            {
                this.statuses = statuses;
            }

            public virtual ZEQuestLocalizationStatus GetStatus(ZEQuestLocalizationKey key)
            {
                return statuses.TryGetValue(key.Key, out var status)
                    ? status
                    : new ZEQuestLocalizationStatus(false, false);
            }

            public virtual ZEQuestLocalizationSyncResult EnsureKeys(
                IEnumerable<ZEQuestLocalizationKey> keys,
                ZEQuestLocalizationSyncMode mode)
            {
                return ZEQuestLocalizationSyncResult.Empty;
            }

            public ZEQuestLocalizationExportResult ExportMissing(
                IEnumerable<ZEQuestLocalizationKey> keys,
                string path)
            {
                return new ZEQuestLocalizationExportResult(path, 0);
            }

            public ZEQuestLocalizationImportPreview PreviewImport(string path)
            {
                return new ZEQuestLocalizationImportPreview(path, Array.Empty<ZEQuestLocalizationKey>());
            }

            public ZEQuestLocalizationImportResult Import(ZEQuestLocalizationImportPreview preview)
            {
                return new ZEQuestLocalizationImportResult(0, 0);
            }
        }

        private sealed class RecordingLocalizationBackend : FakeLocalizationBackend
        {
            public readonly List<string> RequestedKeys = new List<string>();
            public readonly List<ZEQuestLocalizationKey> SyncedKeys = new List<ZEQuestLocalizationKey>();
            public ZEQuestLocalizationSyncMode LastSyncMode { get; private set; }

            public RecordingLocalizationBackend()
                : base(new Dictionary<string, ZEQuestLocalizationStatus>())
            {
            }

            public override ZEQuestLocalizationStatus GetStatus(ZEQuestLocalizationKey key)
            {
                RequestedKeys.Add(key.Key);
                return new ZEQuestLocalizationStatus(true, true);
            }

            public override ZEQuestLocalizationSyncResult EnsureKeys(
                IEnumerable<ZEQuestLocalizationKey> keys,
                ZEQuestLocalizationSyncMode mode)
            {
                LastSyncMode = mode;
                SyncedKeys.AddRange(keys);
                return new ZEQuestLocalizationSyncResult(SyncedKeys.Count, 0, 0);
            }
        }
    }
}
