using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace ZeroEngine.Persistence.Core
{
    public enum VerifiedFileMutationStatus
    {
        Succeeded = 0,
        TransientUnavailable = 1,
        Failed = 2
    }

    public enum DirectoryBarrierStatus
    {
        Supported = 0,
        Unsupported = 1,
        Failed = 2
    }

    /// <summary>
    /// Explicitly separates three orthogonal OS guarantees:
    /// 1) verifying SHA-256 + durability on a single non-symlink handle,
    /// 2) publishing a single directory entry atomically, and
    /// 3) deleting or renaming a verified object exclusively via its open handle (Windows only).
    /// </summary>
    public readonly struct AtomicFileCapabilities
    {
        public AtomicFileCapabilities(
            bool supportsSingleHandleVerifyAndPersist,
            bool supportsAtomicDirectoryEntryPublish,
            bool supportsExclusiveHandleBoundDeleteAndRename,
            bool supportsDirectoryDurabilityBarrier)
        {
            SupportsSingleHandleVerifyAndPersist = supportsSingleHandleVerifyAndPersist;
            SupportsAtomicDirectoryEntryPublish = supportsAtomicDirectoryEntryPublish;
            SupportsExclusiveHandleBoundDeleteAndRename = supportsExclusiveHandleBoundDeleteAndRename;
            SupportsDirectoryDurabilityBarrier = supportsDirectoryDurabilityBarrier;
        }

        public bool SupportsSingleHandleVerifyAndPersist { get; }
        public bool SupportsAtomicDirectoryEntryPublish { get; }
        public bool SupportsExclusiveHandleBoundDeleteAndRename { get; }
        public bool SupportsDirectoryDurabilityBarrier { get; }
    }

    public readonly struct OsFileIdentity : IEquatable<OsFileIdentity>
    {
        public OsFileIdentity(ulong deviceId, ulong fileId, bool isRegularFile, bool isDirectory)
        {
            DeviceId = deviceId;
            FileId = fileId;
            IsRegularFile = isRegularFile;
            IsDirectory = isDirectory;
        }

        public ulong DeviceId { get; }
        public ulong FileId { get; }
        public bool IsRegularFile { get; }
        public bool IsDirectory { get; }
        public bool IsValid => DeviceId != 0 || FileId != 0;

        public bool Equals(OsFileIdentity other) =>
            DeviceId == other.DeviceId &&
            FileId == other.FileId &&
            IsRegularFile == other.IsRegularFile &&
            IsDirectory == other.IsDirectory;

        public override bool Equals(object obj) => obj is OsFileIdentity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = DeviceId.GetHashCode();
                hash = (hash * 397) ^ FileId.GetHashCode();
                hash = (hash * 397) ^ IsRegularFile.GetHashCode();
                hash = (hash * 397) ^ IsDirectory.GetHashCode();
                return hash;
            }
        }
    }

    public static class HandleBoundFileOps
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILE_DISPOSITION_INFO
        {
            public byte DeleteFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint DeleteAccess = 0x00010000;
        private const uint FileShareAll = 7;
        private const uint CreateNew = 1;
        private const uint OpenExisting = 3;
        private const uint FileAttributeNormal = 0x80;
        private const uint FileAttributeDirectory = 0x00000010;
        private const uint FileAttributeReparsePoint = 0x00000400;
        private const uint FileFlagOpenReparsePoint = 0x00200000;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const uint FileFlagWriteThrough = 0x80000000;
        private const uint FileTypeDisk = 0x0001;
        private const int FileRenameInfoClass = 3;
        private const int FileDispositionInfoClass = 4;

        private const uint PosixFileTypeMask = 0xF000;
        private const uint PosixRegularFileType = 0x8000;
        private const uint PosixDirectoryType = 0x4000;

        internal const int LinuxAtFdCwd = -100;
        internal const uint LinuxRenameNoReplace = 1u;
        internal const uint LinuxRenameExchange = 2u;
        internal const uint DarwinRenameSwap = 0x00000002u;
        internal const uint DarwinRenameExcl = 0x00000004u;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetFileType(SafeFileHandle hFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(
            SafeFileHandle hFile,
            out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle hFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(
            SafeFileHandle hFile,
            int fileInformationClass,
            ref FILE_DISPOSITION_INFO lpFileInformation,
            uint dwBufferSize);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
        private static extern bool SetFileInformationByHandlePtr(
            SafeFileHandle hFile,
            int fileInformationClass,
            IntPtr lpFileInformation,
            uint dwBufferSize);

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        internal static extern int PosixOpenLibc(string pathname, int flags, int mode);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        internal static extern int PosixFsyncLibc(int fd);

        [DllImport("libc", EntryPoint = "read", SetLastError = true)]
        private static extern IntPtr PosixReadLibc(int fd, [Out] byte[] buffer, UIntPtr count);

        [DllImport("libc", EntryPoint = "lseek", SetLastError = true)]
        private static extern IntPtr PosixLseekLibc(int fd, IntPtr offset, int whence);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        internal static extern int PosixCloseLibc(int fd);

        [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
        internal static extern int PosixRenameLibc(string oldpath, string newpath);

        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        internal static extern int PosixLinkLibc(string oldpath, string newpath);

        [DllImport("libc", EntryPoint = "unlink", SetLastError = true)]
        internal static extern int PosixUnlinkLibc(string pathname);

        [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
        private static extern int PosixFstatLibc(int fd, [Out] byte[] statBuf);

        [DllImport("libc", EntryPoint = "__fxstat", SetLastError = true)]
        private static extern int PosixFxstatLibc(int ver, int fd, [Out] byte[] statBuf);

        [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
        private static extern int PosixRenameAt2Libc(int olddirfd, string oldpath, int newdirfd, string newpath, uint flags);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "open", SetLastError = true)]
        internal static extern int PosixOpenDarwin(string pathname, int flags, int mode);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "fsync", SetLastError = true)]
        internal static extern int PosixFsyncDarwin(int fd);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "read", SetLastError = true)]
        private static extern IntPtr PosixReadDarwin(int fd, [Out] byte[] buffer, UIntPtr count);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "lseek", SetLastError = true)]
        private static extern long PosixLseekDarwin(int fd, long offset, int whence);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "close", SetLastError = true)]
        internal static extern int PosixCloseDarwin(int fd);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "rename", SetLastError = true)]
        internal static extern int PosixRenameDarwin(string oldpath, string newpath);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "renamex_np", SetLastError = true)]
        private static extern int PosixRenameXDarwin(string oldpath, string newpath, uint flags);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "link", SetLastError = true)]
        internal static extern int PosixLinkDarwin(string oldpath, string newpath);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "unlink", SetLastError = true)]
        internal static extern int PosixUnlinkDarwin(string pathname);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "fstat", SetLastError = true)]
        private static extern int PosixFstatDarwinArm64(int fd, [Out] byte[] statBuf);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "fstat$INODE64", SetLastError = true)]
        private static extern int PosixFstatDarwinX64(int fd, [Out] byte[] statBuf);

        public static bool IsWindowsPlatform =>
            Environment.OSVersion.Platform == PlatformID.Win32NT;

        public static bool IsDarwinPosix()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return true;
