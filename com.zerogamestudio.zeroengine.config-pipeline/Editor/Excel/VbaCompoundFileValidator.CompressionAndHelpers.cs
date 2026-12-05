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
            private static void ValidateCompressedDirectory(byte[] bytes)
            {
                if (bytes.Length < 4 || bytes[0] != 0x01)
                {
                    Fail("The VBA/dir compressed container signature is invalid.");
                }

                int position = 1;
                int chunkCount = 0;
                while (position < bytes.Length)
                {
                    if (bytes.Length - position < 2)
                    {
                        Fail("The VBA/dir compressed chunk header is truncated.");
                    }

                    int header = ReadUInt16(bytes, position);
                    int chunkLength = (header & 0x0FFF) + 3;
                    int signature = (header >> 12) & 0x07;
                    bool compressed = (header & 0x8000) != 0;
                    if (signature != 0x03)
                    {
                        Fail("The VBA/dir compressed chunk signature is invalid.");
                    }

                    int chunkEnd = checked(position + chunkLength);
                    if (chunkEnd > bytes.Length || chunkEnd <= position + 2)
                    {
                        Fail("The VBA/dir compressed chunk length is invalid.");
                    }

                    int dataPosition = position + 2;
                    if (!compressed)
                    {
                        if (header != 0x3FFF || chunkLength != 4098)
                        {
                            Fail("An uncompressed VBA/dir chunk has an invalid length.");
                        }
                    }
                    else
                    {
                        ValidateCompressedChunk(bytes, dataPosition, chunkEnd);
                    }

                    position = chunkEnd;
                    chunkCount++;
                }

                if (chunkCount == 0 || position != bytes.Length)
                {
                    Fail("The VBA/dir compressed container is incomplete.");
                }
            }

            private static void ValidateCompressedChunk(
                byte[] bytes,
                int position,
                int chunkEnd)
            {
                int decompressedLength = 0;
                while (position < chunkEnd)
                {
                    int flags = bytes[position++];
                    for (int tokenIndex = 0;
                        tokenIndex < 8 && position < chunkEnd;
                        tokenIndex++)
                    {
                        bool isCopyToken = (flags & (1 << tokenIndex)) != 0;
                        if (!isCopyToken)
                        {
                            decompressedLength++;
                            position++;
                        }
                        else
                        {
                            if (chunkEnd - position < 2 || decompressedLength == 0)
                            {
                                Fail("The VBA/dir compressed chunk contains a truncated or invalid copy token.");
                            }

                            int token = ReadUInt16(bytes, position);
                            position += 2;
                            int bitCount = CopyTokenBitCount(decompressedLength);
                            int lengthMask = 0xFFFF >> bitCount;
                            int offset = (token >> (16 - bitCount)) + 1;
                            int length = (token & lengthMask) + 3;
                            if (offset > decompressedLength ||
                                decompressedLength + length > 4096)
                            {
                                Fail("The VBA/dir compressed chunk contains an out-of-range copy token.");
                            }

                            decompressedLength += length;
                        }

                        if (decompressedLength > 4096)
                        {
                            Fail("The VBA/dir compressed chunk expands beyond 4096 bytes.");
                        }
                    }
                }

                if (position != chunkEnd)
                {
                    Fail("The VBA/dir compressed chunk was not fully consumed.");
                }
            }

            private static int CopyTokenBitCount(int decompressedLength)
            {
                int value = decompressedLength - 1;
                int bitCount = 0;
                while (value > 0)
                {
                    bitCount++;
                    value >>= 1;
                }

                if (bitCount < 4)
                {
                    return 4;
                }

                return bitCount > 12 ? 12 : bitCount;
            }

            private int ValidateDirectoryReference(uint reference, string role)
            {
                if (reference == NoStream)
                {
                    return -1;
                }

                if (reference >= directoryEntries.Length)
                {
                    Fail("A directory " + role + " reference is out of range.");
                }

                int directoryId = (int)reference;
                if (!directoryEntries[directoryId].IsActive)
                {
                    Fail("A directory " + role + " reference targets an unused entry.");
                }

                return directoryId;
            }

            private int ValidatePhysicalSector(uint sector, string role)
            {
                if (sector >= MaxRegularSector || sector >= sectorCount)
                {
                    Fail("The " + role + " is reserved or outside the physical file.");
                }

                return (int)sector;
            }

            private void ClaimRegularSector(int sectorId, string owner)
            {
                if (regularSectorOwners.TryGetValue(sectorId, out string existingOwner))
                {
                    Fail(owner + " shares a physical sector with " + existingOwner + ".");
                }

                regularSectorOwners.Add(sectorId, owner);
            }

            private void ValidateFatValue(uint value)
            {
                if (value < sectorCount || value == FreeSector ||
                    value == EndOfChain || value == FatSector || value == DifatSector)
                {
                    return;
                }

                Fail("The FAT contains an out-of-range or reserved sector value.");
            }

            private int ToBoundedCount(uint value, string role)
            {
                if (value > sectorCount || value > int.MaxValue)
                {
                    Fail("The " + role + " exceeds the physical sector count.");
                }

                return (int)value;
            }

            private int StreamSectorLength(ulong streamLength, int unitSize)
            {
                ulong maximumLength = checked((ulong)sectorCount * (ulong)sectorSize);
                if (streamLength > maximumLength)
                {
                    Fail("A directory stream size exceeds the physical file capacity.");
                }

                ulong result = streamLength == 0
                    ? 0
                    : checked((streamLength - 1) / (ulong)unitSize + 1);
                if (result > int.MaxValue)
                {
                    Fail("A directory stream chain exceeds the validation limit.");
                }

                return (int)result;
            }

            private void ReadSector(int sectorId, byte[] destination)
            {
                long offset = checked(((long)sectorId + 1L) * sectorSize);
                ReadExact(offset, destination, 0, sectorSize);
            }

            private void ReadExact(long offset, byte[] destination, int index, int count)
            {
                stream.Position = offset;
                int remaining = count;
                while (remaining > 0)
                {
                    int read = stream.Read(destination, index, remaining);
                    if (read <= 0)
                    {
                        Fail("The compound file is truncated.");
                    }

                    index += read;
                    remaining -= read;
                }
            }

            private static int CeilingDivide(int value, int divisor)
            {
                return checked((value + divisor - 1) / divisor);
            }

            private static ushort ReadUInt16(byte[] bytes, int offset)
            {
                return (ushort)(bytes[offset] | bytes[offset + 1] << 8);
            }

            private static uint ReadUInt32(byte[] bytes, int offset)
            {
                return bytes[offset] |
                    (uint)bytes[offset + 1] << 8 |
                    (uint)bytes[offset + 2] << 16 |
                    (uint)bytes[offset + 3] << 24;
            }

            private static ulong ReadUInt64(byte[] bytes, int offset)
            {
                uint low = ReadUInt32(bytes, offset);
                uint high = ReadUInt32(bytes, offset + 4);
                return low | (ulong)high << 32;
            }

            private static void Fail(string message)
            {
                throw new InvalidDataException(message);
            }

            private sealed class DirectoryEntry
            {
                public DirectoryEntry(
                    int id,
                    string name,
                    int objectType,
                    uint leftSibling,
                    uint rightSibling,
                    uint child,
                    uint startSector,
                    ulong streamSize)
                {
                    Id = id;
                    Name = name;
                    ObjectType = objectType;
                    LeftSibling = leftSibling;
                    RightSibling = rightSibling;
                    Child = child;
                    StartSector = startSector;
                    StreamSize = streamSize;
                }

                public int Id { get; }

                public string Name { get; }

                public int ObjectType { get; }

                public uint LeftSibling { get; }

                public uint RightSibling { get; }

                public uint Child { get; }

                public uint StartSector { get; }

                public ulong StreamSize { get; }

                public bool IsActive => ObjectType != 0;

                public bool IsStorage => ObjectType == 1 || ObjectType == 5;
            }
        }
    }
}
