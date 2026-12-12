using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class RendererOutlinePassTests
    {
        [Test]
        public void Registrations_AreIdempotent_AndReleasedIndependently()
        {
            var material = new Material(Shader.Find("Sprites/Default"));
            try
            {
                var pass = new RendererOutlinePass(material);
                var first = new List<Renderer>();
                var second = new List<Renderer>();
                Assert.That(pass.renderPassEvent, Is.EqualTo(RenderPassEvent.BeforeRenderingPostProcessing));
                Assert.That(pass.AddGroup(first), Is.True);
                Assert.That(pass.AddGroup(first), Is.False);
                Assert.That(pass.AddGroup(second), Is.True);
                Assert.That(pass.GroupCount, Is.EqualTo(2));
                Assert.That(pass.RemoveGroup(first), Is.True);
                Assert.That(pass.RemoveGroup(first), Is.False);
                Assert.That(pass.GroupCount, Is.EqualTo(1));
                Assert.That(pass.RemoveGroup(second), Is.True);
                Assert.That(pass.GroupCount, Is.Zero);
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void MissingComposite_IsRejectedBeforeRendering()
        {
            Assert.Throws<System.ArgumentNullException>(() => new RendererOutlinePass(null));
        }
    }
}
