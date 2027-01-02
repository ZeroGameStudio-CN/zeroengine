using System;
using System.IO;
using UnityEngine;

namespace ZeroEngine.Capture
{
    public sealed class CaptureSession : IDisposable
    {
        private readonly CaptureOptions _options;
        private readonly Func<Camera> _camera;
        private readonly Func<Canvas[]> _overlays;
        private readonly CameraFrameWriter _writer;
        private readonly string _resolvedFfmpegPath;
        private FfmpegMp4PipeWriter _pipeWriter;
        private readonly float _previousCaptureDelta;
        private readonly bool _previousBackground;
        private int _lastTick;
        private int _simulationFrames;

        public string DirectoryPath { get; }
        public string VideoPath { get; private set; } = "";
        public string Codec { get; private set; } = "";
        public int FrameCount { get; private set; }
        public string State { get; private set; } = "recording";
        public string Error { get; private set; } = "";
        public bool IsRecording => State == "recording";

        internal CaptureSession(CaptureOptions options, Func<Camera> camera, Func<Canvas[]> overlays, string resolvedFfmpegPath = null)
        {
            _options = options;
            _camera = camera;
            _overlays = overlays;
            _resolvedFfmpegPath = resolvedFfmpegPath;
            DirectoryPath = Path.Combine(options.OutputRoot,
                DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            _previousCaptureDelta = Time.captureDeltaTime;
            _previousBackground = Application.runInBackground;
            _lastTick = Time.frameCount;
            _writer = new CameraFrameWriter(options.Width, options.Height);
            Time.captureDeltaTime = 1f / options.SimulationFramesPerSecond;
            Application.runInBackground = true;
        }

        internal void Tick()
        {
            if (!IsRecording) return;
            try
            {
                var frame = Time.frameCount;
                if (frame == _lastTick) return;
                if (frame != _lastTick + 1 || !Mathf.Approximately(Time.captureDeltaTime,
                        1f / _options.SimulationFramesPerSecond))
                    throw new InvalidOperationException("Capture cadence changed; partial output is not continuous evidence.");
                _lastTick = frame;
                _simulationFrames++;
                if (_simulationFrames % (_options.SimulationFramesPerSecond / _options.FramesPerSecond) != 0) return;
                if (_options.OutputMode == CaptureOutputMode.Mp4Pipe)
                {
                    var rawRgb = _writer.CaptureRawRgb24(_camera(), _overlays?.Invoke());
                    EnsurePipeWriter();
                    _pipeWriter.WriteFrame(rawRgb);
                }
                else
                {
                    _writer.Write(_camera(), _overlays?.Invoke(), Path.Combine(DirectoryPath,
                        _options.Label + "-" + FrameCount.ToString("D4") + ".png"));
                }
                FrameCount++;
                if (FrameCount >= _options.MaximumFrames) Cancel("frame-limit-reached");
            }
            catch (Exception exception)
            {
                Finish("failed", exception.ToString());
                Debug.LogException(exception);
            }
        }

        private void EnsurePipeWriter()
        {
            if (_pipeWriter != null) return;
            string ffmpeg = !string.IsNullOrEmpty(_resolvedFfmpegPath)
                ? _resolvedFfmpegPath
                : FfmpegMp4PipeWriter.ResolveFfmpegPath(_options.FfmpegPath);
            string mp4Path = Path.Combine(DirectoryPath, _options.Label + ".mp4");
            _pipeWriter = new FfmpegMp4PipeWriter(ffmpeg, mp4Path, _options.Width, _options.Height, _options.FramesPerSecond, _options.Crf);
            VideoPath = mp4Path;
            Codec = _pipeWriter.Codec;
        }

        /// <summary>Call after the project has verified its scenario, before leaving PlayMode.</summary>
        public void Complete()
        {
            if (!IsRecording) throw new InvalidOperationException("Session already ended: " + State + "; " + Error);
            if (FrameCount == 0) throw new InvalidOperationException("An empty recording cannot complete.");
            Finish("completed", "");
        }

        public void Cancel(string reason = "cancelled")
        {
            if (IsRecording) Finish("cancelled", reason);
        }

        public void Dispose() => Cancel("disposed-before-completion");

        private void Finish(string state, string error)
        {
            try { BackgroundCapture.Detach(this); }
            finally
            {
                Time.captureDeltaTime = _previousCaptureDelta;
                Application.runInBackground = _previousBackground;
                _writer.Dispose();
            }
            bool wasCompleting = state == "completed";
            Exception pipeFailure = null;
            if (_pipeWriter != null)
            {
                try
                {
                    if (wasCompleting)
                        _pipeWriter.Complete();
                    else
                        _pipeWriter.Abort();
                }
                catch (Exception exception)
                {
                    pipeFailure = exception;
                    state = "failed";
                    error = string.IsNullOrEmpty(error) ? exception.Message : error + "; " + exception.Message;
                    _pipeWriter.Abort();
                }
                finally
                {
                    _pipeWriter.Dispose();
                    _pipeWriter = null;
                }
            }
            State = state;
            Error = error;
            bool isMp4 = _options.OutputMode == CaptureOutputMode.Mp4Pipe;
            bool completed = state == "completed";
            if (!completed) VideoPath = "";
            string manifestJson;
            if (isMp4)
            {
                string videoName = completed ? _options.Label + ".mp4" : "";
                manifestJson = JsonUtility.ToJson(new VideoManifest
                {
                    completed = completed, state = state, error = error,
                    width = _options.Width, height = _options.Height,
                    simulationFps = _options.SimulationFramesPerSecond,
                    frameCount = FrameCount, codec = Codec, crf = _options.Crf,
                    video = videoName,
                    clips = completed
                        ? new[] { new VideoClip { prefix = _options.Label, video = videoName, fps = _options.FramesPerSecond } }
                        : Array.Empty<VideoClip>()
                }, true);
            }
            else
            {
                manifestJson = JsonUtility.ToJson(new FrameManifest
                {
                    completed = completed, state = state, error = error,
                    width = _options.Width, height = _options.Height,
                    simulationFps = _options.SimulationFramesPerSecond,
                    clips = new[] { new FrameClip { prefix = _options.Label, frames = FrameCount, fps = _options.FramesPerSecond } }
                }, true);
            }
            try
            {
                var name = completed ? "capture.json" : "session.json";
                var pending = Path.Combine(DirectoryPath, name + ".pending");
                File.WriteAllText(pending, manifestJson);
                File.Move(pending, Path.Combine(DirectoryPath, name));
            }
            catch (Exception exception)
            {
                State = "failed";
                Error = "Manifest write failed: " + exception.Message;
                throw;
            }
            if (wasCompleting && pipeFailure != null)
                throw new InvalidOperationException("MP4 finalization failed: " + pipeFailure.Message, pipeFailure);
        }

        [Serializable] private sealed class VideoManifest
        {
            public int version = 1;
            public bool completed;
            public string state;
            public string error;
            public int width;
            public int height;
            public int simulationFps;
            public int frameCount;
            public string outputMode = "mp4_pipe";
            public string video;
            public string codec;
            public int crf;
            public string timing = "fixed-simulation-step-not-performance";
            public bool audio = false;
            public VideoClip[] clips;
        }
        [Serializable] private sealed class VideoClip
        {
            public string prefix;
            public string video;
            public int fps;
        }
        [Serializable] private sealed class FrameManifest
        {
            public int version = 1;
            public bool completed;
            public string state;
            public string error;
            public int width;
            public int height;
            public int simulationFps;
            public string outputMode = "png_sequence";
            public string timing = "fixed-simulation-step-not-performance";
            public bool audio = false;
            public FrameClip[] clips;
        }
        [Serializable] private sealed class FrameClip
        {
            public string prefix;
            public int frames;
            public int fps;
        }
    }
}
