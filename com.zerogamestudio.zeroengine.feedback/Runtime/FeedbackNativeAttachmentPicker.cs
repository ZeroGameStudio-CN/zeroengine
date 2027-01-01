using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Built-in zero-dependency cross-platform attachment picker:
    /// - Unity Editor: EditorUtility.OpenFilePanelWithFilters (png/jpg/jpeg).
    /// - Windows Standalone: Win32 comdlg32.dll GetOpenFileNameW (pointer-only IL2CPP-safe struct, multi-select).
    /// - macOS Standalone: Universal (arm64 + x86_64) AppKit NSOpenPanel bundle (ZEFeedbackMacPicker).
    /// - Linux Standalone (Mono): Background zenity / kdialog process when available on PATH (no GTK ABI coupling; IL2CPP yields to screenshot capture because Process.Start/HasExited/Dispose are unimplemented on POSIX IL2CPP).
    /// - Android: Permission-free system Photo Picker (ACTION_PICK_IMAGES) with ACTION_OPEN_DOCUMENT / ACTION_GET_CONTENT fallback.
    /// - iOS: Permission-free PHPickerViewController (iOS 14+) with HEIC/EXIF normalization into managed temp cache.
    /// Automatically yields to in-game screenshot capture on Steam Deck / Big Picture, headless/batchmode,
    /// unsupported OS runtimes, or when a host project supplies a custom <see cref="IFeedbackAttachmentPicker"/>.
    /// </summary>
    internal sealed class FeedbackNativeAttachmentPicker : IFeedbackAttachmentPicker
    {
        internal const char PathRecordSeparator = '\u001e';
        private static readonly TimeSpan StagingRetention = TimeSpan.FromHours(24);
        internal static readonly FeedbackNativeAttachmentPicker Default = new();

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        private static int _nextRequestId;
        private static readonly object PendingLock = new();
#endif

#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR && !ENABLE_IL2CPP
        private static bool _linuxToolProbed;
        private static string _cachedZenityPath;
        private static string _cachedKdialogPath;
        private static readonly object LinuxProcessLock = new();
        private static Process _activeLinuxProcess;
        private static int _linuxPickGeneration;
        private const int LinuxDialogTimeoutMs = 10 * 60 * 1000;
#endif

#if UNITY_IOS && !UNITY_EDITOR
        private static bool _iosAvailabilityChecked;
        private static bool _iosAvailable;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            lock (PendingLock)
            {
                _nextRequestId = 0;
#if UNITY_ANDROID
                AndroidPending.Clear();
#endif
#if UNITY_IOS
                IosPending.Clear();
#endif
            }
#endif
#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR && !ENABLE_IL2CPP
            CancelActiveLinuxPick();
#endif
        }

        internal static void CancelActivePendingPicks()
        {
#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR && !ENABLE_IL2CPP
            CancelActiveLinuxPick();
#endif
        }

        private static string ResolveDialogTitle()
        {
            string language = FeedbackPanel.CurrentConfiguration?.LanguageCodeResolver?.Invoke()
                              ?? System.Globalization.CultureInfo.CurrentUICulture.Name;
            string title = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AddImage, language);
            return string.IsNullOrWhiteSpace(title) ? "Select Image" : title;
        }

        private FeedbackNativeAttachmentPicker()
        {
        }

        internal static bool IsAvailableOnCurrentPlatform()
        {
            if (Application.isBatchMode)
                return false;
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || UNITY_STANDALONE_OSX
            return !IsSteamDeckOrBigPicture();
#elif UNITY_STANDALONE_LINUX && !ENABLE_IL2CPP
            return !IsSteamDeckOrBigPicture() && HasLinuxDialogTool();
#elif UNITY_ANDROID
            return true;
#elif UNITY_IOS
            return IsIosPickerAvailable();
#else
            return false;
#endif
        }

        internal static bool IsSteamDeckOrBigPicture()
        {
            return string.Equals(Environment.GetEnvironmentVariable("SteamDeck"), "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Environment.GetEnvironmentVariable("SteamTenfoot"), "1", StringComparison.OrdinalIgnoreCase);
        }

        public void PickAttachments(int remainingSlots, Action<string[]> completed)
        {
            if (completed == null)
                return;

            if (remainingSlots <= 0 || Application.isBatchMode || !IsAvailableOnCurrentPlatform())
            {
                completed(Array.Empty<string>());
                return;
            }

            try
            {
#if UNITY_EDITOR
                string path = UnityEditor.EditorUtility.OpenFilePanelWithFilters(
                    ResolveDialogTitle(),
                    string.Empty,
                    new[] { "Image", "png,jpg,jpeg" });
                completed(FilterExistingPaths(new[] { path }, remainingSlots));
#elif UNITY_STANDALONE_WIN
                completed(FilterExistingPaths(OpenWindowsFilePanel(remainingSlots), remainingSlots));
#elif UNITY_STANDALONE_OSX
                completed(FilterExistingPaths(OpenMacFilePanel(remainingSlots), remainingSlots));
#elif UNITY_STANDALONE_LINUX && !ENABLE_IL2CPP
                OpenLinuxFilePanelAsync(remainingSlots, completed);
#elif UNITY_ANDROID
                OpenAndroidPhotoPickerAsync(remainingSlots, completed);
#elif UNITY_IOS
                OpenIosPhotoPickerAsync(remainingSlots, completed);
#else
                completed(Array.Empty<string>());
#endif
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.Feedback] Built-in file picker failed: {ex.GetType().Name}: {ex.Message}");
                completed(Array.Empty<string>());
            }
        }

        internal static string PrepareManagedPickDirectory()
        {
            FeedbackScreenshotService.PruneOldCaptures(StagingRetention);
            string dir = FeedbackScreenshotService.CaptureDirectory;
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>
        /// Parses a single-file UTF-16 buffer stopping strictly at the first NUL terminator,
        /// avoiding misinterpreting any trailing bytes as multi-select segments.
        /// </summary>
        internal static string[] ParseSingleSelectBuffer(char[] buffer)
        {
            if (buffer == null || buffer.Length == 0)
                return Array.Empty<string>();

            int end = Array.IndexOf(buffer, '\0');
            int len = end >= 0 ? end : buffer.Length;
            if (len <= 0)
                return Array.Empty<string>();

            string single = new string(buffer, 0, len);
            return string.IsNullOrWhiteSpace(single) ? Array.Empty<string>() : new[] { single };
        }

        /// <summary>
        /// Parses the double-null-terminated UTF-16 buffer returned by Win32 GetOpenFileNameW
        /// with OFN_EXPLORER (both single-file and multi-select formats).
        /// </summary>
        internal static string[] ParseExplorerMultiSelectBuffer(char[] buffer, int maxCount)
        {
            if (buffer == null || buffer.Length == 0 || maxCount <= 0)
                return Array.Empty<string>();

            var segments = new List<string>();
            int start = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i] != '\0')
                    continue;

                if (i == start)
                    break;

                segments.Add(new string(buffer, start, i - start));
                start = i + 1;
            }

            if (segments.Count == 0)
                return Array.Empty<string>();

            if (segments.Count == 1)
                return new[] { segments[0] };

            string directory = segments[0];
            int count = Math.Min(segments.Count - 1, maxCount);
            var results = new List<string>(count);
            for (int i = 1; i <= count; i++)
            {
                string fileName = segments[i];
                if (!string.IsNullOrWhiteSpace(fileName))
                    results.Add(Path.Combine(directory, fileName));
            }
            return results.ToArray();
        }

        /// <summary>
        /// Splits native single-string path payloads (macOS, iOS, Linux zenity/kdialog) cleanly
        /// without invoking shell escaping or fragile JNI string-array unboxing.
        /// </summary>
        internal static string[] ParseDelimitedPaths(string payload, char separator, int maxCount)
        {
            if (string.IsNullOrEmpty(payload) || maxCount <= 0)
                return Array.Empty<string>();

            string trimmed = payload.TrimEnd('\r', '\n');
            if (trimmed.Length == 0)
                return Array.Empty<string>();

            string[] rawParts = trimmed.Split(new[] { separator }, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<string>(Math.Min(rawParts.Length, maxCount));
            for (int i = 0; i < rawParts.Length && results.Count < maxCount; i++)
            {
                string candidate = rawParts[i].TrimEnd('\r', '\n');
                if (!string.IsNullOrWhiteSpace(candidate))
                    results.Add(candidate);
            }
            return results.ToArray();
        }

        internal static string FindExecutableInPath(string fileName, string pathEnv, char pathSeparator, Func<string, bool> fileExists)
        {
            if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(pathEnv) || fileExists == null)
                return null;

            string[] entries = pathEnv.Split(new[] { pathSeparator }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < entries.Length; i++)
            {
                string dir = entries[i].Trim();
                if (dir.Length == 0)
                    continue;
                try
                {
                    string candidate = Path.Combine(dir, fileName);
                    if (fileExists(candidate))
                        return candidate;
                }
                catch
                {
                    // Skip malformed PATH segments.
                }
            }
            return null;
        }

        internal static bool TryBuildLinuxDialogCommand(
            string zenityPath,
            string kdialogPath,
            int remainingSlots,
            out string executable,
            out string arguments,
            out char separator)
        {
            bool multi = remainingSlots > 1;
            if (!string.IsNullOrWhiteSpace(zenityPath))
            {
                executable = zenityPath;
                separator = PathRecordSeparator;
                string multiFlag = multi ? "--multiple " : string.Empty;
                arguments = $"--file-selection {multiFlag}--title=\"Select Image\" --separator=\"{PathRecordSeparator}\" --file-filter=\"Image | *.png *.jpg *.jpeg *.PNG *.JPG *.JPEG\"";
                return true;
            }

            if (!string.IsNullOrWhiteSpace(kdialogPath))
            {
                executable = kdialogPath;
                separator = '\n';
                string multiFlag = multi ? "--multiple --separate-output " : string.Empty;
                arguments = $"{multiFlag}--title \"Select Image\" --getopenfilename \"\" \"Image (*.png *.jpg *.jpeg)\"";
                return true;
            }

            executable = null;
            arguments = null;
            separator = PathRecordSeparator;
            return false;
        }

        internal static string DecodeNullTerminatedUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return string.Empty;

            int length = 0;
            while (Marshal.ReadByte(ptr, length) != 0)
                length++;

            if (length == 0)
                return string.Empty;

            var bytes = new byte[length];
            Marshal.Copy(ptr, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        internal static byte[] EncodeNullTerminatedUtf8(string value)
        {
            string text = value ?? string.Empty;
            int byteCount = Encoding.UTF8.GetByteCount(text);
            var bytes = new byte[byteCount + 1];
            Encoding.UTF8.GetBytes(text, 0, text.Length, bytes, 0);
            bytes[byteCount] = 0;
            return bytes;
        }

        private static string[] FilterExistingPaths(string[] candidates, int maxCount)
        {
            if (candidates == null || candidates.Length == 0 || maxCount <= 0)
                return Array.Empty<string>();

            var existing = new List<string>(Math.Min(candidates.Length, maxCount));
            for (int i = 0; i < candidates.Length && existing.Count < maxCount; i++)
            {
                string path = candidates[i];
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    existing.Add(path);
            }
            return existing.ToArray();
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private const int PathCapacity = 32768;
        private const uint OfnNoChangeDir = 0x00000008;
        private const uint OfnAllowMultiSelect = 0x00000200;
        private const uint OfnPathMustExist = 0x00000800;
        private const uint OfnFileMustExist = 0x00001000;
        private const uint OfnExplorer = 0x00080000;

        private static string[] OpenWindowsFilePanel(int remainingSlots)
        {
            IntPtr pathPtr = IntPtr.Zero;
            IntPtr filterPtr = IntPtr.Zero;
            IntPtr titlePtr = IntPtr.Zero;
            try
            {
                var zeroBuffer = new char[PathCapacity];
                pathPtr = Marshal.AllocHGlobal(PathCapacity * sizeof(char));
                // Zero-initialize the entire unmanaged buffer so single-select responses (which only write
                // one trailing NUL) cannot expose stale heap bytes to the double-NUL multi-select parser.
                Marshal.Copy(zeroBuffer, 0, pathPtr, PathCapacity);
                // Pointer-only interop struct for IL2CPP safety; double null terminator required by Win32.
                filterPtr = Marshal.StringToHGlobalUni("Image (*.png;*.jpg;*.jpeg)\0*.png;*.jpg;*.jpeg\0\0");
                titlePtr = Marshal.StringToHGlobalUni(ResolveDialogTitle());

                bool multiSelect = remainingSlots > 1;
                uint flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir;
                if (multiSelect)
                    flags |= OfnAllowMultiSelect;

                var dialog = new OpenFileName
                {
                    Size = (uint)Marshal.SizeOf<OpenFileName>(),
                    Owner = GetActiveWindow(),
                    Filter = filterPtr,
                    FilterIndex = 1,
                    File = pathPtr,
                    MaxFile = PathCapacity,
                    Title = titlePtr,
                    Flags = flags
                };

                if (GetOpenFileNameW(ref dialog) != 0)
                {
                    if (!multiSelect)
                    {
                        string single = Marshal.PtrToStringUni(pathPtr);
                        return string.IsNullOrWhiteSpace(single) ? Array.Empty<string>() : new[] { single };
                    }

                    var buffer = new char[PathCapacity];
                    Marshal.Copy(pathPtr, buffer, 0, PathCapacity);
                    return ParseExplorerMultiSelectBuffer(buffer, remainingSlots);
                }

                int error = CommDlgExtendedError();
                if (error != 0)
                    throw new Win32Exception(error, $"GetOpenFileNameW failed (0x{error:X}).");

                return Array.Empty<string>();
            }
            finally
            {
                if (titlePtr != IntPtr.Zero) Marshal.FreeHGlobal(titlePtr);
                if (filterPtr != IntPtr.Zero) Marshal.FreeHGlobal(filterPtr);
                if (pathPtr != IntPtr.Zero) Marshal.FreeHGlobal(pathPtr);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OpenFileName
        {
            public uint Size;
            public IntPtr Owner;
            public IntPtr Instance;
            public IntPtr Filter;
            public IntPtr CustomFilter;
            public uint MaxCustomFilter;
            public uint FilterIndex;
            public IntPtr File;
            public uint MaxFile;
            public IntPtr FileTitle;
            public uint MaxFileTitle;
            public IntPtr InitialDirectory;
            public IntPtr Title;
            public uint Flags;
            public ushort FileOffset;
            public ushort FileExtension;
            public IntPtr DefaultExtension;
            public IntPtr CustomData;
            public IntPtr Hook;
            public IntPtr TemplateName;
            public IntPtr Reserved;
            public uint ReservedValue;
            public uint FlagsEx;
        }

        [DllImport("comdlg32.dll", ExactSpelling = true)]
        private static extern int GetOpenFileNameW(ref OpenFileName dialog);

        [DllImport("comdlg32.dll", ExactSpelling = true)]
        private static extern int CommDlgExtendedError();

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetActiveWindow();
#endif

#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        private static string[] OpenMacFilePanel(int remainingSlots)
        {
            IntPtr resultPtr = IntPtr.Zero;
            try
            {
                resultPtr = ZEFeedbackMac_OpenImagePanel(remainingSlots, EncodeNullTerminatedUtf8(ResolveDialogTitle()));
                string joined = DecodeNullTerminatedUtf8(resultPtr);
                return ParseDelimitedPaths(joined, PathRecordSeparator, remainingSlots);
            }
            finally
            {
                if (resultPtr != IntPtr.Zero)
                    ZEFeedbackMac_FreeString(resultPtr);
            }
        }

        [DllImport("ZEFeedbackMacPicker", ExactSpelling = true)]
        private static extern IntPtr ZEFeedbackMac_OpenImagePanel(int maxCount, byte[] titleUtf8);

        [DllImport("ZEFeedbackMacPicker", ExactSpelling = true)]
        private static extern void ZEFeedbackMac_FreeString(IntPtr ptr);
#endif

#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR && !ENABLE_IL2CPP
        private static bool HasLinuxDialogTool()
        {
            if (!_linuxToolProbed)
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH");
                _cachedZenityPath = FindExecutableInPath("zenity", pathEnv, Path.PathSeparator, File.Exists);
                _cachedKdialogPath = FindExecutableInPath("kdialog", pathEnv, Path.PathSeparator, File.Exists);
                _linuxToolProbed = true;
            }
            return !string.IsNullOrWhiteSpace(_cachedZenityPath) || !string.IsNullOrWhiteSpace(_cachedKdialogPath);
        }

        private static void CancelActiveLinuxPick()
        {
            Process toKill;
            lock (LinuxProcessLock)
            {
                _linuxPickGeneration++;
                toKill = _activeLinuxProcess;
                _activeLinuxProcess = null;
            }
            TryKillProcess(toKill);
        }

        private static void TryKillProcess(Process process)
        {
            if (process == null)
                return;
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch
            {
                // Best-effort process cleanup.
            }
        }

        private static void OpenLinuxFilePanelAsync(int remainingSlots, Action<string[]> completed)
        {
            if (!HasLinuxDialogTool() ||
                !TryBuildLinuxDialogCommand(_cachedZenityPath, _cachedKdialogPath, remainingSlots, out string executable, out string arguments, out char separator))
            {
                completed(Array.Empty<string>());
                return;
            }

            FeedbackMainThreadDispatcher.EnsureInitialized();
            int generation;
            Process previousProcess;
            lock (LinuxProcessLock)
            {
                generation = ++_linuxPickGeneration;
                previousProcess = _activeLinuxProcess;
                _activeLinuxProcess = null;
            }
            TryKillProcess(previousProcess);

            var worker = new Thread(() =>
            {
                string[] results = Array.Empty<string>();
                Process startedProcess = null;
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = executable,
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };
                    using Process process = Process.Start(psi);
                    startedProcess = process;
                    if (process != null)
                    {
                        bool stale = false;
                        lock (LinuxProcessLock)
                        {
                            if (generation != _linuxPickGeneration)
                                stale = true;
                            else
                                _activeLinuxProcess = process;
                        }
                        if (stale)
                        {
                            TryKillProcess(process);
                        }
                        else
                        {
                            // Drain stderr asynchronously so noisy GTK/Qt theme warnings cannot deadlock the pipe buffer.
                            process.ErrorDataReceived += (_, _) => { };
                            process.BeginErrorReadLine();
                            var stdoutBuilder = new StringBuilder();
                            process.OutputDataReceived += (_, e) =>
                            {
                                if (e.Data != null)
                                    stdoutBuilder.AppendLine(e.Data);
                            };
                            process.BeginOutputReadLine();

                            if (process.WaitForExit(LinuxDialogTimeoutMs))
                            {
                                // Parameterless WaitForExit flushes async output handlers cleanly.
                                process.WaitForExit();
                                if (process.ExitCode == 0)
                                    results = FilterExistingPaths(ParseDelimitedPaths(stdoutBuilder.ToString(), separator, remainingSlots), remainingSlots);
                            }
                            else
                            {
                                TryKillProcess(process);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    string message = $"[ZeroEngine.Feedback] Linux file picker failed: {ex.GetType().Name}: {ex.Message}";
                    FeedbackMainThreadDispatcher.Enqueue(() => Debug.LogWarning(message));
                }
                finally
                {
                    lock (LinuxProcessLock)
                    {
                        if (ReferenceEquals(_activeLinuxProcess, startedProcess))
                            _activeLinuxProcess = null;
                    }
                }

                FeedbackMainThreadDispatcher.Enqueue(() => completed(results));
            })
            {
                IsBackground = true,
                Name = "ZEFeedbackLinuxPicker"
            };
            worker.Start();
        }
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        private sealed class AndroidPendingEntry
        {
            public AndroidPickCallbackProxy Proxy;
            public Action<string[]> Completed;
            public int RemainingSlots;
        }

        private static readonly Dictionary<int, AndroidPendingEntry> AndroidPending = new();

        private sealed class AndroidPickCallbackProxy : AndroidJavaProxy
        {
            public AndroidPickCallbackProxy()
                : base("com.zerogamestudio.zeroengine.feedback.ZEFeedbackPicker$Callback")
            {
            }

            public void onPickCompleted(int requestId, string joinedPaths)
            {
                AndroidPendingEntry entry = null;
                lock (PendingLock)
                {
                    if (AndroidPending.TryGetValue(requestId, out entry))
                        AndroidPending.Remove(requestId);
                }

                if (entry == null)
                    return;

                string payload = joinedPaths ?? string.Empty;
                int limit = entry.RemainingSlots;
                Action<string[]> callback = entry.Completed;
                FeedbackMainThreadDispatcher.Enqueue(() =>
                {
                    string[] paths = FilterExistingPaths(ParseDelimitedPaths(payload, PathRecordSeparator, limit), limit);
                    callback(paths);
                });
            }
        }

        private static void OpenAndroidPhotoPickerAsync(int remainingSlots, Action<string[]> completed)
        {
            FeedbackMainThreadDispatcher.EnsureInitialized();
            string outputDir = PrepareManagedPickDirectory();
            int requestId = Interlocked.Increment(ref _nextRequestId);
            var proxy = new AndroidPickCallbackProxy();
            var entry = new AndroidPendingEntry
            {
                Proxy = proxy,
                Completed = completed,
                RemainingSlots = remainingSlots
            };

            lock (PendingLock)
                AndroidPending[requestId] = entry;

            try
            {
                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity == null)
                {
                    RemoveAndroidPending(requestId);
                    completed(Array.Empty<string>());
                    return;
                }

                using var pickerClass = new AndroidJavaClass("com.zerogamestudio.zeroengine.feedback.ZEFeedbackPicker");
                pickerClass.CallStatic(
                    "openImagePicker",
                    activity,
                    requestId,
                    remainingSlots,
                    outputDir,
                    FeedbackScreenshotService.MaxPreviewFileBytes,
                    proxy);
            }
            catch
            {
                RemoveAndroidPending(requestId);
                throw;
            }
        }

        private static void RemoveAndroidPending(int requestId)
        {
            lock (PendingLock)
                AndroidPending.Remove(requestId);
        }
#endif

#if UNITY_IOS && !UNITY_EDITOR
        private delegate void IosPickCallback(int requestId, IntPtr joinedPathsPtr);

        private sealed class IosPendingEntry
        {
            public Action<string[]> Completed;
            public int RemainingSlots;
        }

        private static readonly Dictionary<int, IosPendingEntry> IosPending = new();

        private static bool IsIosPickerAvailable()
        {
            if (!_iosAvailabilityChecked)
            {
                try
                {
                    _iosAvailable = ZEFeedbackIos_IsAvailable() != 0;
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
                {
                    _iosAvailable = false;
                }
                _iosAvailabilityChecked = true;
            }
            return _iosAvailable;
        }

        private static void OpenIosPhotoPickerAsync(int remainingSlots, Action<string[]> completed)
        {
            FeedbackMainThreadDispatcher.EnsureInitialized();
            string outputDir = PrepareManagedPickDirectory();
            int requestId = Interlocked.Increment(ref _nextRequestId);
            lock (PendingLock)
            {
                IosPending[requestId] = new IosPendingEntry
                {
                    Completed = completed,
                    RemainingSlots = remainingSlots
                };
            }

            try
            {
                ZEFeedbackIos_OpenPhotoPicker(
                    requestId,
                    remainingSlots,
                    EncodeNullTerminatedUtf8(outputDir),
                    FeedbackScreenshotService.MaxPreviewFileBytes,
                    HandleIosPickCompleted);
            }
            catch
            {
                lock (PendingLock)
                    IosPending.Remove(requestId);
                throw;
            }
        }

        [AOT.MonoPInvokeCallback(typeof(IosPickCallback))]
        private static void HandleIosPickCompleted(int requestId, IntPtr joinedPathsPtr)
        {
            string payload = DecodeNullTerminatedUtf8(joinedPathsPtr);
            IosPendingEntry entry = null;
            lock (PendingLock)
            {
                if (IosPending.TryGetValue(requestId, out entry))
                    IosPending.Remove(requestId);
            }

            if (entry == null)
                return;

            int limit = entry.RemainingSlots;
            Action<string[]> callback = entry.Completed;
            FeedbackMainThreadDispatcher.Enqueue(() =>
            {
                string[] paths = FilterExistingPaths(ParseDelimitedPaths(payload, PathRecordSeparator, limit), limit);
                callback(paths);
            });
        }

        [DllImport("__Internal", ExactSpelling = true)]
        private static extern int ZEFeedbackIos_IsAvailable();

        [DllImport("__Internal", ExactSpelling = true)]
        private static extern void ZEFeedbackIos_OpenPhotoPicker(
            int requestId,
            int maxCount,
            byte[] outputDirUtf8,
            long maxFileBytes,
            IosPickCallback callback);
#endif
    }

    internal sealed class FeedbackMainThreadDispatcher : MonoBehaviour
    {
        private static readonly ConcurrentQueue<Action> Queue = new();
        private static FeedbackMainThreadDispatcher _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            while (Queue.TryDequeue(out _))
            {
            }
            var existing = _instance;
            _instance = null;
            if (existing != null)
            {
                if (Application.isPlaying)
                    Destroy(existing.gameObject);
                else
                    DestroyImmediate(existing.gameObject);
            }
        }

        internal static void EnsureInitialized()
        {
            if (_instance != null)
                return;

            var host = new GameObject("ZeroEngineFeedbackDispatcher")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                DontDestroyOnLoad(host);
            _instance = host.AddComponent<FeedbackMainThreadDispatcher>();
        }

        internal static void Enqueue(Action action)
        {
            if (action != null)
                Queue.Enqueue(action);
        }

        private void Update()
        {
            if (!ReferenceEquals(_instance, this))
            {
                Destroy(gameObject);
                return;
            }

            while (Queue.TryDequeue(out Action action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] Dispatched callback threw {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
        }
    }
}