#else
            return RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
#endif
        }

        public static int GetPosixNoFollowFlag(bool isDarwin, Architecture architecture)
        {
            if (isDarwin)
                return 0x0100;
            // Linux ARM uses bit 15. The x86 Linux ABI uses bit 17.
            return architecture == Architecture.Arm || architecture == Architecture.Arm64
                ? 1 << 15
                : 1 << 17;
        }

        internal static bool IsTransientPosixError(int errno, bool isDarwin) =>
            errno == 4 ||  // EINTR
            errno == 5 ||  // EIO
            errno == 13 || // EACCES
            errno == 16 || // EBUSY
            errno == 23 || // ENFILE
            errno == 24 || // EMFILE
            errno == 28 || // ENOSPC
            errno == (isDarwin ? 35 : 11); // EAGAIN / EWOULDBLOCK

        internal static bool IsTransientWin32FileError(int win32Error) =>
            win32Error == 5 ||    // ERROR_ACCESS_DENIED
            win32Error == 21 ||   // ERROR_NOT_READY
            win32Error == 31 ||   // ERROR_GEN_FAILURE
            win32Error == 32 ||   // ERROR_SHARING_VIOLATION
            win32Error == 33 ||   // ERROR_LOCK_VIOLATION
            win32Error == 39 ||   // ERROR_HANDLE_DISK_FULL
            win32Error == 53 ||   // ERROR_BAD_NETPATH
            win32Error == 54 ||   // ERROR_NETWORK_BUSY
            win32Error == 59 ||   // ERROR_UNEXP_NET_ERR
            win32Error == 112 ||  // ERROR_DISK_FULL
            win32Error == 121 ||  // ERROR_SEM_TIMEOUT
            win32Error == 1237 || // ERROR_RETRY
            win32Error == 1450;   // ERROR_NO_SYSTEM_RESOURCES

        internal static IOException CreateWin32IoException(string operation, string path, int win32Error) =>
            new IOException(
                $"{operation} failed for '{path}' with Win32 error {win32Error}.",
                unchecked((int)(0x80070000u | (uint)(win32Error & 0xFFFF))));

        internal static int TryPosixRenameAt2OrX(string source, string destination, bool isDarwin, bool noReplace, out int errno)
        {
            errno = 0;
            try
            {
                int rc;
                if (isDarwin)
                {
                    uint flags = noReplace ? DarwinRenameExcl : DarwinRenameSwap;
                    rc = PosixRenameXDarwin(source, destination, flags);
                }
                else
                {
                    uint flags = noReplace ? LinuxRenameNoReplace : LinuxRenameExchange;
                    rc = PosixRenameAt2Libc(LinuxAtFdCwd, source, LinuxAtFdCwd, destination, flags);
                }

                if (rc == 0)
                    return 0;
                errno = Marshal.GetLastWin32Error();
                return -1;
            }
            catch (EntryPointNotFoundException)
            {
                errno = isDarwin ? 78 : 38; // ENOSYS
                return -1;
            }
        }

        internal static bool TryPosixFstatIdentity(
            int fd,
            bool isDarwin,
            out OsFileIdentity identity,
            out int errno,
            out bool unsupportedAbi)
        {
            identity = default;
            errno = 0;
            unsupportedAbi = false;

            Architecture arch = RuntimeInformation.ProcessArchitecture;
            byte[] buf = new byte[256];
            int rc;
            if (isDarwin)
            {
                if (arch != Architecture.Arm64 && arch != Architecture.X64)
                {
                    unsupportedAbi = true;
                    return false;
                }

                try
                {
                    rc = arch == Architecture.X64
                        ? PosixFstatDarwinX64(fd, buf)
                        : PosixFstatDarwinArm64(fd, buf);
                }
                catch (EntryPointNotFoundException)
                {
                    rc = PosixFstatDarwinArm64(fd, buf);
                }

                if (rc != 0)
                {
                    errno = Marshal.GetLastWin32Error();
                    return false;
                }

                // Darwin 64-bit struct stat: st_dev int32 @0, st_mode uint16 @4, st_nlink uint16 @6, st_ino uint64 @8.
                ulong dev = unchecked((uint)BitConverter.ToInt32(buf, 0));
                uint mode = BitConverter.ToUInt16(buf, 4);
                ulong ino = BitConverter.ToUInt64(buf, 8);
                uint fileType = mode & PosixFileTypeMask;
                identity = new OsFileIdentity(
                    dev,
                    ino,
                    isRegularFile: fileType == PosixRegularFileType,
                    isDirectory: fileType == PosixDirectoryType);
                return true;
            }

            if (arch != Architecture.X64 && arch != Architecture.Arm64)
            {
                unsupportedAbi = true;
                return false;
            }

            try
            {
                rc = PosixFstatLibc(fd, buf);
            }
            catch (EntryPointNotFoundException)
            {
                int ver = arch == Architecture.X64 ? 1 : 0;
                rc = PosixFxstatLibc(ver, fd, buf);
            }

            if (rc != 0)
            {
                errno = Marshal.GetLastWin32Error();
                return false;
            }

            // Linux/Android x86_64: st_dev u64 @0, st_ino u64 @8, st_nlink u64 @16, st_mode u32 @24.
            // Linux/Android arm64 (asm-generic): st_dev u64 @0, st_ino u64 @8, st_mode u32 @16.
            ulong linuxDev = BitConverter.ToUInt64(buf, 0);
            ulong linuxIno = BitConverter.ToUInt64(buf, 8);
            int modeOffset = arch == Architecture.X64 ? 24 : 16;
            uint linuxMode = BitConverter.ToUInt32(buf, modeOffset);
            uint linuxFileType = linuxMode & PosixFileTypeMask;
            identity = new OsFileIdentity(
                linuxDev,
                linuxIno,
                isRegularFile: linuxFileType == PosixRegularFileType,
                isDirectory: linuxFileType == PosixDirectoryType);
            return true;
        }

        /// <summary>
        /// Probes exact OS file identity and type without following symlinks/reparse points.
        /// Never folds access or I/O errors into notFound.
        /// </summary>
        public static VerifiedFileMutationStatus TryGetFileIdentityNoFollow(
            string path,
            out OsFileIdentity identity,
            out bool notFound,
            out Exception transientCause)
        {
            identity = default;
            notFound = false;
            transientCause = null;
            if (string.IsNullOrEmpty(path))
                return VerifiedFileMutationStatus.Failed;

            if (IsWindowsPlatform)
            {
                SafeFileHandle handle = CreateFileW(
                    VerifiedFileIO.ToFileAccessPath(path),
                    0,
                    FileShareAll,
                    IntPtr.Zero,
                    OpenExisting,
                    FileAttributeNormal | FileFlagOpenReparsePoint | FileFlagBackupSemantics,
                    IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    if (err == 2 || err == 3)
                    {
                        notFound = true;
                        return VerifiedFileMutationStatus.Failed;
                    }
                    if (IsTransientWin32FileError(err))
                    {
                        transientCause = CreateWin32IoException("Probe file identity", path, err);
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }

                using (handle)
                {
                    if (!GetFileInformationByHandle(handle, out BY_HANDLE_FILE_INFORMATION info))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (IsTransientWin32FileError(err))
                        {
                            transientCause = CreateWin32IoException("GetFileInformationByHandle", path, err);
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
                        return VerifiedFileMutationStatus.Failed;

                    bool isDir = (info.FileAttributes & FileAttributeDirectory) != 0;
                    uint fileType = GetFileType(handle);
                    bool isReg = !isDir && fileType == FileTypeDisk;
                    ulong fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                    identity = new OsFileIdentity(info.VolumeSerialNumber, fileIndex, isReg, isDir);
                    return VerifiedFileMutationStatus.Succeeded;
                }
            }

            bool isDarwin = IsDarwinPosix();
            const int oRdOnly = 0;
            const int eNoEnt = 2;
            const int eNotDir = 20;
            int eLoop = isDarwin ? 62 : 40;
            int oNoFollow = GetPosixNoFollowFlag(isDarwin, RuntimeInformation.ProcessArchitecture);
            int oNonBlock = isDarwin ? 0x0004 : 0x0800;
            int fd = -1;
            try
            {
                fd = isDarwin
                    ? PosixOpenDarwin(path, oRdOnly | oNoFollow | oNonBlock, 0)
                    : PosixOpenLibc(path, oRdOnly | oNoFollow | oNonBlock, 0);
                if (fd < 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == eNoEnt || err == eNotDir)
                    {
                        notFound = true;
                        return VerifiedFileMutationStatus.Failed;
                    }
                    if (err == eLoop)
                        return VerifiedFileMutationStatus.Failed;
                    if (IsTransientPosixError(err, isDarwin))
                    {
                        transientCause = new IOException($"POSIX open failed for '{path}' with errno {err}.");
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }

                if (!TryPosixFstatIdentity(fd, isDarwin, out identity, out int fstatErr, out bool unsupportedAbi))
                {
                    if (unsupportedAbi)
                        return VerifiedFileMutationStatus.Failed;
                    if (IsTransientPosixError(fstatErr, isDarwin))
                    {
                        transientCause = new IOException($"POSIX fstat failed for '{path}' with errno {fstatErr}.");
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }

                return VerifiedFileMutationStatus.Succeeded;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                return VerifiedFileMutationStatus.Failed;
            }
            finally
            {
                if (fd >= 0)
                {
                    try { ClosePosixDescriptor(fd, isDarwin); }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Checks whether <paramref name="pathA"/> and <paramref name="pathB"/> refer to the same
        /// canonical file, detecting both identical/case-aliased paths and hardlinks (same OS
        /// device/volume + inode/file-index) across Windows and POSIX.
        /// </summary>
        public static bool AreSameCanonicalFile(string pathA, string pathB)
        {
            if (string.IsNullOrEmpty(pathA) || string.IsNullOrEmpty(pathB))
                return false;

            string fullA;
            string fullB;
            try
            {
                fullA = Path.GetFullPath(pathA);
                fullB = Path.GetFullPath(pathB);
            }
            catch
            {
                return false;
            }

            if (StringComparer.Ordinal.Equals(fullA, fullB))
                return true;

            VerifiedFileMutationStatus statusA = TryGetFileIdentityNoFollow(fullA, out OsFileIdentity idA, out bool missingA, out _);
            VerifiedFileMutationStatus statusB = TryGetFileIdentityNoFollow(fullB, out OsFileIdentity idB, out bool missingB, out _);
            if (statusA == VerifiedFileMutationStatus.Succeeded &&
                statusB == VerifiedFileMutationStatus.Succeeded &&
                idA.IsValid &&
                idB.IsValid)
            {
                return idA.DeviceId == idB.DeviceId && idA.FileId == idB.FileId;
            }

            // If either file does not yet exist on Windows (or Darwin case-insensitive volume),
            // compare case-insensitively on Windows so role aliasing is caught before creation.
            if (IsWindowsPlatform && (missingA || missingB) && StringComparer.OrdinalIgnoreCase.Equals(fullA, fullB))
                return true;

            return false;
        }

        /// <summary>
        /// Checks whether an existing path is a directory or symlink/reparse point.
        /// Returns false if the path does not exist or is an ordinary regular file.
        /// </summary>
        public static bool IsDirectoryOrReparsePoint(string path, out Exception transientCause)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(path))
                return false;

            string accessPath = VerifiedFileIO.ToFileAccessPath(path);
            try
            {
                if (Directory.Exists(accessPath))
                    return true;

                if (IsWindowsPlatform)
                {
                    SafeFileHandle handle = CreateFileW(
                        accessPath,
                        0,
                        FileShareAll,
                        IntPtr.Zero,
                        OpenExisting,
                        FileAttributeNormal | FileFlagOpenReparsePoint,
                        IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        int err = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        if (err == 2 || err == 3)
                            return false;
                        if (IsTransientWin32FileError(err))
                        {
                            transientCause = CreateWin32IoException("Probe non-reparse", path, err);
                            return true;
                        }
                        return true;
                    }

                    using (handle)
                    {
                        VerifiedFileMutationStatus infoStatus = TryReadNonReparseInfo(
                            handle, "GetFileInformationByHandle", path, out transientCause);
                        return infoStatus != VerifiedFileMutationStatus.Succeeded;
                    }
                }

                if (!IsWindowsPlatform)
                {
                    VerifiedFileMutationStatus probe = TryGetFileIdentityNoFollow(
                        path,
                        out OsFileIdentity id,
                        out bool notFound,
                        out transientCause);
                    if (notFound)
                        return false;
                    if (probe == VerifiedFileMutationStatus.TransientUnavailable)
                        return true;
                    if (probe != VerifiedFileMutationStatus.Succeeded)
                        return true;
                    return !id.IsRegularFile;
                }

                FileAttributes attrs = File.GetAttributes(accessPath);
                return (attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return true;
            }
            catch
            {
                return true;
            }
        }

        private static VerifiedFileMutationStatus TryReadNonReparseInfo(
            SafeFileHandle handle,
            string operation,
            string path,
            out Exception transientCause) =>
            TryReadNonReparseInfo(handle, operation, path, out _, out transientCause);

        private static VerifiedFileMutationStatus TryReadNonReparseInfo(
            SafeFileHandle handle,
            string operation,
            string path,
            out OsFileIdentity identity,
            out Exception transientCause)
        {
            identity = default;
            transientCause = null;
            if (!GetFileInformationByHandle(handle, out BY_HANDLE_FILE_INFORMATION fileInfo))
            {
                int err = Marshal.GetLastWin32Error();
                if (IsTransientWin32FileError(err))
                {
                    transientCause = CreateWin32IoException(operation, path, err);
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                return VerifiedFileMutationStatus.Failed;
            }

            if ((fileInfo.FileAttributes & (FileAttributeReparsePoint | FileAttributeDirectory)) != 0)
                return VerifiedFileMutationStatus.Failed;
            if (GetFileType(handle) != FileTypeDisk)
                return VerifiedFileMutationStatus.Failed;

            ulong fileIndex = ((ulong)fileInfo.FileIndexHigh << 32) | fileInfo.FileIndexLow;
            identity = new OsFileIdentity(fileInfo.VolumeSerialNumber, fileIndex, isRegularFile: true, isDirectory: false);
            return VerifiedFileMutationStatus.Succeeded;
        }

        private sealed class PosixFileHandleLease : SafeHandleMinusOneIsInvalid
        {
            private readonly bool _isDarwin;

            internal PosixFileHandleLease(int fd, bool isDarwin) : base(ownsHandle: true)
            {
                _isDarwin = isDarwin;
                SetHandle(new IntPtr(fd));
            }

            internal int RawFd => handle.ToInt32();
            internal bool IsDarwin => _isDarwin;

            protected override bool ReleaseHandle() => ClosePosixDescriptor(handle.ToInt32(), _isDarwin) == 0;
        }

        internal static VerifiedFileMutationStatus TryReverifyPosixLeaseContent(IDisposable heldLease, string expectedSha256, out Exception transientCause)
        {
            transientCause = null;
            if (IsWindowsPlatform || string.IsNullOrEmpty(expectedSha256) || !(heldLease is PosixFileHandleLease posix) || posix.IsInvalid || posix.IsClosed)
                return VerifiedFileMutationStatus.Succeeded;
            int fd = posix.RawFd; bool isDarwin = posix.IsDarwin;
            if ((isDarwin ? PosixLseekDarwin(fd, 0, 0) : PosixLseekLibc(fd, IntPtr.Zero, 0).ToInt64()) < 0)
                return ClassifyPosixError(Marshal.GetLastWin32Error(), isDarwin, "lseek reverify", out transientCause);
            if (!TryHashPosixDescriptor(fd, isDarwin, out string actualSha, out int readErr))
                return ClassifyPosixError(readErr, isDarwin, "read reverify", out transientCause);
            if (!VerifiedFileIO.DigestEquals(actualSha, expectedSha256)) return VerifiedFileMutationStatus.Failed;
            if ((isDarwin ? PosixFsyncDarwin(fd) : PosixFsyncLibc(fd)) != 0)
                return ClassifyPosixError(Marshal.GetLastWin32Error(), isDarwin, "fsync reverify", out transientCause);
            return VerifiedFileMutationStatus.Succeeded;
        }

        private static VerifiedFileMutationStatus ClassifyPosixError(int errno, bool isDarwin, string op, out Exception transientCause)
        {
            transientCause = IsTransientPosixError(errno, isDarwin) ? new IOException($"POSIX {op} failed with errno {errno}.") : null;
            return transientCause != null ? VerifiedFileMutationStatus.TransientUnavailable : VerifiedFileMutationStatus.Failed;
        }

        internal static void WriteCreateNewStagingFile(
            string path, ArraySegment<byte> data, out bool alreadyExists, out bool partialLeftOnDisk,
            out OsFileIdentity createdIdentity, out string partialSha256,
            Action<Stream, ArraySegment<byte>> writeOverride = null, bool simulateCleanupFailureForTests = false)
        {
            alreadyExists = false; partialLeftOnDisk = false; createdIdentity = default; partialSha256 = null;
            string accessPath = VerifiedFileIO.ToFileAccessPath(path);
            if (IsWindowsPlatform)
            {
                SafeFileHandle handle = CreateFileW(accessPath, GenericRead | GenericWrite | DeleteAccess, 0, IntPtr.Zero,
                    CreateNew, FileAttributeNormal | FileFlagOpenReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error(); handle.Dispose();
                    if (err == 80 || err == 183) { alreadyExists = true; return; }
                    throw CreateWin32IoException("Exclusive CreateNew staging open", path, err);
                }
                TryReadNonReparseInfo(handle, "CreateNew staging info", path, out createdIdentity, out _);
                FileStream stream = null; bool completed = false;
                try
                {
                    stream = new FileStream(handle, FileAccess.ReadWrite, 65536);
                    if (writeOverride != null) writeOverride(stream, data);
                    else { if (data.Count > 0) stream.Write(data.Array, data.Offset, data.Count); stream.Flush(); }
                    stream.Dispose(); stream = null; completed = true;
                }
                finally
                {
                    if (!completed)
                    {
                        bool unlinked = false;
                        if (!simulateCleanupFailureForTests)
                        {
                            try { var disp = new FILE_DISPOSITION_INFO { DeleteFile = 1 }; unlinked = SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disp, (uint)Marshal.SizeOf<FILE_DISPOSITION_INFO>()); }
                            catch { }
                        }
                        if (!unlinked)
                        {
                            partialLeftOnDisk = true;
                            if (stream != null) { try { stream.Flush(); stream.Position = 0; partialSha256 = VerifiedFileIO.ComputeSha256(stream); } catch { } }
                        }
                        try { stream?.Dispose(); } catch { }
                    }
                    handle.Dispose();
                }
                return;
            }

            FileStream posixStream;
            try { posixStream = new FileStream(accessPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 80 || (ex.HResult & 0xFFFF) == 183 || ex.HResult == 17) { alreadyExists = true; return; }

            bool hasId = TryGetFileIdentityNoFollow(path, out createdIdentity, out bool missing, out _) == VerifiedFileMutationStatus.Succeeded && !missing && createdIdentity.IsRegularFile;
            try
            {
                if (writeOverride != null) writeOverride(posixStream, data);
                else { if (data.Count > 0) posixStream.Write(data.Array, data.Offset, data.Count); posixStream.Flush(); }
                posixStream.Dispose();
            }
            catch
            {
                try { posixStream.Flush(); posixStream.Position = 0; partialSha256 = VerifiedFileIO.ComputeSha256(posixStream); } catch { }
                try { posixStream.Dispose(); } catch { }
                if (hasId && TryGetFileIdentityNoFollow(path, out OsFileIdentity curId, out bool curMissing, out _) == VerifiedFileMutationStatus.Succeeded && !curMissing && curId.Equals(createdIdentity))
                {
                    bool unlinked = false;
                    if (!simulateCleanupFailureForTests)
                    {
                        try { bool isDarwin = IsDarwinPosix(); int rc = isDarwin ? PosixUnlinkDarwin(path) : PosixUnlinkLibc(path); unlinked = rc == 0 || Marshal.GetLastWin32Error() == 2; } catch { }
                    }
                    if (!unlinked) partialLeftOnDisk = true;
                }
                throw;
            }
        }

        internal static VerifiedFileMutationStatus TryDeleteVerifiedStagingFile(string path, string expectedSha256, OsFileIdentity? expectedIdentity)
        {
            if (IsWindowsPlatform)
                return TryAtomicallyDeleteVerifiedFile(path, expectedSha256, true, out _, expectedIdentity);
            VerifiedFileMutationStatus probe = TryGetFileIdentityNoFollow(path, out OsFileIdentity id, out bool missing, out _);
            if (missing) return VerifiedFileMutationStatus.Succeeded;
            if (probe == VerifiedFileMutationStatus.TransientUnavailable) return probe;
            if (probe != VerifiedFileMutationStatus.Succeeded || !id.IsRegularFile || (expectedIdentity.HasValue && !id.Equals(expectedIdentity.Value)))
                return VerifiedFileMutationStatus.Failed;
            if (!VerifiedFileIO.DigestEquals(VerifiedFileIO.ComputeSha256OfFile(path, "<missing>"), expectedSha256))
                return VerifiedFileMutationStatus.Failed;
            if (TryGetFileIdentityNoFollow(path, out OsFileIdentity cur, out bool curMissing, out _) != VerifiedFileMutationStatus.Succeeded || curMissing || !cur.Equals(id))
                return curMissing ? VerifiedFileMutationStatus.Succeeded : VerifiedFileMutationStatus.Failed;
            bool isDarwin = IsDarwinPosix();
            int rc = isDarwin ? PosixUnlinkDarwin(path) : PosixUnlinkLibc(path);
            return (rc == 0 || Marshal.GetLastWin32Error() == 2) ? VerifiedFileMutationStatus.Succeeded : VerifiedFileMutationStatus.TransientUnavailable;
        }

        internal static int ClosePosixDescriptor(int fd, bool isDarwin) =>
            isDarwin ? PosixCloseDarwin(fd) : PosixCloseLibc(fd);

        private static bool TryHashPosixDescriptor(int fd, bool isDarwin, out string digest, out int errno)
        {
            const int InterruptedSystemCall = 4;
            digest = null;
            errno = 0;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                using SHA256 sha = SHA256.Create();
                var bufferLength = new UIntPtr((uint)buffer.Length);
                while (true)
                {
                    long count = (isDarwin
                        ? PosixReadDarwin(fd, buffer, bufferLength)
                        : PosixReadLibc(fd, buffer, bufferLength)).ToInt64();
                    if (count == 0)
                        break;
                    if (count < 0)
                    {
                        int readErrno = Marshal.GetLastWin32Error();
                        if (readErrno == InterruptedSystemCall)
                            continue;
                        errno = readErrno;
                        return false;
                    }
                    sha.TransformBlock(buffer, 0, (int)count, buffer, 0);
                }

                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                digest = VerifiedFileIO.ToLowerHex(sha.Hash);
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        private sealed class OwnedFileHandleLease : IDisposable
        {
            private FileStream _stream;
            private SafeFileHandle _handle;

            public OwnedFileHandleLease(FileStream stream, SafeFileHandle handle)
            {
                _stream = stream;
                _handle = handle;
            }

            public void Dispose()
            {
                FileStream stream = System.Threading.Interlocked.Exchange(ref _stream, null);
                SafeFileHandle handle = System.Threading.Interlocked.Exchange(ref _handle, null);
                DisposeStreamAndHandle(stream, handle);
            }
        }

        private static void DisposeStreamAndHandle(FileStream stream, SafeFileHandle handle)
        {
            try
            {
                stream?.Dispose();
            }
            finally
            {
                handle?.Dispose();
            }
        }

        /// <summary>
        /// Verifies SHA-256 and flushes file buffers to durable storage on ONE non-reparse /
        /// O_NOFOLLOW open handle (zero TOCTOU between SHA verification and durability barrier),
        /// returning the open handle in <paramref name="heldHandle"/>. Note: on POSIX, holding an
        /// open fd guarantees identity of the verified inode/fsync but does not prevent another
        /// uncoordinated process from replacing the directory entry.
        /// </summary>
        public static VerifiedFileMutationStatus TryAcquireVerifiedDurableHandle(
            string path,
            string expectedSha256,
            out IDisposable heldHandle,
            out Exception transientCause) =>
            TryAcquireVerifiedDurableHandle(path, expectedSha256, out _, out heldHandle, out transientCause);

        public static VerifiedFileMutationStatus TryAcquireVerifiedDurableHandle(
            string path,
            string expectedSha256,
            out OsFileIdentity verifiedIdentity,
            out IDisposable heldHandle,
            out Exception transientCause)
        {
            verifiedIdentity = default;
            heldHandle = null;
            transientCause = null;
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(expectedSha256))
                return VerifiedFileMutationStatus.Failed;

            if (!IsWindowsPlatform)
            {
                bool isDarwin = IsDarwinPosix();
                int oRdWr = 2;
                int oNoFollow = GetPosixNoFollowFlag(isDarwin, RuntimeInformation.ProcessArchitecture);
                int oNonBlock = isDarwin ? 0x0004 : 0x0800;
                int fd = -1;
                try
                {
                    fd = isDarwin
                        ? PosixOpenDarwin(path, oRdWr | oNoFollow | oNonBlock, 0)
                        : PosixOpenLibc(path, oRdWr | oNoFollow | oNonBlock, 0);
                    if (fd < 0)
                    {
                        int errno = Marshal.GetLastWin32Error();
                        if (IsTransientPosixError(errno, isDarwin))
                        {
                            transientCause = new IOException($"POSIX O_NOFOLLOW open failed for '{path}' with errno {errno}.");
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if (!TryPosixFstatIdentity(fd, isDarwin, out OsFileIdentity fstatId, out int fstatErr, out bool unsupportedAbi))
                    {
                        if (!unsupportedAbi && IsTransientPosixError(fstatErr, isDarwin))
                        {
                            transientCause = new IOException($"POSIX fstat failed for '{path}' with errno {fstatErr}.");
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if (!fstatId.IsRegularFile)
                        return VerifiedFileMutationStatus.Failed;

                    long resetPos = isDarwin ? PosixLseekDarwin(fd, 0, 0) : PosixLseekLibc(fd, IntPtr.Zero, 0).ToInt64();
                    if (resetPos < 0)
                    {
                        int seekErr = Marshal.GetLastWin32Error();
                        if (IsTransientPosixError(seekErr, isDarwin))
                        {
                            transientCause = new IOException($"POSIX lseek failed for '{path}' with errno {seekErr}.");
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if (!TryHashPosixDescriptor(fd, isDarwin, out string actualSha, out int readErr))
                    {
                        if (IsTransientPosixError(readErr, isDarwin))
                        {
                            transientCause = new IOException($"POSIX read failed for '{path}' with errno {readErr}.");
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if (!VerifiedFileIO.DigestEquals(actualSha, expectedSha256))
                        return VerifiedFileMutationStatus.Failed;

                    int syncRc = isDarwin ? PosixFsyncDarwin(fd) : PosixFsyncLibc(fd);
                    if (syncRc != 0)
                    {
                        int syncErr = Marshal.GetLastWin32Error();
                        if (IsTransientPosixError(syncErr, isDarwin))
                        {
                            transientCause = new IOException($"POSIX fsync failed for '{path}' with errno {syncErr}.");
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    verifiedIdentity = fstatId;
                    heldHandle = new PosixFileHandleLease(fd, isDarwin);
                    fd = -1;
                    return VerifiedFileMutationStatus.Succeeded;
                }
                catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
                {
                    transientCause = ex;
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                catch
                {
                    return VerifiedFileMutationStatus.Failed;
                }
                finally
                {
                    if (fd >= 0)
                    {
                        try { ClosePosixDescriptor(fd, isDarwin); }
                        catch { }
                    }
                }
            }

            SafeFileHandle handle = CreateFileW(
                VerifiedFileIO.ToFileAccessPath(path),
                GenericRead | GenericWrite,
                0,
                IntPtr.Zero,
                OpenExisting,
                FileAttributeNormal | FileFlagOpenReparsePoint | FileFlagWriteThrough,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (IsTransientWin32FileError(err))
                {
                    transientCause = CreateWin32IoException("Exclusive verify-persist open", path, err);
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                return VerifiedFileMutationStatus.Failed;
            }

            FileStream heldStream = null;
            try
            {
                VerifiedFileMutationStatus infoStatus = TryReadNonReparseInfo(
                    handle, "GetFileInformationByHandle", path, out OsFileIdentity handleIdentity, out transientCause);
                if (infoStatus != VerifiedFileMutationStatus.Succeeded)
                {
                    DisposeStreamAndHandle(null, handle);
                    return infoStatus;
                }

                heldStream = new FileStream(handle, FileAccess.ReadWrite);
                string actualSha = VerifiedFileIO.ComputeSha256(heldStream);
                if (!VerifiedFileIO.DigestEquals(actualSha, expectedSha256))
                {
                    DisposeStreamAndHandle(heldStream, handle);
                    return VerifiedFileMutationStatus.Failed;
                }

                if (!FlushFileBuffers(handle))
                {
                    int flushErr = Marshal.GetLastWin32Error();
                    DisposeStreamAndHandle(heldStream, handle);
                    if (IsTransientWin32FileError(flushErr))
                    {
                        transientCause = CreateWin32IoException("FlushFileBuffers", path, flushErr);
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }

                verifiedIdentity = handleIdentity;
                heldHandle = new OwnedFileHandleLease(heldStream, handle);
                return VerifiedFileMutationStatus.Succeeded;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                DisposeStreamAndHandle(heldStream, handle);
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                DisposeStreamAndHandle(heldStream, handle);
                return VerifiedFileMutationStatus.Failed;
            }
        }

        public static VerifiedFileMutationStatus TryVerifyAndPersistFileHandleBound(
            string path,
            string expectedSha256,
            out Exception transientCause)
        {
            VerifiedFileMutationStatus status = TryAcquireVerifiedDurableHandle(
                path, expectedSha256, out IDisposable heldHandle, out transientCause);
            heldHandle?.Dispose();
            return status;
        }

        /// <summary>
        /// Deletes <paramref name="path"/> only after verifying it is not a reparse point and its
        /// SHA-256 matches <paramref name="expectedSha256"/> on the exact open exclusive handle
        /// (Windows only). On platforms lacking exclusive handle-bound unlink, fails closed
        /// without path-based deletion (returns Succeeded only if already absent).
        /// </summary>
        public static VerifiedFileMutationStatus TryAtomicallyDeleteVerifiedFile(
            string path,
            string expectedSha256,
            bool supportsHandleBoundMutation,
            out Exception transientCause) =>
            TryAtomicallyDeleteVerifiedFile(
                path,
                expectedSha256,
                supportsHandleBoundMutation,
                out transientCause,
                expectedIdentity: null);

        /// <summary>
        /// Deletes <paramref name="path"/> only after verifying it is not a reparse point,
        /// optionally verifying its <see cref="OsFileIdentity"/> matches <paramref name="expectedIdentity"/>,
        /// and verifying its SHA-256 matches <paramref name="expectedSha256"/> on the exact open
        /// exclusive handle (Windows only). On platforms lacking exclusive handle-bound unlink,
        /// fails closed without path-based deletion (returns Succeeded only if already absent).
        /// </summary>
        public static VerifiedFileMutationStatus TryAtomicallyDeleteVerifiedFile(
            string path,
            string expectedSha256,
            bool supportsHandleBoundMutation,
            out Exception transientCause,
            OsFileIdentity? expectedIdentity)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(expectedSha256))
                return VerifiedFileMutationStatus.Failed;
            if (expectedIdentity.HasValue && !expectedIdentity.Value.IsValid)
                return VerifiedFileMutationStatus.Failed;

            if (!supportsHandleBoundMutation || !IsWindowsPlatform)
            {
                try
                {
                    using var probe = File.Open(
                        VerifiedFileIO.ToFileAccessPath(path),
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read);
                    return VerifiedFileMutationStatus.Failed;
                }
                catch (FileNotFoundException)
                {
                    return VerifiedFileMutationStatus.Succeeded;
                }
                catch (DirectoryNotFoundException)
                {
                    return VerifiedFileMutationStatus.Succeeded;
                }
                catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
                {
                    transientCause = ex;
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                catch
                {
                    return VerifiedFileMutationStatus.Failed;
                }
            }

            SafeFileHandle handle = CreateFileW(
                VerifiedFileIO.ToFileAccessPath(path),
                GenericRead | DeleteAccess,
                0,
                IntPtr.Zero,
                OpenExisting,
                FileAttributeNormal | FileFlagOpenReparsePoint,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err == 2 || err == 3)
                    return VerifiedFileMutationStatus.Succeeded;
                if (IsTransientWin32FileError(err))
                {
                    transientCause = CreateWin32IoException("Exclusive delete open", path, err);
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                return VerifiedFileMutationStatus.Failed;
            }

            try
            {
                using (handle)
                {
                    VerifiedFileMutationStatus infoStatus = TryReadNonReparseInfo(
                        handle, "GetFileInformationByHandle", path, out OsFileIdentity handleIdentity, out transientCause);
                    if (infoStatus != VerifiedFileMutationStatus.Succeeded)
                        return infoStatus;
                    if (expectedIdentity.HasValue && !handleIdentity.Equals(expectedIdentity.Value))
                        return VerifiedFileMutationStatus.Failed;

                    using var sourceStream = new FileStream(handle, FileAccess.Read);
                    string actualSha = VerifiedFileIO.ComputeSha256(sourceStream);
                    if (!VerifiedFileIO.DigestEquals(actualSha, expectedSha256))
                        return VerifiedFileMutationStatus.Failed;

                    var disposition = new FILE_DISPOSITION_INFO { DeleteFile = 1 };
                    if (SetFileInformationByHandle(
                            handle,
                            FileDispositionInfoClass,
                            ref disposition,
                            (uint)Marshal.SizeOf<FILE_DISPOSITION_INFO>()))
                    {
                        return VerifiedFileMutationStatus.Succeeded;
                    }

                    int dispErr = Marshal.GetLastWin32Error();
                    if (IsTransientWin32FileError(dispErr))
                    {
                        transientCause = CreateWin32IoException("FileDispositionInfo unlink", path, dispErr);
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                return VerifiedFileMutationStatus.Failed;
            }
        }

        /// <summary>
        /// Renames <paramref name="path"/> to <paramref name="destinationPath"/> within the same
        /// parent directory only after verifying it is not a reparse point and its SHA-256 matches
        /// <paramref name="expectedSha256"/> on the exact open exclusive handle (Windows only),
        /// flushing buffers on that handle before releasing it.
        /// </summary>
        public static VerifiedFileMutationStatus TryAtomicallyRenameVerifiedFile(
            string path,
            string destinationPath,
            string expectedSha256,
            bool supportsHandleBoundMutation,
            out Exception transientCause)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(destinationPath) || string.IsNullOrEmpty(expectedSha256))
                return VerifiedFileMutationStatus.Failed;

            string fullSource = Path.GetFullPath(path), fullDest = Path.GetFullPath(destinationPath);
            string sourceDir = Path.GetDirectoryName(fullSource), destDir = Path.GetDirectoryName(fullDest);
            if (string.IsNullOrEmpty(sourceDir) || !VerifiedFileIO.PathComparer.Equals(sourceDir, destDir))
                return VerifiedFileMutationStatus.Failed;
            try
            {
                if ((File.GetAttributes(VerifiedFileIO.ToFileAccessPath(sourceDir)) & FileAttributes.ReparsePoint) != 0)
                    return VerifiedFileMutationStatus.Failed;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch { return VerifiedFileMutationStatus.Failed; }

            if (!supportsHandleBoundMutation || !IsWindowsPlatform)
                return VerifiedFileMutationStatus.Failed;

            return TryRenameVerifiedHandleWindows(fullSource, fullDest, expectedSha256,
                allowAlreadyPublishedAtDest: true, out _, out _, out transientCause);
        }

        internal static VerifiedFileMutationStatus TryPublishVerifiedSourceCreateOnlyWindows(
            string source,
            string destination,
            string expectedSha256,
            out bool destinationAlreadyExists,
            out bool sourceMismatch,
            out Exception transientCause)
        {
            destinationAlreadyExists = false; sourceMismatch = false; transientCause = null;
            if (!IsWindowsPlatform || string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destination) || string.IsNullOrEmpty(expectedSha256))
                return VerifiedFileMutationStatus.Failed;
            return TryRenameVerifiedHandleWindows(Path.GetFullPath(source), Path.GetFullPath(destination), expectedSha256,
                allowAlreadyPublishedAtDest: false, out destinationAlreadyExists, out sourceMismatch, out transientCause);
        }

        private static VerifiedFileMutationStatus TryRenameVerifiedHandleWindows(
            string fullSource,
            string fullDest,
            string expectedSha256,
            bool allowAlreadyPublishedAtDest,
            out bool destinationAlreadyExists,
            out bool sourceMismatch,
            out Exception transientCause)
        {
            destinationAlreadyExists = false; sourceMismatch = false; transientCause = null;
            SafeFileHandle handle = CreateFileW(VerifiedFileIO.ToFileAccessPath(fullSource),
                GenericRead | GenericWrite | DeleteAccess, 0, IntPtr.Zero, OpenExisting,
                FileAttributeNormal | FileFlagOpenReparsePoint | FileFlagWriteThrough, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (allowAlreadyPublishedAtDest && (err == 2 || err == 3))
                    return TryVerifyAndPersistFileHandleBound(fullDest, expectedSha256, out transientCause);
                if (IsTransientWin32FileError(err))
                {
                    transientCause = CreateWin32IoException("Exclusive rename open", fullSource, err);
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                sourceMismatch = true;
                return VerifiedFileMutationStatus.Failed;
            }

            try
            {
                using (handle)
                {
                    VerifiedFileMutationStatus infoStatus = TryReadNonReparseInfo(handle, "GetFileInformationByHandle", fullSource, out transientCause);
                    if (infoStatus != VerifiedFileMutationStatus.Succeeded)
                    {
                        if (infoStatus != VerifiedFileMutationStatus.TransientUnavailable) sourceMismatch = true;
                        return infoStatus;
                    }

                    using var sourceStream = new FileStream(handle, FileAccess.ReadWrite);
                    if (!VerifiedFileIO.DigestEquals(VerifiedFileIO.ComputeSha256(sourceStream), expectedSha256))
                    {
                        sourceMismatch = true;
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if (!FlushFileBuffers(handle))
                    {
                        int preFlushErr = Marshal.GetLastWin32Error();
                        if (IsTransientWin32FileError(preFlushErr))
                        {
                            transientCause = CreateWin32IoException("FlushFileBuffers before rename", fullSource, preFlushErr);
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    string accessDest = VerifiedFileIO.ToFileAccessPath(fullDest);
                    if (!allowAlreadyPublishedAtDest && (File.Exists(accessDest) || Directory.Exists(accessDest)))
                    {
                        destinationAlreadyExists = true;
                        return VerifiedFileMutationStatus.Failed;
                    }

                    byte[] nameBytes = System.Text.Encoding.Unicode.GetBytes(accessDest);
                    int headerSize = (IntPtr.Size * 2) + 4, totalSize = headerSize + nameBytes.Length + 2, renameErr = 0;
                    IntPtr buffer = Marshal.AllocHGlobal(totalSize);
                    bool renamed;
                    try
                    {
                        for (int i = 0; i < totalSize; i++) Marshal.WriteByte(buffer, i, 0);
                        Marshal.WriteInt32(buffer, IntPtr.Size * 2, nameBytes.Length);
                        Marshal.Copy(nameBytes, 0, IntPtr.Add(buffer, headerSize), nameBytes.Length);
                        renamed = SetFileInformationByHandlePtr(handle, FileRenameInfoClass, buffer, (uint)totalSize);
                        if (!renamed) renameErr = Marshal.GetLastWin32Error();
                    }
                    finally { Marshal.FreeHGlobal(buffer); }

                    if (!renamed)
                    {
                        if (renameErr == 183 || renameErr == 80) { destinationAlreadyExists = true; return VerifiedFileMutationStatus.Failed; }
                        if (IsTransientWin32FileError(renameErr))
                        {
                            transientCause = CreateWin32IoException("FileRenameInfo rename", fullSource, renameErr);
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    if (allowAlreadyPublishedAtDest && !FlushFileBuffers(handle))
                    {
                        int flushErr = Marshal.GetLastWin32Error();
                        if (IsTransientWin32FileError(flushErr))
                        {
                            transientCause = CreateWin32IoException("FlushFileBuffers after rename", fullDest, flushErr);
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }

                    return VerifiedFileMutationStatus.Succeeded;
                }
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch { return VerifiedFileMutationStatus.Failed; }
        }

        public static VerifiedFileMutationStatus TryQuarantineAndAtomicallyDeleteVerifiedFile(
            string path,
            string reason,
            string expectedSha256,
            bool supportsHandleBoundMutation,
            out Exception transientCause)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(expectedSha256))
                return VerifiedFileMutationStatus.Failed;
            if (!supportsHandleBoundMutation || !IsWindowsPlatform)
                return VerifiedFileMutationStatus.Failed;

            SafeFileHandle handle = CreateFileW(
                VerifiedFileIO.ToFileAccessPath(path),
                GenericRead | DeleteAccess,
                0,
                IntPtr.Zero,
                OpenExisting,
                FileAttributeNormal | FileFlagOpenReparsePoint,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err == 2 || err == 3)
                    return VerifiedFileMutationStatus.Succeeded;
                if (IsTransientWin32FileError(err))
                {
                    transientCause = CreateWin32IoException("Exclusive quarantine-delete open", path, err);
                    return VerifiedFileMutationStatus.TransientUnavailable;
                }
                return VerifiedFileMutationStatus.Failed;
            }

            try
            {
                using (handle)
                {
                    VerifiedFileMutationStatus infoStatus = TryReadNonReparseInfo(
                        handle, "GetFileInformationByHandle", path, out transientCause);
                    if (infoStatus != VerifiedFileMutationStatus.Succeeded)
                        return infoStatus;

                    using var sourceStream = new FileStream(handle, FileAccess.Read);
                    string actualSha = VerifiedFileIO.ComputeSha256(sourceStream);
                    if (!VerifiedFileIO.DigestEquals(actualSha, expectedSha256))
                        return VerifiedFileMutationStatus.Failed;

                    string safeReason = string.IsNullOrEmpty(reason) ? "unknown" : reason;
                    foreach (char invalid in Path.GetInvalidFileNameChars())
                        safeReason = safeReason.Replace(invalid, '_');
                    string quarantine = path + ".quarantine." + safeReason + "." +
                                        DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "." +
                                        Guid.NewGuid().ToString("N").Substring(0, 8);
                    sourceStream.Position = 0;
                    using (var dest = new FileStream(
                               VerifiedFileIO.ToFileAccessPath(quarantine),
                               FileMode.CreateNew,
                               FileAccess.Write,
                               FileShare.None,
                               8192,
                               FileOptions.WriteThrough))
                    {
                        sourceStream.CopyTo(dest);
                        dest.Flush(flushToDisk: true);
                    }

                    VerifiedFileMutationStatus qVerifyStatus = TryAcquireVerifiedDurableHandle(
                        quarantine, expectedSha256, out IDisposable heldQuarantineHandle, out Exception qTransient);
                    if (qVerifyStatus != VerifiedFileMutationStatus.Succeeded)
                    {
                        heldQuarantineHandle?.Dispose();
                        transientCause = qTransient;
                        return qVerifyStatus;
                    }

                    using (heldQuarantineHandle)
                    {
                        var disposition = new FILE_DISPOSITION_INFO { DeleteFile = 1 };
                        if (!SetFileInformationByHandle(
                                handle,
                                FileDispositionInfoClass,
                                ref disposition,
                                (uint)Marshal.SizeOf<FILE_DISPOSITION_INFO>()))
                        {
                            int dispErr = Marshal.GetLastWin32Error();
                            if (IsTransientWin32FileError(dispErr))
                            {
                                transientCause = CreateWin32IoException("FileDispositionInfo quarantine unlink", path, dispErr);
                                return VerifiedFileMutationStatus.TransientUnavailable;
                            }
                            return VerifiedFileMutationStatus.Failed;
                        }
                        sourceStream.Dispose();
                        handle.Dispose();
                    }

                    return VerifiedFileMutationStatus.Succeeded;
                }
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                return VerifiedFileMutationStatus.Failed;
            }
        }

        /// <summary>
        /// Retires a verified candidate artifact on POSIX (or simulated non-handle-bound policy)
        /// without path-based unlink by verifying SHA-256 + durability on a single no-follow handle
        /// and atomically replacing a single bounded retired-candidate path in the same directory.
        /// </summary>
        public static VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(
            string sourcePath,
            string expectedSha256,
            string retiredPath,
            bool supportsHandleBoundMutation,
            out Exception transientCause)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(sourcePath) ||
                string.IsNullOrEmpty(expectedSha256) ||
                string.IsNullOrEmpty(retiredPath))
                return VerifiedFileMutationStatus.Failed;

            string accessSource = VerifiedFileIO.ToFileAccessPath(sourcePath);
            if (!File.Exists(accessSource))
                return VerifiedFileMutationStatus.Succeeded;

            VerifiedFileMutationStatus verifyStatus =
                TryVerifyAndPersistFileHandleBound(sourcePath, expectedSha256, out transientCause);
            if (verifyStatus != VerifiedFileMutationStatus.Succeeded)
                return verifyStatus;

            string accessRetired = VerifiedFileIO.ToFileAccessPath(retiredPath);
            try
            {
                if (Directory.Exists(accessRetired))
                    return VerifiedFileMutationStatus.Failed;

                if (!IsWindowsPlatform)
                {
                    // On POSIX, rename(2) atomically replaces existing file or dangling symlink without following it.
                    AtomicFileOps.PosixAtomicRename(sourcePath, retiredPath);
                    DirectoryBarrierStatus dirBarrier = AtomicFileOps.PersistDirectoryIfSupported(
                        Path.GetDirectoryName(retiredPath),
                        out string dirErr,
                        out Exception dirCause);
                    if (dirBarrier == DirectoryBarrierStatus.Failed)
                    {
                        transientCause = dirCause ?? new IOException(dirErr ?? $"Directory barrier failed for '{retiredPath}'.");
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Succeeded;
                }

                // Simulated POSIX policy running on Windows test host.
                if (File.Exists(accessRetired))
                {
                    VerifiedFileIO.ReplaceFileWithWindowsRetry(sourcePath, retiredPath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    try
                    {
                        VerifiedFileIO.MoveFileWithWindowsRetry(sourcePath, retiredPath);
                    }
                    catch (IOException) when (File.Exists(accessSource))
                    {
                        VerifiedFileIO.ReplaceFileWithWindowsRetry(sourcePath, retiredPath, null, ignoreMetadataErrors: true);
                    }
                }
                return VerifiedFileMutationStatus.Succeeded;
            }
            catch (FileNotFoundException)
            {
                return VerifiedFileMutationStatus.Succeeded;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                return VerifiedFileMutationStatus.Failed;
            }
        }
    }
}
