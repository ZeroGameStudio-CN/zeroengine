using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace ZeroEngine.Capture
{
    /// <summary>
    /// Zero-disk direct raw-RGB24 stdin pipe to FFmpeg (h264_nvenc with automatic libx264 fallback).
    /// Runs completely windowless and cleans up its child process on normal exit, abort, or domain unload.
    /// </summary>
    internal sealed class FfmpegMp4PipeWriter : IDisposable
    {
        private const int MaxStderrChars = 4096;
        private const int MaxNvencFallbackFrames = 4;
        private const int MaxNvencFallbackBytes = 64 * 1024 * 1024;
        private const int NvencMinDimension = 256;
        private const int NvencStartupTimeoutMs = 5000;
        private const int NvencStartupPending = 0;
        private const int NvencStartupConfirmed = 1;
        private const int NvencStartupFailed = -1;

        private static readonly string[] BenignInfoPrefixes =
        {
            "Input #0,", "Output #0,", "Stream mapping:", "  Duration:", "  Stream #",
            "  Metadata:", "  Side data:", "    ", "frame=", "size=", "Press [q]"
        };

        private static readonly object NvencLock = new object();
        private static bool? _nvencSupportedCache;
        private static string _nvencProbedPath;

        private static readonly object ActiveProcessesLock = new object();
        private static readonly HashSet<Process> ActiveProcesses = new HashSet<Process>();
        private static bool _processExitHooked;

        private readonly string _ffmpegPath;
        private readonly int _width;
        private readonly int _height;
        private readonly int _fps;
        private readonly int _crf;
        private readonly int _expectedFrameBytes;
        private readonly string[] _nvencExtraArgs;
        private readonly object _stderrLock = new object();
        private readonly object _startupLock = new object();

        private Process _process;
        private Stream _stdin;
        private readonly StringBuilder _stderr = new StringBuilder();
        private ManualResetEventSlim _nvencStartupSignal;
        private int _nvencStartupState;
        private List<byte[]> _nvencReplayFrames;
        private int _nvencReplayLimit;
        private bool _closed;
        private bool _completed;
        private bool _disposed;

        public string OutputPath { get; }
        public string Codec { get; private set; }

        public FfmpegMp4PipeWriter(string ffmpegPath, string outputMp4Path, int width, int height, int fps, int crf)
            : this(ffmpegPath, outputMp4Path, width, height, fps, crf, nvencExtraArgs: null)
        {
        }

        internal FfmpegMp4PipeWriter(
            string ffmpegPath, string outputMp4Path, int width, int height, int fps, int crf, string[] nvencExtraArgs)
        {
            if (string.IsNullOrWhiteSpace(ffmpegPath))
                throw new InvalidOperationException(
                    "ffmpeg is required for Mp4Pipe capture; install ffmpeg on PATH or set CaptureOptions.OutputMode = CaptureOutputMode.PngSequence.");
            if (width <= 0 || height <= 0 || width % 2 != 0 || height % 2 != 0)
                throw new ArgumentException("MP4 pipe capture requires positive even dimensions.");
            if (fps <= 0)
                throw new ArgumentOutOfRangeException(nameof(fps), "FPS must be positive.");

            OutputPath = ValidateOutputPath(outputMp4Path);
            _ffmpegPath = ffmpegPath;
            _width = width;
            _height = height;
            _fps = fps;
            _crf = crf;
            _nvencExtraArgs = nvencExtraArgs;
            _expectedFrameBytes = checked(width * height * 3);

            // NVIDIA NVENC enforces a hardware minimum frame dimension (145x49..256x256 across GPU generations);
            // fall back cleanly to libx264 for small synthetic test textures while accelerating real captures.
            bool hasOverride = nvencExtraArgs != null && nvencExtraArgs.Length > 0;
            bool useNvenc = width >= NvencMinDimension && height >= NvencMinDimension &&
                            (hasOverride || IsNvencSupported(ffmpegPath));
            if (useNvenc)
            {
                _nvencReplayLimit = Math.Min(MaxNvencFallbackFrames, Math.Max(1, MaxNvencFallbackBytes / _expectedFrameBytes));
                _nvencReplayFrames = new List<byte[]>(_nvencReplayLimit);
            }
            StartEncoderProcess(useNvenc);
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

        internal static void ResetNvencCacheForTests()
        {
            lock (NvencLock)
            {
                _nvencSupportedCache = null;
                _nvencProbedPath = null;
            }
        }

        internal static bool IsNvencSupported(string ffmpegPath)
        {
            lock (NvencLock)
            {
                if (_nvencSupportedCache.HasValue &&
                    string.Equals(_nvencProbedPath, ffmpegPath, StringComparison.OrdinalIgnoreCase))
                    return _nvencSupportedCache.Value;
            }

            bool ok = RunNvencProbe(ffmpegPath, out bool transientFailure);
            if (ok || !transientFailure)
            {
                lock (NvencLock)
                {
                    _nvencProbedPath = ffmpegPath;
                    _nvencSupportedCache = ok;
                }
            }
            return ok;
        }

        private static bool RunNvencProbe(string ffmpegPath, out bool transientFailure)
        {
            transientFailure = false;
            var stderr = new StringBuilder();
            var stderrLock = new object();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                string[] probeArgs =
                {
                    "-hide_banner", "-loglevel", "error",
                    "-f", "lavfi", "-i", "color=c=black:s=256x256:d=0.05",
                    "-c:v", "h264_nvenc", "-preset", "p4", "-cq", "18", "-pix_fmt", "yuv420p",
                    "-f", "null", "-"
                };
                foreach (string arg in probeArgs) psi.ArgumentList.Add(arg);
                using (var probe = new Process { StartInfo = psi })
                {
                    probe.OutputDataReceived += (_, __) => { };
                    probe.ErrorDataReceived += (_, e) => AppendBounded(stderr, stderrLock, e.Data);
                    if (!probe.Start()) return false;
                    probe.BeginOutputReadLine();
                    probe.BeginErrorReadLine();
                    try { probe.StandardInput.Close(); } catch { }
                    if (!probe.WaitForExit(5000))
                    {
                        transientFailure = true;
                        KillAndWait(probe, 2000);
                        return false;
                    }
                    probe.WaitForExit();
                    if (probe.ExitCode == 0) return true;
                    string errText;
                    lock (stderrLock) errText = stderr.ToString();
                    transientFailure = IsTransientNvencError(errText);
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool IsTransientNvencError(string stderr)
        {
            if (string.IsNullOrEmpty(stderr)) return false;
            return stderr.IndexOf("out of memory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   stderr.IndexOf("incompatible client key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   stderr.IndexOf("session", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public void WriteFrame(byte[] rgb24)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FfmpegMp4PipeWriter));
            if (_closed) throw new InvalidOperationException("FFmpeg pipe is already closed.");
            if (rgb24 == null || rgb24.Length != _expectedFrameBytes)
                throw new ArgumentException($"Expected {_expectedFrameBytes} RGB24 bytes per frame.");

            if (_nvencReplayFrames != null)
            {
                WriteFrameWithNvencFallback(rgb24);
                return;
            }

            WriteFrameDirect(rgb24);
        }

        public void Complete(int timeoutMs = 30000)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FfmpegMp4PipeWriter));
            if (timeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutMs), "Timeout must be positive.");
            if (_completed) return;
            if (_closed) throw new InvalidOperationException("FFmpeg pipe was already aborted.");
            _closed = true;

            if (TryCompleteCurrentProcess(timeoutMs, out string failure, out bool timedOut))
            {
                _nvencReplayFrames = null;
                _completed = true;
                CleanupCurrentProcess(forceStop: false);
                return;
            }

            if (!timedOut && _nvencReplayFrames != null && _nvencReplayFrames.Count > 0)
            {
                FallbackToLibx264AndReplay(extraFrame: null);
                if (TryCompleteCurrentProcess(timeoutMs, out string fallbackFailure, out _))
                {
                    _completed = true;
                    CleanupCurrentProcess(forceStop: false);
                    return;
                }
                CleanupCurrentProcess(forceStop: false);
                throw new InvalidOperationException(fallbackFailure);
            }

            CleanupCurrentProcess(forceStop: false);
            throw new InvalidOperationException(failure);
        }

        public void Abort()
        {
            if (_completed) return;
            _closed = true;
            _nvencReplayFrames = null;
            CleanupCurrentProcess(forceStop: true);
            DeletePartialOutput();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_completed) Abort();
            else CleanupCurrentProcess(forceStop: false);
        }

        private void WriteFrameWithNvencFallback(byte[] rgb24)
        {
            int state = Volatile.Read(ref _nvencStartupState);
            if (state == NvencStartupConfirmed)
            {
                ReleaseNvencReplay();
                WriteFrameDirect(rgb24);
                return;
            }
            if (state == NvencStartupFailed || _process.HasExited)
            {
                FallbackToLibx264AndReplay(rgb24);
                return;
            }

            try
            {
                _stdin.Write(rgb24, 0, rgb24.Length);
                _stdin.Flush();
            }
            catch (IOException)
            {
                FallbackToLibx264AndReplay(rgb24);
                return;
            }

            var copy = new byte[rgb24.Length];
            Buffer.BlockCopy(rgb24, 0, copy, 0, rgb24.Length);
            _nvencReplayFrames.Add(copy);
            ResolveNvencStartupWindow();
        }

        private void ResolveNvencStartupWindow()
        {
            int state = Volatile.Read(ref _nvencStartupState);
            if (state == NvencStartupPending && _nvencReplayFrames.Count >= _nvencReplayLimit)
            {
                ManualResetEventSlim signal;
                lock (_startupLock) signal = _nvencStartupSignal;
                signal?.Wait(NvencStartupTimeoutMs);
                state = Volatile.Read(ref _nvencStartupState);
                if (state == NvencStartupPending) state = NvencStartupFailed;
            }
            if (state == NvencStartupConfirmed)
            {
                ReleaseNvencReplay();
            }
            else if (state == NvencStartupFailed)
            {
                FallbackToLibx264AndReplay(extraFrame: null);
            }
        }

        private void ReleaseNvencReplay()
        {
            _nvencReplayFrames = null;
            DisposeStartupSignal();
        }

        private void FallbackToLibx264AndReplay(byte[] extraFrame)
        {
            var replay = _nvencReplayFrames;
            _nvencReplayFrames = null;
            CleanupCurrentProcess(forceStop: true);
            DeletePartialOutput();
            StartEncoderProcess(useNvenc: false);
            for (int i = 0; i < replay.Count; i++)
                WriteFrameDirect(replay[i]);
            if (extraFrame != null)
                WriteFrameDirect(extraFrame);
        }

        private void WriteFrameDirect(byte[] rgb24)
        {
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

        private bool TryCompleteCurrentProcess(int timeoutMs, out string failure, out bool timedOut)
        {
            failure = null;
            timedOut = false;
            try
            {
                _stdin.Flush();
                _stdin.Close();
            }
            catch { }

            if (!_process.WaitForExit(timeoutMs))
            {
                timedOut = true;
                KillAndWait(_process, 2000);
                DeletePartialOutput();
                failure = $"ffmpeg timed out finalizing MP4 after {timeoutMs}ms: {ReadStderr()}";
                return false;
            }
            _process.WaitForExit();
            if (_process.ExitCode != 0)
            {
                DeletePartialOutput();
                failure = $"ffmpeg exited with code {_process.ExitCode}: {ReadStderr()}";
                return false;
            }
            var info = new FileInfo(OutputPath);
            if (!info.Exists || info.Length == 0)
            {
                DeletePartialOutput();
                failure = $"ffmpeg produced missing or empty MP4: {ReadStderr()}";
                return false;
            }
            return true;
        }

        private void StartEncoderProcess(bool useNvenc)
        {
            Codec = useNvenc ? "h264_nvenc" : "libx264";
            lock (_stderrLock) _stderr.Clear();
            DisposeStartupSignal();
            Volatile.Write(ref _nvencStartupState, useNvenc ? NvencStartupPending : NvencStartupConfirmed);
            if (useNvenc)
            {
                lock (_startupLock) _nvencStartupSignal = new ManualResetEventSlim(false);
            }

            var psi = BuildEncoderStartInfo(useNvenc);
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = useNvenc };
            proc.ErrorDataReceived += (_, e) => OnEncoderStderrLine(e.Data, useNvenc);
            proc.OutputDataReceived += (_, __) => { };
            if (useNvenc)
                proc.Exited += (_, __) => SignalNvencStartup(NvencStartupFailed);

            bool started = false;
            try
            {
                started = proc.Start();
                if (!started) throw new InvalidOperationException("Failed to start ffmpeg encoder process.");
                RegisterActiveProcess(proc);
                proc.BeginErrorReadLine();
                proc.BeginOutputReadLine();
                if (useNvenc && proc.HasExited)
                    SignalNvencStartup(NvencStartupFailed);
                _process = proc;
                _stdin = proc.StandardInput.BaseStream;
            }
            catch
            {
                if (started)
                {
                    UnregisterActiveProcess(proc);
                    KillAndWait(proc, 2000);
                }
                DisposeStartupSignal();
                try { proc.Dispose(); } catch { }
                throw;
            }
        }

        private ProcessStartInfo BuildEncoderStartInfo(bool useNvenc)
        {
            var psi = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            string[] baseArgs =
            {
                "-n", "-hide_banner", "-loglevel", useNvenc ? "info" : "warning",
                "-thread_queue_size", "1",
                "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{_width}x{_height}", "-r", _fps.ToString(),
                "-i", "pipe:0", "-vf", "vflip"
            };
            foreach (string arg in baseArgs) psi.ArgumentList.Add(arg);
            if (useNvenc)
            {
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add("h264_nvenc");
                if (_nvencExtraArgs != null)
                {
                    foreach (string extra in _nvencExtraArgs)
                        if (!string.IsNullOrWhiteSpace(extra)) psi.ArgumentList.Add(extra.Trim());
                }
                string[] nvencArgs = { "-preset", "p4", "-cq", _crf.ToString(), "-pix_fmt", "yuv420p" };
                foreach (string arg in nvencArgs) psi.ArgumentList.Add(arg);
            }
            else
            {
                string[] x264Args = { "-c:v", "libx264", "-preset", "veryfast", "-crf", _crf.ToString(), "-threads", "4", "-pix_fmt", "yuv420p" };
                foreach (string arg in x264Args) psi.ArgumentList.Add(arg);
            }
            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            psi.ArgumentList.Add(OutputPath);
            return psi;
        }

        private void OnEncoderStderrLine(string line, bool trackNvencStartup)
        {
            if (line == null)
            {
                if (trackNvencStartup) SignalNvencStartup(NvencStartupFailed);
                return;
            }
            if (line.Length == 0) return;
            if (trackNvencStartup)
            {
                if (line.StartsWith("Output #0,", StringComparison.Ordinal))
                    SignalNvencStartup(NvencStartupConfirmed);
                else if (line.IndexOf("Error while opening encoder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         line.IndexOf("Could not open encoder", StringComparison.OrdinalIgnoreCase) >= 0)
                    SignalNvencStartup(NvencStartupFailed);
                if (IsBenignInfoLine(line)) return;
            }
            AppendBounded(_stderr, _stderrLock, line);
        }

        private static bool IsBenignInfoLine(string line)
        {
            for (int i = 0; i < BenignInfoPrefixes.Length; i++)
                if (line.StartsWith(BenignInfoPrefixes[i], StringComparison.Ordinal)) return true;
            return line.IndexOf("Starting second pass:", StringComparison.Ordinal) >= 0;
        }

        private void SignalNvencStartup(int targetState)
        {
            if (Interlocked.CompareExchange(ref _nvencStartupState, targetState, NvencStartupPending) != NvencStartupPending)
                return;
            lock (_startupLock) _nvencStartupSignal?.Set();
        }

        private void DisposeStartupSignal()
        {
            ManualResetEventSlim toDispose;
            lock (_startupLock)
            {
                toDispose = _nvencStartupSignal;
                _nvencStartupSignal = null;
            }
            toDispose?.Dispose();
        }

        private void CleanupCurrentProcess(bool forceStop)
        {
            var proc = _process;
            _process = null;
            var stdin = _stdin;
            _stdin = null;
            if (proc != null)
            {
                if (forceStop)
                {
                    try { stdin?.Close(); } catch { }
                    try
                    {
                        if (!proc.HasExited && !proc.WaitForExit(2000))
                            KillAndWait(proc, 2000);
                    }
                    catch { }
                }
                UnregisterActiveProcess(proc);
                try { proc.Dispose(); } catch { }
            }
            DisposeStartupSignal();
        }

        private static string ValidateOutputPath(string outputMp4Path)
        {
            if (string.IsNullOrWhiteSpace(outputMp4Path))
                throw new ArgumentException("MP4 output path must be non-empty.", nameof(outputMp4Path));
            if (outputMp4Path.IndexOf('"') >= 0 || outputMp4Path.IndexOf('\r') >= 0 || outputMp4Path.IndexOf('\n') >= 0)
                throw new ArgumentException("MP4 output path contains unsupported quote or newline characters.", nameof(outputMp4Path));
            string full = Path.GetFullPath(outputMp4Path.Trim());
            if (full.EndsWith("\\", StringComparison.Ordinal) || full.EndsWith("/", StringComparison.Ordinal) || Directory.Exists(full))
                throw new IOException("MP4 output path refers to a directory: " + full);
            string parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                throw new DirectoryNotFoundException("MP4 output directory does not exist: " + parent);
            if (File.Exists(full))
                throw new IOException("Refusing to overwrite existing MP4 output: " + full);
            return full;
        }

        private static void RegisterActiveProcess(Process proc)
        {
            lock (ActiveProcessesLock)
            {
                if (!_processExitHooked)
                {
                    _processExitHooked = true;
                    AppDomain.CurrentDomain.ProcessExit += OnDomainOrProcessExit;
                    AppDomain.CurrentDomain.DomainUnload += OnDomainOrProcessExit;
                }
                ActiveProcesses.Add(proc);
            }
        }

        private static void UnregisterActiveProcess(Process proc)
        {
            lock (ActiveProcessesLock) ActiveProcesses.Remove(proc);
        }

        private static void OnDomainOrProcessExit(object sender, EventArgs args)
        {
            List<Process> snapshot;
            lock (ActiveProcessesLock)
            {
                snapshot = new List<Process>(ActiveProcesses);
                ActiveProcesses.Clear();
            }
            for (int i = 0; i < snapshot.Count; i++)
                KillAndWait(snapshot[i], 1000);
        }

        private static void KillAndWait(Process proc, int waitMs)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill();
                    proc.WaitForExit(waitMs);
                }
            }
            catch { }
        }

        private static void AppendBounded(StringBuilder sb, object sync, string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (sync)
            {
                if (sb.Length < MaxStderrChars)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(line);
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
