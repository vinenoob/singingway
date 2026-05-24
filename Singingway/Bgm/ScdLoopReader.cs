using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Singingway.Bgm;

/// <summary>
/// Reads loop points from an FFXIV .scd (Sound Container) music file and converts them to time.
///
/// IMPORTANT: in an OGG entry the header's "loop start/end" are BYTE offsets into the OGG audio
/// stream, not samples (loop end == the data size). Bytes don't map linearly to time in a VBR
/// OGG, so we resolve them via the stream's OGG page granule positions (cumulative decoded
/// samples): the granule of the page before the loop-start byte is the loop-start sample, and
/// the last page's granule is the total sample count (loop end). sample / frequency = seconds.
///
/// Layout per SaintCoinach (ufx/SaintCoinach, SaintCoinach/Sound/Scd*.cs):
///   file: magic "SEDBSSCF"; file-header size @0x0E -> SCD header (entryCount @+0x04,
///         entryTableOffset @+0x0C); entry table = entryCount Int32 header offsets.
///   entry header (32B): DataSize@0x00, ChannelCount@0x04, Frequency@0x08, Codec@0x0C,
///         LoopStart(byte)@0x10, LoopEnd(byte)@0x14, AuxChunkCount@0x1C.
///   OGG sub-header @ entryData: CryptType(i16)@0x00, SeekTableSize@0x10, VorbisHeaderSize@0x14,
///         then seek table, vorbis header, then the OGG audio pages.
/// </summary>
public static class ScdLoopReader
{
    private const int CodecOgg = 0x06;
    private const short CryptFullXorTable = 0x2003; // whole stream XOR'd; other types leave audio clear

    public readonly record struct ScdEntryInfo(
        int Index, int DataSize, int ChannelCount, int Frequency, int Codec,
        int LoopStartByte, int LoopEndByte, int AuxChunkCount);

    /// <summary>
    /// Resolves the loop window (ms) of the OGG entry with the LONGEST loop. Returns false if the
    /// data isn't a valid .scd, has no OGG loop, or the granule scan fails.
    /// </summary>
    public static bool TryReadLoop(ReadOnlySpan<byte> scd, out int introMs, out int loopMs)
    {
        introMs = 0;
        loopMs = 0;
        var bestLoop = 0;

        try
        {
            if (!TryReadFileHeader(scd, out var le, out var entryCount, out var entryTableOffset))
                return false;

            for (var i = 0; i < entryCount; i++)
            {
                var entryOffset = Rd32(scd, entryTableOffset + 4 * i, le);
                if (entryOffset <= 0 || entryOffset + 0x20 > scd.Length) continue;

                // TryResolveOggLoop already returns the loop LENGTH (not the end).
                if (!TryResolveOggLoop(scd, entryOffset, le, out var iMs, out var lMs)) continue;

                if (lMs > bestLoop)
                {
                    bestLoop = lMs;
                    introMs = iMs;
                    loopMs = lMs;
                }
            }
        }
        catch
        {
            // malformed / truncated — caller falls back to a heuristic
        }

        return bestLoop > 0;
    }

    /// <summary>Parses every entry's raw header fields (for diagnostics). Empty for non-.scd data.</summary>
    public static IReadOnlyList<ScdEntryInfo> ReadEntries(ReadOnlySpan<byte> scd)
    {
        var entries = new List<ScdEntryInfo>();
        try
        {
            if (!TryReadFileHeader(scd, out var le, out var entryCount, out var entryTableOffset))
                return entries;

            for (var i = 0; i < entryCount; i++)
            {
                var o = Rd32(scd, entryTableOffset + 4 * i, le);
                if (o <= 0 || o + 0x20 > scd.Length) continue;

                entries.Add(new ScdEntryInfo(
                    Index: i,
                    DataSize: Rd32(scd, o + 0x00, le),
                    ChannelCount: Rd32(scd, o + 0x04, le),
                    Frequency: Rd32(scd, o + 0x08, le),
                    Codec: Rd32(scd, o + 0x0C, le),
                    LoopStartByte: Rd32(scd, o + 0x10, le),
                    LoopEndByte: Rd32(scd, o + 0x14, le),
                    AuxChunkCount: Rd16(scd, o + 0x1C, le)));
            }
        }
        catch
        {
            // return whatever parsed cleanly
        }

        return entries;
    }

