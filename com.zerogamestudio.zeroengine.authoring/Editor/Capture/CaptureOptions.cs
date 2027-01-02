using System;
using System.IO;
using System.Text.RegularExpressions;

namespace ZeroEngine.Capture
{
    public enum CaptureOutputMode
    {
        Mp4Pipe = 0,
        PngSequence = 1
    }

    public sealed class CaptureOptions
    {
        public string OutputRoot { get; set; }
        public string Label { get; set; } = "recording";
        public int Width { get; set; } = 1280;
        public int Height { get; set; } = 720;
        public int FramesPerSecond { get; set; } = 30;
        public int SimulationFramesPerSecond { get; set; } = 60;
        public int MaximumFrames { get; set; } = 3600;
        public CaptureOutputMode OutputMode { get; set; } = CaptureOutputMode.Mp4Pipe;
        public int Crf { get; set; } = 18;
        public string FfmpegPath { get; set; }

        internal CaptureOptions ValidatedCopy(bool forStillImage = false)
        {
            if (string.IsNullOrWhiteSpace(OutputRoot) || !Path.IsPathRooted(OutputRoot))
                throw new ArgumentException("OutputRoot must be an absolute external directory.");
            if (Label == null || !Regex.IsMatch(Label, "^[a-z0-9][a-z0-9-]{0,47}$"))
                throw new ArgumentException("Label must be a short lowercase ASCII identifier.");
            ValidateDimensionsAndEncoding(forStillImage);
            ValidateCadenceAndLimit();
            return new CaptureOptions
            {
                OutputRoot = Path.GetFullPath(OutputRoot), Label = Label, Width = Width, Height = Height,
                FramesPerSecond = FramesPerSecond, SimulationFramesPerSecond = SimulationFramesPerSecond,
                MaximumFrames = MaximumFrames, OutputMode = OutputMode, Crf = Crf,
                FfmpegPath = string.IsNullOrWhiteSpace(FfmpegPath) ? null : FfmpegPath.Trim()
            };
        }

        private void ValidateDimensionsAndEncoding(bool forStillImage)
        {
            if (OutputMode != CaptureOutputMode.Mp4Pipe && OutputMode != CaptureOutputMode.PngSequence)
                throw new ArgumentOutOfRangeException(nameof(OutputMode), "Unsupported capture output mode.");
            if (Width < 16 || Height < 16 || Width > 3840 || Height > 2160)
                throw new ArgumentOutOfRangeException(nameof(Width), "Capture size must be between 16x16 and 3840x2160.");
            if (!forStillImage && OutputMode == CaptureOutputMode.Mp4Pipe && (Width % 2 != 0 || Height % 2 != 0))
                throw new ArgumentException("MP4 pipe capture requires even width and height.");
            if (Crf < 12 || Crf > 28)
                throw new ArgumentOutOfRangeException(nameof(Crf), "Crf must be between 12 and 28.");
        }

        private void ValidateCadenceAndLimit()
        {
            if (FramesPerSecond < 10 || FramesPerSecond > 60 || SimulationFramesPerSecond < FramesPerSecond ||
                SimulationFramesPerSecond > 240 || SimulationFramesPerSecond % FramesPerSecond != 0)
                throw new ArgumentException("Simulation FPS must be an integral multiple of capture FPS (maximum 240).");
            if (MaximumFrames < 1 || MaximumFrames > FramesPerSecond * 120)
                throw new ArgumentOutOfRangeException(nameof(MaximumFrames), "Capture must be bounded to at most 120 seconds.");
        }
    }
}
