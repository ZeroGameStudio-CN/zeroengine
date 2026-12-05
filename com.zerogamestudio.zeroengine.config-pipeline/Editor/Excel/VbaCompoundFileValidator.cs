using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    /// <summary>
    /// Performs structural validation of the OLE Compound File Binary payload
    /// carried by an XLSM VBA project part. This validator never interprets or
    /// executes VBA source or p-code.
    /// </summary>
    internal static partial class VbaCompoundFileValidator
    {
        private const string ErrorCode = "XLSX_VBA_PACKAGE_INVALID";
        private const long MaximumCompoundFileBytes =
            XlsxWorkbookLimits.DefaultExpandedBytes;

        public static void Validate(Stream stream, string workbookName)
        {
            long originalPosition = 0;
            bool restorePosition = false;
            MemoryStream snapshot = null;
            Exception failure = null;

            try
            {
                if (stream == null)
                {
                    throw new InvalidDataException("The VBA project stream is missing.");
                }

                if (!stream.CanRead)
                {
                    throw new InvalidDataException(
                        "The VBA project stream must be readable.");
                }

                Stream validationStream = stream;
                if (stream.CanSeek)
                {
                    originalPosition = stream.Position;
                    restorePosition = true;
                    if (stream.Length > MaximumCompoundFileBytes)
                    {
                        throw new InvalidDataException(
                            "The VBA project stream exceeds the expanded-size limit.");
                    }
                }
                else
                {
                    snapshot = Snapshot(stream);
                    validationStream = snapshot;
                }

                new Validator(validationStream).Validate();
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (restorePosition)
            {
                try
                {
                    stream.Position = originalPosition;
                }
                catch (Exception exception)
                {
                    if (failure == null)
                    {
                        failure = exception;
                    }
                }
            }

            if (snapshot != null)
            {
                try
                {
                    snapshot.Dispose();
                }
                catch (Exception exception)
                {
                    if (failure == null)
                    {
                        failure = exception;
                    }
                }
            }

            if (failure != null)
            {
                throw new XlsxConfigException(
                    ErrorCode,
                    "The VBA project compound file is invalid: " + failure.Message,
                    workbookName,
                    null,
                    null,
                    null);
            }
        }

        private static MemoryStream Snapshot(Stream source)
        {
            var snapshot = new MemoryStream();
            byte[] buffer = new byte[81920];
            long total = 0;
            try
            {
                while (true)
                {
                    int read = source.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }

                    total = checked(total + read);
                    if (total > MaximumCompoundFileBytes)
                    {
                        throw new InvalidDataException(
                            "The VBA project stream exceeds the expanded-size limit.");
                    }

                    snapshot.Write(buffer, 0, read);
                }

                snapshot.Position = 0;
                return snapshot;
            }
            catch
            {
                snapshot.Dispose();
                throw;
            }
        }

        private sealed partial class Validator
        {
            private const uint FreeSector = 0xFFFFFFFFU;
            private const uint EndOfChain = 0xFFFFFFFEU;
            private const uint FatSector = 0xFFFFFFFDU;
            private const uint DifatSector = 0xFFFFFFFCU;
            private const uint MaxRegularSector = 0xFFFFFFFAU;
            private const uint NoStream = 0xFFFFFFFFU;

            private const int HeaderLength = 512;
            private const int HeaderDifatEntries = 109;
            private const int DirectoryEntryLength = 128;
            private const int MiniSectorSize = 64;
            private const int MiniStreamCutoff = 4096;
            private const int MaximumSectorCount = 4 * 1024 * 1024;
            private const int MaximumDirectoryEntryCount = 1024 * 1024;
            private const int MaximumCompressedDirectoryBytes = 64 * 1024 * 1024;

            private static readonly byte[] Signature =
            {
                0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1
            };

            private readonly Stream stream;
            private readonly HashSet<int> fatSectorIds = new HashSet<int>();
            private readonly HashSet<int> difatSectorIds = new HashSet<int>();
            private readonly Dictionary<int, string> regularSectorOwners =
                new Dictionary<int, string>();
            private readonly Dictionary<int, string> miniSectorOwners =
                new Dictionary<int, string>();

            private byte[] sectorBuffer;
            private uint[] fat;
            private uint[] miniFat;
            private DirectoryEntry[] directoryEntries;
            private int[] parentIds;
            private List<int> rootMiniStreamChain;
            private int rootMiniSectorCount;
            private int sectorSize;
            private int sectorCount;
            private int majorVersion;
            private int fatSectorCount;
            private int directorySectorCount;
            private int miniFatSectorCount;
            private int difatSectorCount;
            private uint firstDirectorySector;
            private uint firstMiniFatSector;
            private uint firstDifatSector;
            private readonly uint[] headerDifat = new uint[HeaderDifatEntries];

            public Validator(Stream stream)
            {
                this.stream = stream;
            }

            public void Validate()
            {
                ReadAndValidateHeader();
                List<int> fatSectors = ReadDifat();
                ReadAndValidateFat(fatSectors);
                ReadAndValidateDirectory();
                ReadAndValidateMiniFat();
                ValidateDirectoryHierarchy();

                int rootId = 0;
                int projectId = FindRequiredChild(rootId, "PROJECT", 2);
                int vbaStorageId = FindRequiredChild(rootId, "VBA", 1);
                int dirId = FindRequiredChild(vbaStorageId, "dir", 2);
                int vbaProjectId = FindRequiredChild(vbaStorageId, "_VBA_PROJECT", 2);

                ValidateAllStreamChains(dirId, out List<int> dirRegularChain,
                    out List<int> dirMiniChain);
                ValidateAllocationOwnership();

                DirectoryEntry project = directoryEntries[projectId];
                DirectoryEntry directory = directoryEntries[dirId];
                DirectoryEntry vbaProject = directoryEntries[vbaProjectId];
                if (project.StreamSize == 0)
                {
                    Fail("The root PROJECT stream is empty.");
                }

                if (directory.StreamSize == 0)
                {
                    Fail("The VBA/dir stream is empty.");
                }

                if (vbaProject.StreamSize < 7)
                {
                    Fail("The VBA/_VBA_PROJECT stream is shorter than seven bytes.");
                }

                byte[] compressedDirectory = ReadDirectoryStream(
                    directory,
                    dirRegularChain,
                    dirMiniChain);
                ValidateCompressedDirectory(compressedDirectory);
            }

            private void ReadAndValidateHeader()
            {
                if (stream.Length < HeaderLength)
                {
                    Fail("The compound file header is truncated.");
                }

                byte[] header = new byte[HeaderLength];
                ReadExact(0, header, 0, header.Length);
                for (int index = 0; index < Signature.Length; index++)
                {
                    if (header[index] != Signature[index])
                    {
                        Fail("The compound file signature is invalid.");
                    }
                }

                for (int index = 8; index < 24; index++)
                {
                    if (header[index] != 0)
                    {
                        Fail("The compound file header CLSID must be zero.");
                    }
                }

                if (ReadUInt16(header, 24) != 0x003E)
                {
                    Fail("The compound file minor version is invalid.");
                }

                majorVersion = ReadUInt16(header, 26);
                if (majorVersion != 3 && majorVersion != 4)
                {
                    Fail("Only compound file major versions 3 and 4 are supported.");
                }

                if (ReadUInt16(header, 28) != 0xFFFE)
                {
                    Fail("The compound file byte order is invalid.");
                }

                int sectorShift = ReadUInt16(header, 30);
                int expectedSectorShift = majorVersion == 3 ? 9 : 12;
                if (sectorShift != expectedSectorShift)
                {
                    Fail("The compound file sector shift does not match its version.");
                }

                if (ReadUInt16(header, 32) != 6)
                {
                    Fail("The compound file mini-sector shift is invalid.");
                }

                for (int index = 34; index < 40; index++)
                {
                    if (header[index] != 0)
                    {
                        Fail("The compound file reserved header bytes must be zero.");
                    }
                }

                sectorSize = 1 << sectorShift;
                if (stream.Length < sectorSize * 2L || stream.Length % sectorSize != 0)
                {
                    Fail("The compound file length is truncated or not sector-aligned.");
                }

                long sectorCountValue = checked(stream.Length / sectorSize - 1L);
                if (sectorCountValue <= 0 || sectorCountValue > MaximumSectorCount)
                {
                    Fail("The compound file sector count exceeds the validation limit.");
                }

                sectorCount = checked((int)sectorCountValue);
                sectorBuffer = new byte[sectorSize];

                if (majorVersion == 4)
                {
                    byte[] padding = new byte[sectorSize - HeaderLength];
                    ReadExact(HeaderLength, padding, 0, padding.Length);
                    for (int index = 0; index < padding.Length; index++)
                    {
                        if (padding[index] != 0)
                        {
                            Fail("The version 4 header padding must be zero.");
                        }
                    }
                }

                directorySectorCount = ToBoundedCount(
                    ReadUInt32(header, 40),
                    "directory sector count");
                fatSectorCount = ToBoundedCount(
                    ReadUInt32(header, 44),
                    "FAT sector count");
                firstDirectorySector = ReadUInt32(header, 48);
                if (ReadUInt32(header, 56) != MiniStreamCutoff)
                {
                    Fail("The compound file mini-stream cutoff is invalid.");
                }

                firstMiniFatSector = ReadUInt32(header, 60);
                miniFatSectorCount = ToBoundedCount(
                    ReadUInt32(header, 64),
                    "miniFAT sector count");
                firstDifatSector = ReadUInt32(header, 68);
                difatSectorCount = ToBoundedCount(
                    ReadUInt32(header, 72),
                    "DIFAT sector count");

                if (majorVersion == 3 && directorySectorCount != 0)
                {
                    Fail("Version 3 compound files must report zero directory sectors.");
                }

                if (majorVersion == 4 && directorySectorCount == 0)
                {
                    Fail("Version 4 compound files must report their directory sectors.");
                }

                if (fatSectorCount == 0)
                {
                    Fail("The compound file does not contain a FAT.");
                }

                for (int index = 0; index < HeaderDifatEntries; index++)
                {
                    headerDifat[index] = ReadUInt32(header, 76 + index * 4);
                }
            }

            private List<int> ReadDifat()
            {
                int entriesPerSector = sectorSize / 4;
                int expectedDifatCount = fatSectorCount <= HeaderDifatEntries
                    ? 0
                    : CeilingDivide(fatSectorCount - HeaderDifatEntries,
                        entriesPerSector - 1);
                if (difatSectorCount != expectedDifatCount)
                {
                    Fail("The DIFAT sector count does not match the FAT count.");
                }

                if (expectedDifatCount == 0)
                {
                    if (firstDifatSector != EndOfChain)
                    {
                        Fail("The first DIFAT sector must be end-of-chain when no DIFAT exists.");
                    }
                }
                else
                {
                    ValidatePhysicalSector(firstDifatSector, "first DIFAT sector");
                }

                var fatSectors = new List<int>(fatSectorCount);
                for (int index = 0; index < HeaderDifatEntries; index++)
                {
                    AddFatSectorReference(headerDifat[index], fatSectors,
                        "header DIFAT");
                }

                uint currentDifat = firstDifatSector;
                for (int difatIndex = 0; difatIndex < expectedDifatCount; difatIndex++)
                {
                    int sectorId = ValidatePhysicalSector(currentDifat, "DIFAT sector");
                    if (!difatSectorIds.Add(sectorId))
                    {
                        Fail("The DIFAT chain contains a duplicate or cycle.");
                    }

                    if (fatSectorIds.Contains(sectorId))
                    {
                        Fail("A sector is shared by the DIFAT and FAT.");
                    }

                    ReadSector(sectorId, sectorBuffer);
                    for (int entry = 0; entry < entriesPerSector - 1; entry++)
                    {
                        AddFatSectorReference(
                            ReadUInt32(sectorBuffer, entry * 4),
                            fatSectors,
                            "DIFAT sector");
                    }

                    uint nextDifat = ReadUInt32(
                        sectorBuffer,
                        (entriesPerSector - 1) * 4);
                    bool isLast = difatIndex == expectedDifatCount - 1;
                    if (isLast)
                    {
                        if (nextDifat != EndOfChain)
                        {
                            Fail("The DIFAT chain does not terminate at its declared count.");
                        }
                    }
                    else
                    {
                        ValidatePhysicalSector(nextDifat, "next DIFAT sector");
                    }

                    currentDifat = nextDifat;
                }

                if (fatSectors.Count != fatSectorCount)
                {
                    Fail("The DIFAT does not contain the declared number of FAT sectors.");
                }

                long fatEntryCapacity = checked((long)fatSectorCount * entriesPerSector);
                if (fatEntryCapacity < sectorCount)
                {
                    Fail("The FAT does not cover every physical sector.");
                }

                return fatSectors;
            }

            private void AddFatSectorReference(
                uint value,
                List<int> fatSectors,
                string source)
            {
                if (fatSectors.Count >= fatSectorCount)
                {
                    if (value != FreeSector)
                    {
                        Fail(source + " contains entries after the declared FAT count.");
                    }

                    return;
                }

                if (value == FreeSector)
                {
                    Fail(source + " ends before the declared FAT count.");
                }

                int sectorId = ValidatePhysicalSector(value, source + " FAT reference");
                if (!fatSectorIds.Add(sectorId))
                {
                    Fail("The DIFAT contains a duplicate FAT sector.");
                }

                if (difatSectorIds.Contains(sectorId))
                {
                    Fail("A sector is shared by the DIFAT and FAT.");
                }

                fatSectors.Add(sectorId);
            }

            private void ReadAndValidateFat(List<int> fatSectors)
            {
                fat = new uint[sectorCount];
                int entriesPerSector = sectorSize / 4;
                long logicalEntry = 0;
                foreach (int fatSectorId in fatSectors)
                {
                    ReadSector(fatSectorId, sectorBuffer);
                    for (int entry = 0; entry < entriesPerSector; entry++)
                    {
                        uint value = ReadUInt32(sectorBuffer, entry * 4);
                        if (logicalEntry < sectorCount)
                        {
                            ValidateFatValue(value);
                            fat[(int)logicalEntry] = value;
                        }
                        // Office VBA payloads can zero-fill unused FAT capacity.
                        else if (value != FreeSector && value != 0U)
                        {
                            Fail("FAT entries beyond the physical file must be free.");
                        }

                        logicalEntry++;
                    }
                }

                for (int sectorId = 0; sectorId < sectorCount; sectorId++)
                {
                    uint marker = fat[sectorId];
                    bool isFat = fatSectorIds.Contains(sectorId);
                    bool isDifat = difatSectorIds.Contains(sectorId);
                    if (isFat != (marker == FatSector))
                    {
                        Fail("The FAT sector markers do not match the DIFAT.");
                    }

                    if (isDifat != (marker == DifatSector))
                    {
                        Fail("The DIFAT sector markers do not match the FAT.");
                    }

                    if (isFat || isDifat)
                    {
                        regularSectorOwners.Add(
                            sectorId,
                            isFat ? "FAT" : "DIFAT");
                    }
                }
            }
        }
    }
}
