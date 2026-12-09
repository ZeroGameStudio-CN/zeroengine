using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Built-in zero-dependency attachment picker for Unity Editor and Windows Standalone.
    /// Uses UnityEditor.EditorUtility in Editor and Win32 comdlg32.dll GetOpenFileNameW on Windows
    /// (pointer-only IL2CPP-safe struct). Automatically yields to in-game screenshot capture on
    /// Steam Deck / Big Picture / non-Windows platforms or when a project provides a custom picker.
    /// </summary>
    internal sealed class FeedbackNativeAttachmentPicker : IFeedbackAttachmentPicker
    {
        internal static readonly FeedbackNativeAttachmentPicker Default = new();

        private FeedbackNativeAttachmentPicker()
        {
        }

        internal static bool IsAvailableOnCurrentPlatform()
        {
#if UNITY_EDITOR || UNITY_STANDALONE_WIN
            return !IsSteamDeckOrBigPicture();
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
                    "Select Image",
                    string.Empty,
                    new[] { "Image", "png,jpg,jpeg" });
                completed(!string.IsNullOrWhiteSpace(path) && File.Exists(path)
                    ? new[] { path }
                    : Array.Empty<string>());
#elif UNITY_STANDALONE_WIN
                string[] paths = OpenWindowsFilePanel(remainingSlots);
                completed(paths ?? Array.Empty<string>());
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
                pathPtr = Marshal.AllocHGlobal(PathCapacity * sizeof(char));
                Marshal.WriteInt16(pathPtr, 0);
                // Pointer-only interop struct for IL2CPP safety; double null terminator required by Win32.
                filterPtr = Marshal.StringToHGlobalUni("Image (*.png;*.jpg;*.jpeg)\0*.png;*.jpg;*.jpeg\0\0");
                titlePtr = Marshal.StringToHGlobalUni("Select Image");

                uint flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir;
                if (remainingSlots > 1)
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
                    var buffer = new char[PathCapacity];
                    Marshal.Copy(pathPtr, buffer, 0, PathCapacity);
                    string[] parsed = ParseExplorerMultiSelectBuffer(buffer, remainingSlots);
                    var existing = new List<string>(parsed.Length);
                    for (int i = 0; i < parsed.Length; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(parsed[i]) && File.Exists(parsed[i]))
                            existing.Add(parsed[i]);
                    }
                    return existing.ToArray();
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
    }
}
