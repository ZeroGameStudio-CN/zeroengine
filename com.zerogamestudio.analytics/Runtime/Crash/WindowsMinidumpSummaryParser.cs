using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace ZGS.Analytics
{
    /// <summary>
    /// Bounded, random-access pure-C# parser for Windows Minidump (<c>crash.dmp</c>) headers,
    /// exception records, system architecture, and faulting module metadata.
    /// Never loads the full dump into memory and never returns raw paths, absolute addresses,
    /// registers, or non-allowlisted parameters.
    /// </summary>
    internal static class WindowsMinidumpSummaryParser
    {
        private const uint MinidumpSignature = 0x504D444Du; // "MDMP" little-endian
        private const uint MinidumpVersionLow16 = 0xA793u;
        private const int HeaderSize = 32;
        private const int DirectoryEntrySize = 12;
        private const int ExceptionStreamMinSize = 168;
        private const int ModuleEntrySize = 108; // #pragma pack(4) MINIDUMP_MODULE
        private const int SystemInfoMinSize = 2;
        private const uint StreamTypeModuleList = 4u;
        private const uint StreamTypeException = 6u;
        private const uint StreamTypeSystemInfo = 7u;
        private const uint FixedFileInfoSignature = 0xFEEF04BDu;
        private const uint ExceptionAccessViolation = 0xC0000005u;
        private const uint ExceptionInPageError = 0xC0000006u;
        private const uint MaxStreams = 256u;
        private const uint MaxModules = 4096u;
        private const uint MaxModuleNameBytes = 2048u;
        private const int ModuleChunkCount = 64;
        private const long MaxMinidumpFileBytes = uint.MaxValue;

        public static bool TryParse(
            string path,
            string gameInstallDir,
            out CrashSentinelMinidumpSummary summary)
        {
            summary = CrashSentinelMinidumpSummary.CreateFailure("unavailable");
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                var fileInfo = new FileInfo(path);
                fileInfo.Refresh();
                if (!fileInfo.Exists ||
                    (fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    fileInfo.Length <= 0)
                {
                    return false;
                }

                if (fileInfo.Length > MaxMinidumpFileBytes)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt");
                    return false;
                }

                if (fileInfo.Length < HeaderSize)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("invalid_header");
                    return false;
                }

                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                long fileLength = stream.Length;
                if (fileLength > MaxMinidumpFileBytes)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt");
                    return false;
                }

                if (fileLength < HeaderSize)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("invalid_header");
                    return false;
                }

                var header = new byte[HeaderSize];
                if (!TryReadExactAt(stream, fileLength, 0L, header, HeaderSize))
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("invalid_header");
                    return false;
                }

                uint signature = ReadUInt32LE(header, 0);
                uint version = ReadUInt32LE(header, 4);
                uint numberOfStreams = ReadUInt32LE(header, 8);
                uint streamDirectoryRva = ReadUInt32LE(header, 12);
                if (signature != MinidumpSignature ||
                    (version & 0xFFFFu) != MinidumpVersionLow16 ||
                    numberOfStreams == 0 ||
                    numberOfStreams > MaxStreams ||
                    streamDirectoryRva < HeaderSize)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("invalid_header");
                    return false;
                }

                long directoryStart = streamDirectoryRva;
                long directoryBytes = (long)numberOfStreams * DirectoryEntrySize;
                if (!IsRangeWithinFile(directoryStart, directoryBytes, fileLength))
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt");
                    return false;
                }

                var directoryBuffer = new byte[(int)directoryBytes];
                if (!TryReadExactAt(stream, fileLength, directoryStart, directoryBuffer, directoryBuffer.Length))
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt");
                    return false;
                }

                bool hasExceptionStream = false;
                uint exceptionRva = 0u;
                uint exceptionSize = 0u;
                bool hasModuleStream = false;
                uint moduleRva = 0u;
                uint moduleSize = 0u;
                bool hasSystemInfoStream = false;
                uint systemInfoRva = 0u;
                uint systemInfoSize = 0u;

                for (int i = 0; i < (int)numberOfStreams; i++)
                {
                    int entryOffset = i * DirectoryEntrySize;
                    uint streamType = ReadUInt32LE(directoryBuffer, entryOffset);
                    uint dataSize = ReadUInt32LE(directoryBuffer, entryOffset + 4);
                    uint dataRva = ReadUInt32LE(directoryBuffer, entryOffset + 8);
                    if (dataSize == 0u)
                        continue;

                    if (streamType == StreamTypeException && !hasExceptionStream)
                    {
                        hasExceptionStream = true;
                        exceptionSize = dataSize;
                        exceptionRva = dataRva;
                    }
                    else if (streamType == StreamTypeModuleList && !hasModuleStream)
                    {
                        hasModuleStream = true;
                        moduleSize = dataSize;
                        moduleRva = dataRva;
                    }
                    else if (streamType == StreamTypeSystemInfo && !hasSystemInfoStream)
                    {
                        hasSystemInfoStream = true;
                        systemInfoSize = dataSize;
                        systemInfoRva = dataRva;
                    }
                }

                string architecture = "unknown";
                if (hasSystemInfoStream &&
                    systemInfoSize >= SystemInfoMinSize &&
                    IsPayloadRangeValid(systemInfoRva, systemInfoSize, fileLength, directoryStart, directoryBytes))
                {
                    var sysInfoHead = new byte[SystemInfoMinSize];
                    if (TryReadExactAt(stream, fileLength, systemInfoRva, sysInfoHead, SystemInfoMinSize))
                        architecture = MapProcessorArchitecture(ReadUInt16LE(sysInfoHead, 0));
                }

                if (!hasExceptionStream)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("no_exception_stream", architecture);
                    return false;
                }

                if (exceptionSize < ExceptionStreamMinSize ||
                    !IsPayloadRangeValid(exceptionRva, exceptionSize, fileLength, directoryStart, directoryBytes))
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt", architecture);
                    return false;
                }

                var exceptionBuffer = new byte[ExceptionStreamMinSize];
                if (!TryReadExactAt(stream, fileLength, exceptionRva, exceptionBuffer, ExceptionStreamMinSize))
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt", architecture);
                    return false;
                }

                uint rawExceptionCode = ReadUInt32LE(exceptionBuffer, 8);
                ulong exceptionAddress = ReadUInt64LE(exceptionBuffer, 24);
                uint numberParameters = ReadUInt32LE(exceptionBuffer, 32);
                ulong exceptionInfo0 = ReadUInt64LE(exceptionBuffer, 40);
                if (rawExceptionCode == 0u)
                {
                    summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt", architecture);
                    return false;
                }

                string exceptionCode = "0x" + rawExceptionCode.ToString("x8", CultureInfo.InvariantCulture);
                string crashReason = CrashSentinel.MapExceptionCodeToReason(exceptionCode);
                string accessKind = ClassifyAccessKind(rawExceptionCode, numberParameters, exceptionInfo0);

                string faultModule = "unknown";
                string faultModuleOrigin = "unknown";
                string faultModuleHash = string.Empty;
                string faultModuleVersion = string.Empty;
                string faultModuleRva = string.Empty;
                bool moduleResolved = false;

                if (exceptionAddress != 0UL &&
                    hasModuleStream &&
                    TryResolveFaultModule(
                        stream,
                        fileLength,
                        directoryStart,
                        directoryBytes,
                        moduleRva,
                        moduleSize,
                        exceptionAddress,
                        gameInstallDir,
                        out faultModule,
                        out faultModuleOrigin,
                        out faultModuleHash,
                        out faultModuleVersion,
                        out faultModuleRva))
                {
                    moduleResolved = true;
                }

                summary = new CrashSentinelMinidumpSummary(
                    parsed: true,
                    parseStatus: moduleResolved ? "ok" : "partial",
                    architecture: architecture,
                    exceptionCode: exceptionCode,
                    crashReason: crashReason,
                    accessKind: accessKind,
                    moduleName: faultModule,
                    moduleOrigin: faultModuleOrigin,
                    moduleHash: faultModuleHash,
                    moduleVersion: faultModuleVersion,
                    moduleRva: faultModuleRva);
                return true;
            }
            catch (IOException)
            {
                summary = CrashSentinelMinidumpSummary.CreateFailure("unavailable");
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                summary = CrashSentinelMinidumpSummary.CreateFailure("unavailable");
                return false;
            }
            catch
            {
                summary = CrashSentinelMinidumpSummary.CreateFailure("corrupt");
                return false;
            }
        }

        private static bool TryResolveFaultModule(
            FileStream stream,
            long fileLength,
            long directoryStart,
            long directoryBytes,
            uint moduleListRva,
            uint moduleListSize,
            ulong exceptionAddress,
            string gameInstallDir,
            out string moduleName,
            out string moduleOrigin,
            out string moduleHash,
            out string moduleVersion,
            out string moduleRvaText)
        {
            moduleName = "unknown";
            moduleOrigin = "unknown";
            moduleHash = string.Empty;
            moduleVersion = string.Empty;
            moduleRvaText = string.Empty;

            if (moduleListSize < 4u ||
                !IsPayloadRangeValid(moduleListRva, moduleListSize, fileLength, directoryStart, directoryBytes))
            {
                return false;
            }

            var countBuffer = new byte[4];
            if (!TryReadExactAt(stream, fileLength, moduleListRva, countBuffer, 4))
                return false;

            uint numberOfModules = ReadUInt32LE(countBuffer, 0);
            if (numberOfModules == 0u || numberOfModules > MaxModules)
                return false;

            long requiredBytes = 4L + (long)numberOfModules * ModuleEntrySize;
            if (moduleListSize < requiredBytes || !IsRangeWithinFile(moduleListRva, requiredBytes, fileLength))
                return false;

            int matchCount = 0;
            ulong matchedOffset = 0UL;
            uint matchedNameRva = 0u;
            uint matchedVersionSig = 0u;
            uint matchedFileVersionMs = 0u;
            uint matchedFileVersionLs = 0u;

            var chunkBuffer = new byte[ModuleChunkCount * ModuleEntrySize];
            long entriesStart = (long)moduleListRva + 4L;
            uint processed = 0u;

            while (processed < numberOfModules)
            {
                int batchCount = (int)Math.Min((uint)ModuleChunkCount, numberOfModules - processed);
                int batchBytes = batchCount * ModuleEntrySize;
                long batchOffset = entriesStart + (long)processed * ModuleEntrySize;
                if (!TryReadExactAt(stream, fileLength, batchOffset, chunkBuffer, batchBytes))
                    return false;

                for (int i = 0; i < batchCount; i++)
                {
                    int entryOffset = i * ModuleEntrySize;
                    ulong baseOfImage = ReadUInt64LE(chunkBuffer, entryOffset);
                    uint sizeOfImage = ReadUInt32LE(chunkBuffer, entryOffset + 8);
                    if (baseOfImage == 0UL || sizeOfImage == 0u || exceptionAddress < baseOfImage)
                        continue;

                    ulong delta = exceptionAddress - baseOfImage;
                    if (delta >= sizeOfImage)
                        continue;

                    matchCount++;
                    if (matchCount > 1)
                        return false; // Overlapping modules: fail closed instead of guessing.

                    matchedOffset = delta;
                    matchedNameRva = ReadUInt32LE(chunkBuffer, entryOffset + 20);
                    matchedVersionSig = ReadUInt32LE(chunkBuffer, entryOffset + 24);
                    matchedFileVersionMs = ReadUInt32LE(chunkBuffer, entryOffset + 32);
                    matchedFileVersionLs = ReadUInt32LE(chunkBuffer, entryOffset + 36);
                }

                processed += (uint)batchCount;
            }

            if (matchCount != 1)
                return false;

            if (!TryReadMinidumpString(stream, fileLength, directoryStart, directoryBytes, matchedNameRva, out string rawModulePath))
                return false;

            CrashSentinel.ResolveFaultModule(
                rawModulePath,
                gameInstallDir,
                out moduleName,
                out moduleOrigin,
                out moduleHash);
            if (string.Equals(moduleName, "unknown", StringComparison.Ordinal))
                return false;

            moduleRvaText = "0x" + matchedOffset.ToString("x", CultureInfo.InvariantCulture);
            if (matchedVersionSig == FixedFileInfoSignature &&
                (matchedFileVersionMs != 0u || matchedFileVersionLs != 0u))
            {
                moduleVersion = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.{1}.{2}.{3}",
                    matchedFileVersionMs >> 16,
                    matchedFileVersionMs & 0xFFFFu,
                    matchedFileVersionLs >> 16,
                    matchedFileVersionLs & 0xFFFFu);
            }

            return true;
        }

        private static bool TryReadMinidumpString(
            FileStream stream,
            long fileLength,
            long directoryStart,
            long directoryBytes,
            uint stringRva,
            out string value)
        {
            value = string.Empty;
            if (!IsPayloadRangeValid(stringRva, 4L, fileLength, directoryStart, directoryBytes))
                return false;

            var lenBuffer = new byte[4];
            if (!TryReadExactAt(stream, fileLength, stringRva, lenBuffer, 4))
                return false;

            uint byteLength = ReadUInt32LE(lenBuffer, 0);
            if (byteLength == 0u ||
                byteLength > MaxModuleNameBytes ||
                (byteLength & 1u) != 0u ||
                !IsPayloadRangeValid((long)stringRva + 4L, byteLength, fileLength, directoryStart, directoryBytes))
            {
                return false;
            }

            var strBuffer = new byte[(int)byteLength];
            if (!TryReadExactAt(stream, fileLength, (long)stringRva + 4L, strBuffer, strBuffer.Length))
                return false;

            string decoded = Encoding.Unicode.GetString(strBuffer);
            int nulIndex = decoded.IndexOf('\0');
            if (nulIndex >= 0)
                decoded = decoded.Substring(0, nulIndex);

            value = decoded.Trim();
            return !string.IsNullOrEmpty(value);
        }

        private static string ClassifyAccessKind(uint rawExceptionCode, uint numberParameters, ulong info0)
        {
            if (rawExceptionCode != ExceptionAccessViolation && rawExceptionCode != ExceptionInPageError)
                return string.Empty;

            if (numberParameters < 1u || numberParameters > 15u)
                return "unknown";

            return info0 switch
            {
                0UL => "read",
                1UL => "write",
                8UL => "execute",
                _ => "unknown"
            };
        }

        private static string MapProcessorArchitecture(ushort architecture) => architecture switch
        {
            0 => "x86",
            5 => "arm",
            9 => "x64",
            12 => "arm64",
            _ => "unknown"
        };

        private static bool IsRangeWithinFile(long offset, long length, long fileLength) =>
            offset >= 0L && length >= 0L && offset <= fileLength && length <= fileLength - offset;

        private static bool IsPayloadRangeValid(
            long offset,
            long length,
            long fileLength,
            long directoryStart,
            long directoryLength)
        {
            if (offset < HeaderSize || length <= 0L || !IsRangeWithinFile(offset, length, fileLength))
                return false;
            long end = offset + length;
            long directoryEnd = directoryStart + directoryLength;
            return end <= directoryStart || offset >= directoryEnd;
        }

        private static bool TryReadExactAt(FileStream stream, long fileLength, long offset, byte[] buffer, int count)
        {
            if (!IsRangeWithinFile(offset, count, fileLength))
                return false;

            stream.Seek(offset, SeekOrigin.Begin);
            int totalRead = 0;
            while (totalRead < count)
            {
                int read = stream.Read(buffer, totalRead, count - totalRead);
                if (read <= 0)
                    return false;
                totalRead += read;
            }

            return true;
        }

        private static ushort ReadUInt16LE(byte[] buffer, int offset) =>
            (ushort)(buffer[offset] | (buffer[offset + 1] << 8));

        private static uint ReadUInt32LE(byte[] buffer, int offset) =>
            (uint)(buffer[offset] |
                   (buffer[offset + 1] << 8) |
                   (buffer[offset + 2] << 16) |
                   (buffer[offset + 3] << 24));

        private static ulong ReadUInt64LE(byte[] buffer, int offset) =>
            ReadUInt32LE(buffer, offset) | ((ulong)ReadUInt32LE(buffer, offset + 4) << 32);
    }
}
