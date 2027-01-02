using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ZeroEngine.Capture
{
    /// <summary>
    /// Zero-disk direct raw-RGB24 stdin pipe to FFmpeg (h264_nvenc with libx264 fallback).
    /// Runs completely windowless and cleans up its child process on both normal exit and abort.
    /// </summary>
    internal sealed class FfmpegMp4PipeWriter : IDisposable
    {
        private const int MaxStderrChars = 4096;
        private static readonly object NvencLock = new object();
        private static bool? _nvencSupportedCache;
        private static string _nvencProbedPath;

        private readonly Process _process;
        private readonly Stream _stdin;
        private readonly int _expectedFrameBytes;
        private readonly StringBuilder _stderr = new StringBuilder();
        private readonly object _stderrLock = new object();
        private bool _closed;
        private bool _completed;

        public string OutputPath { get; }
        public string Codec { get; }

        public FfmpegMp4PipeWriter(string ffmpegPath, string outputMp4Path, int width, int height, int fps, int crf)
        {
            if (string.IsNullOrWhiteSpace(ffmpegPath))
                throw new InvalidOperationException(
                    "ffmpeg is required for Mp4Pipe capture; install ffmpeg on PATH or set CaptureOptions.OutputMode = CaptureOutputMode.PngSequence.");
            if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
                throw new ArgumentException("MP4 pipe capture requires positive even dimensions.");
            if (File.Exists(outputMp4Path))
                throw new IOException("Refusing to overwrite existing MP4 output: " + outputMp4Path);

            OutputPath = outputMp4Path;
            _expectedFrameBytes = checked(width * height * 3);
            // NVIDIA NVENC enforces a hardware minimum frame dimension (145x49..256x256 across GPU generations);
            // fall back cleanly to libx264 for small synthetic test textures while accelerating real captures.
            bool useNvenc = width >= 256 && height >= 256 && IsNvencSupported(ffmpegPath);
            Codec = useNvenc ? "h264_nvenc" : "libx264";

            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            string[] baseArgs =
            {
                "-y", "-hide_banner", "-loglevel", "warning",
                "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{width}x{height}", "-r", fps.ToString(),
                "-i", "pipe:0", "-vf", "vflip"
            };
            foreach (string arg in baseArgs) psi.ArgumentList.Add(arg);
            string[] codecArgs = useNvenc
                ? new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-cq", crf.ToString(), "-pix_fmt", "yuv420p" }
                : new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", crf.ToString(), "-threads", "4", "-pix_fmt", "yuv420p" };
            foreach (string arg in codecArgs) psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            psi.ArgumentList.Add(outputMp4Path);

            _process = new Process { StartInfo = psi };
            _process.ErrorDataReceived += (_, e) => AppendStderr(e.Data);
            _process.OutputDataReceived += (_, __) => { };
            try
            {
                if (!_process.Start())
                    throw new InvalidOperationException("Failed to start ffmpeg encoder process.");
                _process.BeginErrorReadLine();
                _process.BeginOutputReadLine();
                _stdin = _process.StandardInput.BaseStream;
            }
            catch
            {
                try { _process.Dispose(); } catch { }
                throw;
            }
        }

        public static string ResolveFfmpegPath(string explicitPath = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
                return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] names = Environment.OSVersion.Platform == PlatformID.Win32NT
                ? new[] { "ffmpeg.exe", "ffmpeg" }
                : new[] { "ffmpeg" };
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(rawDir)) continue;
                string dir = rawDir.Trim().Trim('"');
                foreach (string name in names)
                {
                    try
                    {
                        string candidate = Path.Combine(dir, name);
                        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                    }
                    catch (ArgumentException) { }
                }
            }
            return null;
        }

        internal static bool IsNvencSupported(string ffmpegPath)
        {
            lock (NvencLock)
            {
                if (_nvencSupportedCache.HasValue &&
                    string.Equals(_nvencProbedPath, ffmpegPath, StringComparison.OrdinalIgnoreCase))
                    return _nvencSupportedCache.Value;
            }

            bool ok = false;
            bool timedOut = false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = "-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.05 " +
                                "-c:v h264_nvenc -preset p4 -cq 18 -pix_fmt yuv420p -f null -",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var probe = new Process { StartInfo = psi })
                {
                    probe.OutputDataReceived += (_, __) => { };
                    probe.ErrorDataReceived += (_, __) => { };
                    if (probe.Start())
                    {
                        probe.BeginOutputReadLine();
                        probe.BeginErrorReadLine();
                        try { probe.StandardInput.Close(); } catch { }
                        if (probe.WaitForExit(5000))
                        {
                            ok = probe.ExitCode == 0;
                        }
                        else
                        {
                            timedOut = true;
                            try { probe.Kill(); probe.WaitForExit(2000); } catch { }
                        }
                    }
                }
            }
            catch
            {
                ok = false;
            }
            if (!timedOut)
            {
                lock (NvencLock)
                {
                    _nvencProbedPath = ffmpegPath;
                    _nvencSupportedCache = ok;
                }
            }
            return ok;
        }

        public void WriteFrame(byte[] rgb24)
        {
            if (_closed) throw new InvalidOperationException("FFmpeg pipe is already closed.");
            if (rgb24 == null || rgb24.Length != _expectedFrameBytes)
                throw new ArgumentException($"Expected {_expectedFrameBytes} RGB24 bytes per frame.");
            if (_process.HasExited)
                throw new InvalidOperationException($"ffmpeg exited prematurely ({_process.ExitCode}): {ReadStderr()}");
            try
            {
                _stdin.Write(rgb24, 0, rgb24.Length);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException($"ffmpeg pipe write failed: {ex.Message} | {ReadStderr()}", ex);
            }
        }

        public void Complete(int timeoutMs = 30000)
        {
            if (_completed) return;
            if (_closed) throw new InvalidOperationException("FFmpeg pipe was already aborted.");
            _closed = true;
            try
            {
                _stdin.Flush();
                _stdin.Close();
            }
            catch { }

            if (!_process.WaitForExit(timeoutMs))
            {
                KillAndWait();
                DeletePartialOutput();
                throw new InvalidOperationException($"ffmpeg timed out finalizing MP4 after {timeoutMs}ms: {ReadStderr()}");
            }
            _process.WaitForExit();
            if (_process.ExitCode != 0)
            {
                DeletePartialOutput();
                throw new InvalidOperationException($"ffmpeg exited with code {_process.ExitCode}: {ReadStderr()}");
            }
            var info = new FileInfo(OutputPath);
            if (!info.Exists || info.Length == 0)
            {
                DeletePartialOutput();
                throw new InvalidOperationException($"ffmpeg produced missing or empty MP4: {ReadStderr()}");
            }
            _completed = true;
        }

        public void Abort()
        {
            if (_completed) return;
            _closed = true;
            try { _stdin.Close(); } catch { }
            try
            {
                if (!_process.HasExited)
                {
                    if (!_process.WaitForExit(2000))
                        KillAndWait();
                }
            }
            catch { }
            DeletePartialOutput();
        }

        private void KillAndWait()
        {
            try { _process.Kill(); } catch { }
            try { _process.WaitForExit(2000); } catch { }
        }

        public void Dispose()
        {
            if (!_completed) Abort();
            _process.Dispose();
        }

        private void AppendStderr(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (_stderrLock)
            {
                if (_stderr.Length < MaxStderrChars)
                {
                    if (_stderr.Length > 0) _stderr.Append('\n');
                    _stderr.Append(line);
                }
            }
        }

        private string ReadStderr()
        {
            lock (_stderrLock) return _stderr.ToString();
        }

        private void DeletePartialOutput()
        {
            try { if (File.Exists(OutputPath)) File.Delete(OutputPath); } catch { }
        }
    }
}
