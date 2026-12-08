using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.EditorUI.Tests
{
    public sealed class EditorUiInspectorTests
    {
        private sealed class TestConfig : ScriptableObject
        {
            public int priority;
            [HideInInspector] public bool hidden;
            public string summary;
            public int[] rewards;
        }

        private sealed class HiddenConfig : ScriptableObject
        {
            [HideInInspector] public bool hidden;
        }

        private TestConfig _config;

        [SetUp]
        public void SetUp()
        {
            _config = ScriptableObject.CreateInstance<TestConfig>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_config);
        }

        [Test]
        public void DefaultLayoutPreservesVisibleRootPropertyOrder()
        {
            using var data = new SerializedObject(_config);
            using var property = data.GetIterator();
            Assert.That(EditorUiInspector.MoveToField(property, enterChildren: true), Is.True);
            var paths = new List<string>();
            do
                paths.Add(property.propertyPath);
            while (EditorUiInspector.MoveToField(property));
            Assert.That(paths, Is.EqualTo(new[] { "priority", "summary", "rewards" }));
        }

        [Test]
        public void DefaultLayoutLeavesOutTheScriptForAnAssetWithoutVisibleFields()
        {
            var hiddenConfig = ScriptableObject.CreateInstance<HiddenConfig>();
            try
            {
                using var data = new SerializedObject(hiddenConfig);
                using var property = data.GetIterator();
                Assert.That(EditorUiInspector.MoveToField(property, enterChildren: true), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(hiddenConfig);
            }
        }

        [Test]
        public void GroupsConsumeFieldsOnceAndLeaveUnassignedFieldsVisible()
        {
            using var data = new SerializedObject(_config);
            var sections = EditorUiInspector.ResolveGroups(data, new[]
            {
                new EditorUiInspectorGroup("rules", "Rules", new[] { "rewards", "priority", "missing", "hidden" }, false),
                new EditorUiInspectorGroup("repeated", "Repeated", new[] { "priority" }),
            }, "Other");

            Assert.That(sections.Select(group => group.Title), Is.EqualTo(new[] { "Rules", "Other" }));
            Assert.That(sections[0].ExpandedByDefault, Is.False);
            Assert.That(sections[0].PropertyPaths, Is.EqualTo(new[] { "rewards", "priority" }));
            Assert.That(sections[1].PropertyPaths, Is.EqualTo(new[] { "summary" }));
        }

        [Test]
        public void DuplicateGroupKeysAreRejected()
        {
            using var data = new SerializedObject(_config);
            var groups = new[]
            {
                new EditorUiInspectorGroup("same", "First", new[] { "priority" }),
                new EditorUiInspectorGroup("same", "Second", new[] { "summary" }),
            };

            Assert.Throws<ArgumentException>(() => EditorUiInspector.ResolveGroups(data, groups, "Other"));
        }

        [TestCase(266f, 95.76f, false)]
        [TestCase(485f, 166f, true)]
        public void FieldLayoutUsesTheActualColumnWidth(float width, float labelWidth, bool wideMode)
        {
            var layout = EditorUiInspector.ResolveFieldLayout(width);

            Assert.That(layout.LabelWidth, Is.EqualTo(labelWidth).Within(0.01f));
            Assert.That(layout.WideMode, Is.EqualTo(wideMode));
        }
    }
}
