using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;
using UnityEngine;

namespace ZeroEngine.EditorUI.Tests
{
    public sealed class EditorUiCoverageContractTests
    {
        [Serializable]
        private sealed class CoverageDocument
        {
            public int schemaVersion;
            public CoverageRecord[] records;
        }

        [Serializable]
        private sealed class CoverageRecord
        {
            public string targetId;
            public string descriptorFullId;
            public bool countsTowardModuleTotal;
            public string sourcePath;
            public string typeName;
            public string technology;
            public string migrationStatus;
            public string integrationMethod;
        }

        [Test]
        public void CoverageFixture_HasClosedUpstreamInventory()
        {
            var package = PackageInfo.FindForAssembly(typeof(EditorUiCoverageContractTests).Assembly);
            Assert.That(package, Is.Not.Null);
            var productionPath = Path.Combine(
                package.resolvedPath,
                "Editor",
                "EditorUiWindowCoverage.json");
            var fixturePath = Path.Combine(
                package.resolvedPath,
                "Tests",
                "Editor",
                "Fixtures",
                "EditorUiWindowCoverage.json");
            Assert.That(File.Exists(productionPath), Is.True, "Production EditorUiWindowCoverage.json must be retained for consumer-v1.");
            Assert.That(File.Exists(fixturePath), Is.True);
            CollectionAssert.AreEqual(File.ReadAllBytes(productionPath), File.ReadAllBytes(fixturePath),
                "Test fixture must stay byte-identical to retained Editor/EditorUiWindowCoverage.json.");

            var document = JsonUtility.FromJson<CoverageDocument>(File.ReadAllText(productionPath));

            Assert.That(document, Is.Not.Null);
            Assert.That(document.schemaVersion, Is.EqualTo(1));
            Assert.That(document.records, Has.Length.EqualTo(35));
            Assert.That(document.records.Count(record => record.countsTowardModuleTotal), Is.EqualTo(33));
            Assert.That(document.records.Count(record => !string.IsNullOrEmpty(record.descriptorFullId)), Is.EqualTo(33));
            Assert.That(document.records.Select(record => record.targetId).Distinct().Count(), Is.EqualTo(35));
            Assert.That(document.records.Select(record => record.typeName).Distinct().Count(), Is.EqualTo(34));
            Assert.That(document.records.All(record => record.migrationStatus == "migrated"), Is.True);
            Assert.That(document.records.All(record => !string.IsNullOrEmpty(record.sourcePath)), Is.True);
            Assert.That(document.records.All(record => !string.IsNullOrEmpty(record.integrationMethod)), Is.True);
            Assert.That(document.records.Single(record => record.targetId == "pob-mounted/data-toolkit").descriptorFullId, Is.Empty.Or.Null);
            var dashboardShell = document.records.Single(record => record.targetId == "dashboard-shell");
            Assert.That(dashboardShell.countsTowardModuleTotal, Is.False);
            Assert.That(dashboardShell.typeName, Is.EqualTo("ZeroEngine.Editor.ZeroEngineDashboard"));
            var dashboardAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, "ZeroEngine.Dashboard.Editor", StringComparison.Ordinal));
            if (dashboardAssembly != null)
            {
                Assert.That(
                    dashboardAssembly.GetType(dashboardShell.typeName, false),
                    Is.Not.Null,
                    "dashboard-shell typeName must resolve against the loaded ZeroEngine.Dashboard.Editor assembly.");
            }
            Assert.That(
                document.records.Where(record => record.descriptorFullId != null && record.descriptorFullId.Contains("formula-"))
                    .Select(record => record.typeName)
                    .Distinct()
                    .Single(),
                Is.EqualTo("ZeroEngine.Formula.Editor.FormulaWorkbenchWindow"));
        }
    }
}