    private static bool TryReadFileHeader(ReadOnlySpan<byte> scd, out bool le, out int entryCount, out int entryTableOffset)
    {
        le = true;
        entryCount = 0;
        entryTableOffset = 0;

        if (scd.Length < 0x20 || !scd[..8].SequenceEqual("SEDBSSCF"u8))
            return false;

        // Version (int @ 0x08) is 2 or 3; use it to pick endianness (FFXIV PC is little-endian).
        if (BinaryPrimitives.ReadInt32LittleEndian(scd.Slice(0x08, 4)) is 2 or 3) le = true;
        else if (BinaryPrimitives.ReadInt32BigEndian(scd.Slice(0x08, 4)) is 2 or 3) le = false;
        else return false;

        var headerOffset = Rd16(scd, 0x0E, le);          // file-header size -> SCD header start
        entryCount = Rd16(scd, headerOffset + 0x04, le);
        entryTableOffset = Rd32(scd, headerOffset + 0x0C, le);
        return entryCount > 0 && entryTableOffset > 0;
    }

    // Resolves one OGG entry's loop window (ms) by mapping its byte loop points to sample times.
    private static bool TryResolveOggLoop(ReadOnlySpan<byte> scd, int entryOffset, bool le, out int introMs, out int loopMs)
    {
        introMs = 0;
        loopMs = 0;

        var dataSize = Rd32(scd, entryOffset + 0x00, le);
        var frequency = Rd32(scd, entryOffset + 0x08, le);
        var codec = Rd32(scd, entryOffset + 0x0C, le);
        var loopStartByte = Rd32(scd, entryOffset + 0x10, le);
        var loopEndByte = Rd32(scd, entryOffset + 0x14, le);
        var auxChunkCount = Rd16(scd, entryOffset + 0x1C, le);

        if (codec != CodecOgg || dataSize <= 0 || frequency <= 0) return false;
        if (loopStartByte < 0 || loopEndByte <= loopStartByte) return false;

        // Walk past the entry header (32B) and any aux chunks to the OGG sub-header.
        var dataOffset = entryOffset + 0x20;
        for (var k = 0; k < auxChunkCount; k++)
            dataOffset += Rd32(scd, dataOffset + 4, le);

        var cryptType = Rd16(scd, dataOffset + 0x00, le);
        var seekTableSize = Rd32(scd, dataOffset + 0x10, le);
        var vorbisHeaderSize = Rd32(scd, dataOffset + 0x14, le);
        var soundDataOffset = dataOffset + 0x20 + seekTableSize + vorbisHeaderSize;
        if (soundDataOffset < 0 || (long)soundDataOffset + dataSize > scd.Length) return false;

        // For the table-XOR crypt the audio pages are scrambled; otherwise they're in the clear.
        var fullXor = cryptType == CryptFullXorTable;
        var staticXor = (byte)(dataSize & 0x7F);
        var xorBase = (dataSize & 0x3F) + vorbisHeaderSize;

        // Loop end = total decoded samples = the last page's granule.
        var loopEndSample = FindPageGranuleAtOrBefore(scd, soundDataOffset, dataSize - 1, fullXor, staticXor, xorBase);
        if (loopEndSample <= 0) return false;

        // Loop start sample = granule of the page just before the loop-start byte (samples before it).
        var loopStartSample = loopStartByte <= 0
            ? 0
            : FindPageGranuleAtOrBefore(scd, soundDataOffset, loopStartByte - 1, fullXor, staticXor, xorBase);
        if (loopStartSample < 0) loopStartSample = 0;

        introMs = (int)(loopStartSample * 1000 / frequency);
        var endMs = (int)(loopEndSample * 1000 / frequency);
        loopMs = endMs - introMs;
        return loopMs > 0;
    }

    // Scans backward from `fromByte` (an index into the sound data) for an OGG page header and
    // returns its granule position (cumulative decoded samples), or -1 if none is found.
    private static long FindPageGranuleAtOrBefore(
        ReadOnlySpan<byte> scd, int soundDataOffset, int fromByte, bool fullXor, byte staticXor, int xorBase)
    {
        for (var j = fromByte - 13; j >= 0; j--) // need 14 bytes (magic+version..granule) from j
        {
            if (Sb(scd, soundDataOffset, j, fullXor, staticXor, xorBase) != (byte)'O') continue;
            if (Sb(scd, soundDataOffset, j + 1, fullXor, staticXor, xorBase) != (byte)'g') continue;
            if (Sb(scd, soundDataOffset, j + 2, fullXor, staticXor, xorBase) != (byte)'g') continue;
            if (Sb(scd, soundDataOffset, j + 3, fullXor, staticXor, xorBase) != (byte)'S') continue;
            if (Sb(scd, soundDataOffset, j + 4, fullXor, staticXor, xorBase) != 0) continue; // page version 0

            long granule = 0;
            for (var k = 0; k < 8; k++)
                granule |= (long)Sb(scd, soundDataOffset, j + 6 + k, fullXor, staticXor, xorBase) << (8 * k);

            if (granule == -1) continue; // page completes no packet; keep scanning back
            return granule;
        }

        return -1;
    }

