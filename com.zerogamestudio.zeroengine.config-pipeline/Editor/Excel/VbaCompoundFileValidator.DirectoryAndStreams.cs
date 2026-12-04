using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    internal static partial class VbaCompoundFileValidator
    {
        private sealed partial class Validator
        {
            private void ReadAndValidateDirectory()
            {
                int? expectedCount = majorVersion == 4
                    ? directorySectorCount
                    : (int?)null;
                List<int> chain = ReadFatChain(
                    firstDirectorySector,
                    expectedCount,
                    "directory");
                if (chain.Count == 0)
                {
                    Fail("The compound file directory is missing.");
                }

                long entryCountValue = checked(
                    (long)chain.Count * (sectorSize / DirectoryEntryLength));
                if (entryCountValue <= 0 ||
                    entryCountValue > MaximumDirectoryEntryCount)
                {
                    Fail("The compound file directory exceeds the validation limit.");
                }

                directoryEntries = new DirectoryEntry[(int)entryCountValue];
                int directoryId = 0;
                foreach (int sectorId in chain)
                {
                    ReadSector(sectorId, sectorBuffer);
                    for (int offset = 0;
                        offset < sectorSize;
                        offset += DirectoryEntryLength)
                    {
                        directoryEntries[directoryId] = ParseDirectoryEntry(
                            sectorBuffer,
                            offset,
                            directoryId);
                        directoryId++;
                    }
                }

                if (directoryEntries[0].ObjectType != 5)
                {
                    Fail("Directory entry 0 must be the root storage.");
                }

                for (int index = 1; index < directoryEntries.Length; index++)
                {
                    if (directoryEntries[index].ObjectType == 5)
                    {
                        Fail("Only directory entry 0 may be the root storage.");
                    }
                }
            }

            private DirectoryEntry ParseDirectoryEntry(
                byte[] bytes,
                int offset,
                int directoryId)
            {
                int nameLength = ReadUInt16(bytes, offset + 64);
                int objectType = bytes[offset + 66];
                if (objectType != 0 && objectType != 1 &&
                    objectType != 2 && objectType != 5)
                {
                    Fail("Directory entry " + directoryId + " has an invalid object type.");
                }

                string name = string.Empty;
                if (objectType != 0)
                {
                    if (nameLength < 2 || nameLength > 64 || (nameLength & 1) != 0)
                    {
                        Fail("Directory entry " + directoryId + " has an invalid name length.");
                    }

                    if (ReadUInt16(bytes, offset + nameLength - 2) != 0)
                    {
                        Fail("Directory entry " + directoryId + " name is not null-terminated.");
                    }

                    name = Encoding.Unicode.GetString(bytes, offset, nameLength - 2);
                    if (name.IndexOf('\0') >= 0)
                    {
                        Fail("Directory entry " + directoryId + " name contains an embedded null.");
                    }

                    int color = bytes[offset + 67];
                    if (color != 0 && color != 1)
                    {
                        Fail("Directory entry " + directoryId + " has an invalid color flag.");
                    }
                }
                else if (nameLength != 0)
                {
                    Fail("An unused directory entry has a non-zero name length.");
                }

                uint leftSibling = ReadUInt32(bytes, offset + 68);
                uint rightSibling = ReadUInt32(bytes, offset + 72);
                uint child = ReadUInt32(bytes, offset + 76);
                uint startSector = ReadUInt32(bytes, offset + 116);
                ulong streamSize = ReadUInt64(bytes, offset + 120);

                if (majorVersion == 3 && (streamSize >> 32) != 0)
                {
                    Fail("Version 3 directory stream sizes must fit in 32 bits.");
                }

                if (objectType == 2 && child != NoStream)
                {
                    Fail("A stream directory entry cannot own child entries.");
                }

                if (objectType == 1 && streamSize != 0)
                {
                    Fail("A storage directory entry must have a zero stream size.");
                }

                return new DirectoryEntry(
                    directoryId,
                    name,
                    objectType,
                    leftSibling,
                    rightSibling,
                    child,
                    startSector,
                    streamSize);
            }

            private void ReadAndValidateMiniFat()
            {
                if (miniFatSectorCount == 0)
                {
                    if (firstMiniFatSector != EndOfChain)
                    {
                        Fail("The first miniFAT sector must be end-of-chain when no miniFAT exists.");
                    }

                    miniFat = Array.Empty<uint>();
                    return;
                }

                List<int> chain = ReadFatChain(
                    firstMiniFatSector,
                    miniFatSectorCount,
                    "miniFAT");
                int entriesPerSector = sectorSize / 4;
                int entryCount = checked(chain.Count * entriesPerSector);
                miniFat = new uint[entryCount];
                int destination = 0;
                foreach (int sectorId in chain)
                {
                    ReadSector(sectorId, sectorBuffer);
                    for (int entry = 0; entry < entriesPerSector; entry++)
                    {
                        uint value = ReadUInt32(sectorBuffer, entry * 4);
                        if (value != FreeSector && value != EndOfChain &&
                            value >= entryCount)
                        {
                            Fail("The miniFAT contains an out-of-range or reserved sector value.");
                        }

                        miniFat[destination++] = value;
                    }
                }
            }

            private void ValidateDirectoryHierarchy()
            {
                parentIds = new int[directoryEntries.Length];
                for (int index = 0; index < parentIds.Length; index++)
                {
                    parentIds[index] = -2;
                }

                parentIds[0] = -1;
                DirectoryEntry root = directoryEntries[0];
                if (root.LeftSibling != NoStream || root.RightSibling != NoStream)
                {
                    Fail("The root directory entry cannot have siblings.");
                }

                for (int index = 0; index < directoryEntries.Length; index++)
                {
                    DirectoryEntry entry = directoryEntries[index];
                    if (!entry.IsActive)
                    {
                        continue;
                    }

                    ValidateDirectoryReference(entry.LeftSibling, "left sibling");
                    ValidateDirectoryReference(entry.RightSibling, "right sibling");
                    if (entry.ObjectType == 1 || entry.ObjectType == 5)
                    {
                        ValidateDirectoryReference(entry.Child, "child");
                    }
                }

                for (int parentId = 0;
                    parentId < directoryEntries.Length;
                    parentId++)
                {
                    DirectoryEntry parent = directoryEntries[parentId];
                    if (!parent.IsStorage || parent.Child == NoStream)
                    {
                        continue;
                    }

                    var stack = new Stack<int>();
                    AssignDirectoryOwner(parent.Child, parentId, stack);
                    while (stack.Count > 0)
                    {
                        int childId = stack.Pop();
                        DirectoryEntry child = directoryEntries[childId];
                        AssignDirectoryOwner(child.LeftSibling, parentId, stack);
                        AssignDirectoryOwner(child.RightSibling, parentId, stack);
                    }
                }

                for (int index = 1; index < directoryEntries.Length; index++)
                {
                    if (directoryEntries[index].IsActive && parentIds[index] == -2)
                    {
                        Fail("Directory entry " + index + " is not owned by a storage.");
                    }
                }
            }

            private void AssignDirectoryOwner(
                uint reference,
                int parentId,
                Stack<int> stack)
            {
                if (reference == NoStream)
                {
                    return;
                }

                int childId = ValidateDirectoryReference(reference, "sibling tree");
                if (childId == 0)
                {
                    Fail("The root directory entry cannot appear in a sibling tree.");
                }

                if (parentIds[childId] != -2)
                {
                    Fail("A directory sibling tree contains a cycle or duplicate ownership.");
                }

                parentIds[childId] = parentId;
                stack.Push(childId);
            }

            private int FindRequiredChild(int parentId, string name, int objectType)
            {
                int found = -1;
                for (int index = 1; index < directoryEntries.Length; index++)
                {
                    DirectoryEntry entry = directoryEntries[index];
                    if (!entry.IsActive || parentIds[index] != parentId ||
                        !string.Equals(entry.Name, name,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (found >= 0)
                    {
                        Fail("The required " + name + " entry is duplicated.");
                    }

                    if (entry.ObjectType != objectType)
                    {
                        Fail("The required " + name + " entry has the wrong object type.");
                    }

                    found = index;
                }

                if (found < 0)
                {
                    Fail("The required " + name + " entry is missing from its storage.");
                }

                return found;
            }

            private void ValidateAllStreamChains(
                int dirId,
                out List<int> dirRegularChain,
                out List<int> dirMiniChain)
            {
                DirectoryEntry root = directoryEntries[0];
                if (root.StreamSize % MiniSectorSize != 0)
                {
                    Fail("The root mini stream size must be mini-sector aligned.");
                }

                int rootSectorLength = StreamSectorLength(root.StreamSize, sectorSize);
                rootMiniStreamChain = ReadFatChain(
                    root.StartSector,
                    rootSectorLength,
                    "root mini stream");
                rootMiniSectorCount = StreamSectorLength(
                    root.StreamSize,
                    MiniSectorSize);
                if (rootMiniSectorCount > miniFat.Length)
                {
                    Fail("The miniFAT does not cover the root mini stream.");
                }

                for (int index = rootMiniSectorCount; index < miniFat.Length; index++)
                {
                    // Office VBA payloads can zero-fill unused miniFAT capacity.
                    if (miniFat[index] != FreeSector && miniFat[index] != 0U)
                    {
                        Fail("miniFAT entries outside the root mini stream must be free.");
                    }
                }

                dirRegularChain = null;
                dirMiniChain = null;
                for (int index = 1; index < directoryEntries.Length; index++)
                {
                    DirectoryEntry entry = directoryEntries[index];
                    if (entry.ObjectType != 2)
                    {
                        continue;
                    }

                    if (entry.StreamSize == 0)
                    {
                        if (entry.StartSector != EndOfChain)
                        {
                            Fail("A zero-length stream must start at end-of-chain.");
                        }

                        if (index == dirId)
                        {
                            dirMiniChain = new List<int>();
                        }

                        continue;
                    }

                    if (entry.StreamSize < MiniStreamCutoff)
                    {
                        List<int> chain = ReadMiniFatChain(
                            entry.StartSector,
                            StreamSectorLength(entry.StreamSize, MiniSectorSize),
                            "mini stream " + entry.Name);
                        if (index == dirId)
                        {
                            dirMiniChain = chain;
                        }
                    }
                    else
                    {
                        List<int> chain = ReadFatChain(
                            entry.StartSector,
                            StreamSectorLength(entry.StreamSize, sectorSize),
                            "stream " + entry.Name);
                        if (index == dirId)
                        {
                            dirRegularChain = chain;
                        }
                    }
                }

                if (dirRegularChain == null && dirMiniChain == null)
                {
                    Fail("The VBA/dir stream chain was not validated.");
                }
            }

            private List<int> ReadFatChain(
                uint startSector,
                int? expectedSectorCount,
                string owner)
            {
                int expected = expectedSectorCount ?? -1;
                if (expected == 0)
                {
                    if (startSector != EndOfChain)
                    {
                        Fail(owner + " has a start sector despite having zero length.");
                    }

                    return new List<int>();
                }

                var chain = expected > 0
                    ? new List<int>(expected)
                    : new List<int>();
                var visited = new HashSet<int>();
                uint current = startSector;
                while (current != EndOfChain)
                {
                    if (chain.Count >= sectorCount)
                    {
                        Fail(owner + " chain exceeds the physical sector count.");
                    }

                    int sectorId = ValidatePhysicalSector(current, owner + " chain");
                    if (!visited.Add(sectorId))
                    {
                        Fail(owner + " chain contains a cycle.");
                    }

                    ClaimRegularSector(sectorId, owner);
                    chain.Add(sectorId);
                    current = fat[sectorId];
                    if (current != EndOfChain && current >= MaxRegularSector)
                    {
                        Fail(owner + " chain contains a free or reserved marker.");
                    }
                }

                if (expected >= 0 && chain.Count != expected)
                {
                    Fail(owner + " chain length does not match its declared size.");
                }

                return chain;
            }

            private List<int> ReadMiniFatChain(
                uint startSector,
                int expectedSectorCount,
                string owner)
            {
                if (expectedSectorCount <= 0)
                {
                    Fail(owner + " has an invalid expected chain length.");
                }

                if (expectedSectorCount > miniFat.Length ||
                    expectedSectorCount > rootMiniSectorCount)
                {
                    Fail(owner + " chain length exceeds the available mini stream.");
                }

                var chain = new List<int>(expectedSectorCount);
                var visited = new HashSet<int>();
                uint current = startSector;
                while (current != EndOfChain)
                {
                    if (chain.Count >= miniFat.Length)
                    {
                        Fail(owner + " chain exceeds the miniFAT.");
                    }

                    if (current >= miniFat.Length || current >= rootMiniSectorCount)
                    {
                        Fail(owner + " chain references a mini sector outside the root mini stream.");
                    }

                    int miniSectorId = (int)current;
                    if (!visited.Add(miniSectorId))
                    {
                        Fail(owner + " chain contains a cycle.");
                    }

                    if (miniSectorOwners.TryGetValue(miniSectorId, out string existingOwner))
                    {
                        Fail(owner + " shares a mini sector with " + existingOwner + ".");
                    }

                    miniSectorOwners.Add(miniSectorId, owner);
                    chain.Add(miniSectorId);
                    current = miniFat[miniSectorId];
                    if (current != EndOfChain && current != FreeSector &&
                        current >= miniFat.Length)
                    {
                        Fail(owner + " chain contains a reserved or out-of-range marker.");
                    }

                    if (current == FreeSector)
                    {
                        Fail(owner + " chain terminates in a free mini sector.");
                    }
                }

                if (chain.Count != expectedSectorCount)
                {
                    Fail(owner + " chain length does not match its declared size.");
                }

                return chain;
            }

            private void ValidateAllocationOwnership()
            {
                for (int sectorId = 0; sectorId < sectorCount; sectorId++)
                {
                    if (fat[sectorId] != FreeSector &&
                        !regularSectorOwners.ContainsKey(sectorId))
                    {
                        // Office can retain an empty terminal sector after a stream shrinks.
                        if (fat[sectorId] == EndOfChain && IsZeroFilledSector(sectorId))
                        {
                            continue;
                        }

                        Fail("The FAT contains an allocated sector that is not owned by a stream or system chain.");
                    }
                }

                for (int miniSectorId = 0;
                    miniSectorId < rootMiniSectorCount;
                    miniSectorId++)
                {
                    if (miniFat[miniSectorId] != FreeSector &&
                        !miniSectorOwners.ContainsKey(miniSectorId))
                    {
                        Fail("The miniFAT contains an allocated mini sector that is not owned by a stream.");
                    }
                }
            }

            private bool IsZeroFilledSector(int sectorId)
            {
                ReadSector(sectorId, sectorBuffer);
                for (int index = 0; index < sectorBuffer.Length; index++)
                {
                    if (sectorBuffer[index] != 0)
                    {
                        return false;
                    }
                }

                return true;
            }

            private byte[] ReadDirectoryStream(
                DirectoryEntry entry,
                List<int> regularChain,
                List<int> miniChain)
            {
                if (entry.StreamSize > MaximumCompressedDirectoryBytes)
                {
                    Fail("The VBA/dir stream exceeds the validation limit.");
                }

                int length = checked((int)entry.StreamSize);
                byte[] result = new byte[length];
                int written = 0;
                if (entry.StreamSize < MiniStreamCutoff)
                {
                    foreach (int miniSectorId in miniChain)
                    {
                        int logicalOffset = checked(miniSectorId * MiniSectorSize);
                        int rootSectorIndex = logicalOffset / sectorSize;
                        int rootSectorOffset = logicalOffset % sectorSize;
                        if (rootSectorIndex < 0 ||
                            rootSectorIndex >= rootMiniStreamChain.Count ||
                            rootSectorOffset + MiniSectorSize > sectorSize)
                        {
                            Fail("The VBA/dir mini sector lies outside the root mini stream chain.");
                        }

                        ReadSector(rootMiniStreamChain[rootSectorIndex], sectorBuffer);
                        int copyLength = Math.Min(MiniSectorSize, result.Length - written);
                        Buffer.BlockCopy(
                            sectorBuffer,
                            rootSectorOffset,
                            result,
                            written,
                            copyLength);
                        written += copyLength;
                    }
                }
                else
                {
                    foreach (int sectorId in regularChain)
                    {
                        ReadSector(sectorId, sectorBuffer);
                        int copyLength = Math.Min(sectorSize, result.Length - written);
                        Buffer.BlockCopy(sectorBuffer, 0, result, written, copyLength);
                        written += copyLength;
                    }
                }

                if (written != result.Length)
                {
                    Fail("The VBA/dir stream is truncated.");
                }

                return result;
            }
        }
    }
}
