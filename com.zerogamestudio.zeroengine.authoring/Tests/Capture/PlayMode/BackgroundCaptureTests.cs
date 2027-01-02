using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ZeroEngine.Capture.Tests
{
    public sealed class BackgroundCaptureTests
    {
        [UnityTest]
        public IEnumerator Recording_ProducesChangingFrames_AndRestoresState()
        {
            var cameraObject = new GameObject("ZE capture synthetic camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.red;
            var previousDelta = Time.captureDeltaTime;
            var previousBackground = Application.runInBackground;
            CaptureSession capture = null;
            try
            {
                capture = BackgroundCapture.Start(new CaptureOptions
                {
                    OutputRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineCaptureTests"),
                    Width = 64, Height = 64, MaximumFrames = 120, OutputMode = CaptureOutputMode.PngSequence
                }, () => camera);
                Assert.Throws<InvalidOperationException>(() => BackgroundCapture.Start(
                    new CaptureOptions { OutputRoot = Path.GetTempPath() }, () => camera));
                var deadline = Time.realtimeSinceStartup + 15f;
                while (capture.FrameCount < 4 && capture.IsRecording && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.GreaterOrEqual(capture.FrameCount, 4, capture.Error);
                var redFrame = Path.Combine(capture.DirectoryPath, "recording-0000.png");
                camera.backgroundColor = Color.blue;
                var next = capture.FrameCount + 4;
                while (capture.FrameCount < next && capture.IsRecording && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.GreaterOrEqual(capture.FrameCount, next, capture.Error);
                capture.Complete();
                Assert.AreEqual("completed", capture.State, capture.Error);
                Assert.IsNull(BackgroundCapture.Current);
                Assert.AreEqual(previousDelta, Time.captureDeltaTime);
                Assert.AreEqual(previousBackground, Application.runInBackground);
                Assert.IsTrue(File.Exists(Path.Combine(capture.DirectoryPath, "capture.json")));
                AssertColor(redFrame, Color.red);
                AssertColor(Path.Combine(capture.DirectoryPath, "recording-" + (capture.FrameCount - 1).ToString("D4") + ".png"), Color.blue);
                Debug.Log("[ZE Capture Contract] " + capture.DirectoryPath);
            }
            finally
            {
                capture?.Dispose();
                Object.DestroyImmediate(cameraObject);
            }
        }

        [UnityTest]
        public IEnumerator Cancel_RemovesFrameCallback_AndAllowsNextSession()
        {
            var cameraObject = new GameObject("ZE capture cancellation camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            var options = new CaptureOptions
            {
                OutputRoot = Path.GetTempPath(), Width = 32, Height = 32, OutputMode = CaptureOutputMode.PngSequence
            };
            try
            {
                using (var first = BackgroundCapture.Start(options, () => camera))
                {
                    first.Cancel();
                    yield return null;
                    yield return null;
                    Assert.AreEqual(0, first.FrameCount);
                    Assert.IsFalse(File.Exists(Path.Combine(first.DirectoryPath, "capture.json")));
                }
                using (var second = BackgroundCapture.Start(options, () => camera))
                    second.Cancel();
                Assert.IsNull(BackgroundCapture.Current);

                float deltaBefore = Time.captureDeltaTime;
                var badMp4 = new CaptureOptions
                {
                    OutputRoot = Path.GetTempPath(), Width = 32, Height = 32,
                    OutputMode = CaptureOutputMode.Mp4Pipe, FfmpegPath = Path.Combine(Path.GetTempPath(), "missing-ffmpeg-" + Guid.NewGuid().ToString("N"))
                };
                Assert.Throws<InvalidOperationException>(() => BackgroundCapture.Start(badMp4, () => camera));
                Assert.IsNull(BackgroundCapture.Current);
                Assert.AreEqual(deltaBefore, Time.captureDeltaTime);
            }
            finally { Object.DestroyImmediate(cameraObject); }
        }

        [UnityTest]
        public IEnumerator DirectPipeMp4_ProducesValidMp4WithoutPngFrames()
        {
            if (!BackgroundCapture.IsMp4PipeAvailable())
                Assert.Ignore("ffmpeg is unavailable on PATH in this environment.");

            var cameraObject = new GameObject("ZE capture mp4 camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.green;
            CaptureSession capture = null;
            try
            {
                capture = BackgroundCapture.Start(new CaptureOptions
                {
                    OutputRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineCaptureTests"),
                    Width = 64, Height = 64, MaximumFrames = 60, OutputMode = CaptureOutputMode.Mp4Pipe, Crf = 18
                }, () => camera);
                var deadline = Time.realtimeSinceStartup + 15f;
                while (capture.FrameCount < 6 && capture.IsRecording && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.GreaterOrEqual(capture.FrameCount, 6, capture.Error);
                capture.Complete();
                Assert.AreEqual("completed", capture.State, capture.Error);
                Assert.IsTrue(capture.Codec == "h264_nvenc" || capture.Codec == "libx264", capture.Codec);
                Assert.IsTrue(File.Exists(capture.VideoPath), capture.VideoPath);
                Assert.Greater(new FileInfo(capture.VideoPath).Length, 0);
                Assert.AreEqual(0, Directory.GetFiles(capture.DirectoryPath, "*.png").Length);
                var manifestText = File.ReadAllText(Path.Combine(capture.DirectoryPath, "capture.json"));
                StringAssert.Contains("\"version\": 1", manifestText);
                StringAssert.Contains("\"completed\": true", manifestText);
                StringAssert.Contains("\"outputMode\": \"mp4_pipe\"", manifestText);
                StringAssert.Contains("\"video\": \"recording.mp4\"", manifestText);
                StringAssert.Contains("\"codec\": \"" + capture.Codec + "\"", manifestText);
                StringAssert.DoesNotContain("\"frames\":", manifestText);
            }
            finally
            {
                capture?.Dispose();
                Object.DestroyImmediate(cameraObject);
            }
        }

        [UnityTest]
        public IEnumerator DirectPipeMp4_CancelAfterFrames_DeletesPartialMp4AndRestoresTiming()
        {
            if (!BackgroundCapture.IsMp4PipeAvailable())
                Assert.Ignore("ffmpeg is unavailable on PATH in this environment.");

            var cameraObject = new GameObject("ZE capture mp4 cancel camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.yellow;
            var previousDelta = Time.captureDeltaTime;
            var previousBackground = Application.runInBackground;
            CaptureSession capture = null;
            try
            {
                capture = BackgroundCapture.Start(new CaptureOptions
                {
                    OutputRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineCaptureTests"),
                    Width = 64, Height = 64, MaximumFrames = 60, OutputMode = CaptureOutputMode.Mp4Pipe, Crf = 18
                }, () => camera);
                var deadline = Time.realtimeSinceStartup + 15f;
                while (capture.FrameCount < 3 && capture.IsRecording && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.GreaterOrEqual(capture.FrameCount, 3, capture.Error);
                capture.Cancel("playmode-cancel-test");
                Assert.AreEqual("cancelled", capture.State);
                Assert.AreEqual("", capture.VideoPath);
                Assert.IsNull(BackgroundCapture.Current);
                Assert.AreEqual(previousDelta, Time.captureDeltaTime);
                Assert.AreEqual(previousBackground, Application.runInBackground);
                Assert.IsFalse(File.Exists(Path.Combine(capture.DirectoryPath, "recording.mp4")));
                Assert.IsFalse(File.Exists(Path.Combine(capture.DirectoryPath, "capture.json")));
                Assert.IsTrue(File.Exists(Path.Combine(capture.DirectoryPath, "session.json")));
            }
            finally
            {
                capture?.Dispose();
                Object.DestroyImmediate(cameraObject);
            }
        }

        private static void AssertColor(string path, Color expected)
        {
            var texture = new Texture2D(2, 2);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(path)));
                var actual = texture.GetPixel(texture.width / 2, texture.height / 2);
                Assert.Less(Mathf.Abs(actual.r - expected.r), 0.1f);
                Assert.Less(Mathf.Abs(actual.b - expected.b), 0.1f);
            }
            finally { Object.DestroyImmediate(texture); }
        }
    }
}