    // One sound-data byte, de-obfuscated if the entry uses the table XOR.
    private static byte Sb(ReadOnlySpan<byte> scd, int soundDataOffset, int j, bool fullXor, byte staticXor, int xorBase)
    {
        var b = scd[soundDataOffset + j];
        return fullXor ? (byte)(b ^ XorTable[(xorBase + j) & 0xFF] ^ staticXor) : b;
    }

    private static int Rd32(ReadOnlySpan<byte> b, int o, bool le)
        => le ? BinaryPrimitives.ReadInt32LittleEndian(b.Slice(o, 4)) : BinaryPrimitives.ReadInt32BigEndian(b.Slice(o, 4));

    private static short Rd16(ReadOnlySpan<byte> b, int o, bool le)
        => le ? BinaryPrimitives.ReadInt16LittleEndian(b.Slice(o, 2)) : BinaryPrimitives.ReadInt16BigEndian(b.Slice(o, 2));

    // FFXIV SCD OGG table-XOR key (from SaintCoinach/Sound/ScdOggEntry.cs).
    private static readonly byte[] XorTable =
    {
        0x3A, 0x32, 0x32, 0x32, 0x03, 0x7E, 0x12, 0xF7, 0xB2, 0xE2, 0xA2, 0x67, 0x32, 0x32, 0x22, 0x32,
        0x32, 0x52, 0x16, 0x1B, 0x3C, 0xA1, 0x54, 0x7B, 0x1B, 0x97, 0xA6, 0x93, 0x1A, 0x4B, 0xAA, 0xA6,
        0x7A, 0x7B, 0x1B, 0x97, 0xA6, 0xF7, 0x02, 0xBB, 0xAA, 0xA6, 0xBB, 0xF7, 0x2A, 0x51, 0xBE, 0x03,
        0xF4, 0x2A, 0x51, 0xBE, 0x03, 0xF4, 0x2A, 0x51, 0xBE, 0x12, 0x06, 0x56, 0x27, 0x32, 0x32, 0x36,
        0x32, 0xB2, 0x1A, 0x3B, 0xBC, 0x91, 0xD4, 0x7B, 0x58, 0xFC, 0x0B, 0x55, 0x2A, 0x15, 0xBC, 0x40,
        0x92, 0x0B, 0x5B, 0x7C, 0x0A, 0x95, 0x12, 0x35, 0xB8, 0x63, 0xD2, 0x0B, 0x3B, 0xF0, 0xC7, 0x14,
        0x51, 0x5C, 0x94, 0x86, 0x94, 0x59, 0x5C, 0xFC, 0x1B, 0x17, 0x3A, 0x3F, 0x6B, 0x37, 0x32, 0x32,
        0x30, 0x32, 0x72, 0x7A, 0x13, 0xB7, 0x26, 0x60, 0x7A, 0x13, 0xB7, 0x26, 0x50, 0xBA, 0x13, 0xB4,
        0x2A, 0x50, 0xBA, 0x13, 0xB5, 0x2E, 0x40, 0xFA, 0x13, 0x95, 0xAE, 0x40, 0x38, 0x18, 0x9A, 0x92,
        0xB0, 0x38, 0x00, 0xFA, 0x12, 0xB1, 0x7E, 0x00, 0xDB, 0x96, 0xA1, 0x7C, 0x08, 0xDB, 0x9A, 0x91,
        0xBC, 0x08, 0xD8, 0x1A, 0x86, 0xE2, 0x70, 0x39, 0x1F, 0x86, 0xE0, 0x78, 0x7E, 0x03, 0xE7, 0x64,
        0x51, 0x9C, 0x8F, 0x34, 0x6F, 0x4E, 0x41, 0xFC, 0x0B, 0xD5, 0xAE, 0x41, 0xFC, 0x0B, 0xD5, 0xAE,
        0x41, 0xFC, 0x3B, 0x70, 0x71, 0x64, 0x33, 0x32, 0x12, 0x32, 0x32, 0x36, 0x70, 0x34, 0x2B, 0x56,
        0x22, 0x70, 0x3A, 0x13, 0xB7, 0x26, 0x60, 0xBA, 0x1B, 0x94, 0xAA, 0x40, 0x38, 0x00, 0xFA, 0xB2,
        0xE2, 0xA2, 0x67, 0x32, 0x32, 0x12, 0x32, 0xB2, 0x32, 0x32, 0x32, 0x32, 0x75, 0xA3, 0x26, 0x7B,
        0x83, 0x26, 0xF9, 0x83, 0x2E, 0xFF, 0xE3, 0x16, 0x7D, 0xC0, 0x1E, 0x63, 0x21, 0x07, 0xE3, 0x01,
    };
}
