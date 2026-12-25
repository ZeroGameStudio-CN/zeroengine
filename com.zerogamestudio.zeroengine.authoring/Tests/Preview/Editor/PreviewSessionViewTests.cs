using System;
using NUnit.Framework;
using UnityEngine.UIElements;
using ZeroEngine.Preview.Editor;

namespace ZeroEngine.Preview.Tests
{
    public sealed class PreviewSessionViewTests
    {
        [Test]
        public void OpeningDoesNotRegisterOrEnableTheGate()
        {
            var unique = "ze-test-" + Guid.NewGuid().ToString("N");
            var declaration = new FeatureGateDescriptor(unique, "Isolated sample");
            Assert.IsFalse(FeatureGateRuntime.TryGet(unique, out _));
            var view = PreviewSessionView.Build(declaration);
            Assert.IsFalse(FeatureGateRuntime.TryGet(unique, out _));
            Assert.IsFalse(FeatureGateRuntime.IsEnabled(unique));
            Assert.AreEqual("关闭", view.Q("preview-session-current").Q<Label>(className: "ze-number").text);
            Assert.IsNull(view.Q<Button>());
        }
    }
}
