using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Hi3Helper.NeteaseGames.Core;

/// <summary>
///     Reads and writes NetEase Messiah/NeoX version-4 binary MPK indexes
///     (<c>LocalData\Patch\ResourceExA.mpkinfo</c>, <c>Resources.mpkinfo</c>).
///     <para>
///         Format verified byte-for-byte across 524,169 shader entries (three independent official installs) and
///         682 root <c>Resources.mpkinfo</c> entries on 2026-12-06:
///     </para>
///     <code>
///         u32   version = 4
///         u32   count
///         count times (20 bytes each):
///             byte[8]  key       ([len8, stem_tail3, murmur3_x86_32(utf8(path), seed=0)] or UUID prefix + murmur3)
///             u32      offset    (0 for directory rows)
///             u32      size      (0 for directory rows)
///             u32      flag      (1 for directory rows; (shardId &lt;&lt; 1) for file rows)
///         byte[16] md5           (MD5 of header + all entry bytes)
///     </code>
/// </summary>
public static class NeteaseGamesBinaryMpkInfo
{
    /// <summary>The binary index format version used by v4 <c>*.mpkinfo</c> files.</summary>
    public const uint SupportedVersion = 4;

    /// <summary>Size of the file header (version + entry count).</summary>
    public const int HeaderSize = 8;

    /// <summary>Size of one fixed-width index record.</summary>
    public const int EntrySize = 20;

    /// <summary>Size of the trailing MD5 digest.</summary>
    public const int TrailerSize = 16;

    /// <summary>One entry in a v4 binary <c>*.mpkinfo</c> index.</summary>
    /// <param name="Path">The virtual resource or directory path (with forward slashes).</param>
    /// <param name="Offset">The byte offset inside the shard (0 for directories).</param>
    /// <param name="Size">The byte size of the resource (0 for directories).</param>
    /// <param name="ShardId">The zero-based shard index (0 for directories).</param>
    /// <param name="IsDirectory">Whether this entry is a directory placeholder.</param>
    public readonly record struct Entry(
        string Path,
        uint Offset,
        uint Size,
        ushort ShardId,
        bool IsDirectory = false);

    /// <summary>One parsed raw record from a v4 binary <c>*.mpkinfo</c> file.</summary>
    /// <param name="Key">The 8-byte path lookup key.</param>
    /// <param name="Offset">The byte offset inside the shard.</param>
    /// <param name="Size">The byte size of the resource.</param>
    /// <param name="Flag">Raw flag (<c>1</c> for directory; <c>shardId &lt;&lt; 1</c> for files).</param>
    public readonly record struct RawEntry(ulong Key, uint Offset, uint Size, uint Flag)
    {
        /// <summary>Whether the entry represents a directory.</summary>
        public bool IsDirectory => (Flag & 1u) != 0;

        /// <summary>The zero-based shard index encoded in the flag.</summary>
        public int ShardIndex => (int)(Flag >> 1);
    }

    /// <summary>
    ///     Computes MurmurHash3 (x86, 32-bit) of <paramref name="data" /> with <paramref name="seed" />.
    /// </summary>
    public static uint MurmurHash3_32(ReadOnlySpan<byte> data, uint seed = 0)
    {
        const uint c1 = 0xCC9E2D51u;
        const uint c2 = 0x1B873593u;

        uint h1 = seed;
        int length = data.Length;
        int rounded = length & ~3;

        for (int i = 0; i < rounded; i += 4)
        {
            uint k1 = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i, 4));
            k1 *= c1;
            k1 = (k1 << 15) | (k1 >> 17);
            k1 *= c2;

            h1 ^= k1;
            h1 = (h1 << 13) | (h1 >> 19);
            h1 = h1 * 5u + 0xE6546B64u;
        }

        uint tail = 0;
        switch (length & 3)
        {
            case 3:
                tail ^= (uint)data[rounded + 2] << 16;
                goto case 2;
            case 2:
                tail ^= (uint)data[rounded + 1] << 8;
                goto case 1;
            case 1:
                tail ^= data[rounded];
                tail *= c1;
                tail = (tail << 15) | (tail >> 17);
                tail *= c2;
                h1 ^= tail;
                break;
        }

        h1 ^= (uint)length;
        h1 ^= h1 >> 16;
        h1 *= 0x85EBCA6Bu;
        h1 ^= h1 >> 13;
        h1 *= 0xC2B2AE35u;
        h1 ^= h1 >> 16;
        return h1;
    }

    /// <summary>
    ///     Computes the 8-byte lookup key for a virtual path in a v4 <c>*.mpkinfo</c> index.
    /// </summary>
    /// <param name="path">The forward-slash virtual path (e.g. <c>Shader/dx12/7252...bin</c> or <c>pkgversion</c>).</param>
    /// <param name="destination">An 8-byte buffer receiving the key.</param>
    public static void WriteKey(string path, Span<byte> destination)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (destination.Length < 8)
        {
            throw new ArgumentException("Key destination must be at least 8 bytes.", nameof(destination));
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(path);
        uint hash = MurmurHash3_32(utf8, 0);

        if (IsUuidResourcePath(path))
        {
            // UUID paths (`XX/XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX[.N]`) store the first 4 ASCII hex chars of
            // the UUID reversed in bytes [0..4] (verified across all 64 UUID entries in Resources.mpkinfo).
            destination[0] = (byte)path[6];
            destination[1] = (byte)path[5];
            destination[2] = (byte)path[4];
            destination[3] = (byte)path[3];
        }
        else
        {
            int slash = path.LastIndexOf('/');
            int dot = path.LastIndexOf('.');
            string stem = dot > slash ? path[..dot] : path;
            byte[] stemBytes = Encoding.UTF8.GetBytes(stem);

            destination[0] = (byte)(utf8.Length & 0xFF);
            destination[1] = 0;
            destination[2] = 0;
            destination[3] = 0;

            if (stemBytes.Length >= 3)
            {
                destination[1] = stemBytes[^3];
                destination[2] = stemBytes[^2];
                destination[3] = stemBytes[^1];
            }
            else if (stemBytes.Length == 2)
            {
                // Short stems (< 3 bytes, e.g. directory "00") are right-aligned with leading 0x00 padding.
                destination[2] = stemBytes[0];
                destination[3] = stemBytes[1];
            }
            else if (stemBytes.Length == 1)
            {
                destination[3] = stemBytes[0];
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), hash);
    }

    /// <summary>Computes the 8-byte lookup key as a little-endian <see cref="ulong" />.</summary>
    public static ulong MakeKeyUInt64(string path)
    {
        Span<byte> key = stackalloc byte[8];
        WriteKey(path, key);
        return BinaryPrimitives.ReadUInt64LittleEndian(key);
    }

    /// <summary>
    ///     Writes a complete v4 binary <c>*.mpkinfo</c> file (header + entries + MD5 trailer) to <paramref name="stream" />.
    /// </summary>
    public static void Write(Stream stream, IReadOnlyList<Entry> entries)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(entries);

        int bodyLength = HeaderSize + entries.Count * EntrySize;
        byte[] buffer = new byte[bodyLength + TrailerSize];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), SupportedVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), (uint)entries.Count);

        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            Span<byte> slot = buffer.AsSpan(HeaderSize + i * EntrySize, EntrySize);
            WriteKey(entry.Path, slot[..8]);

            if (entry.IsDirectory)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(8, 4), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(12, 4), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(16, 4), 1u);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(8, 4), entry.Offset);
                BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(12, 4), entry.Size);
                BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(16, 4), (uint)entry.ShardId << 1);
            }
        }

        MD5.HashData(buffer.AsSpan(0, bodyLength), buffer.AsSpan(bodyLength, TrailerSize));

        stream.SetLength(0);
        stream.Write(buffer);
        stream.Flush();
    }

    /// <summary>
    ///     Parses a v4 binary <c>*.mpkinfo</c> payload and validates its trailing MD5 checksum.
    /// </summary>
    /// <returns>The parsed entry map keyed by 8-byte lookup key, or <c>null</c> if invalid or corrupt.</returns>
    public static Dictionary<ulong, RawEntry>? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize + TrailerSize)
        {
            return null;
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (version != SupportedVersion)
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        long expectedLength = HeaderSize + (long)count * EntrySize + TrailerSize;
        if (expectedLength != data.Length)
        {
            return null;
        }

        int bodyLength = data.Length - TrailerSize;
        Span<byte> computedMd5 = stackalloc byte[TrailerSize];
        MD5.HashData(data[..bodyLength], computedMd5);
        if (!computedMd5.SequenceEqual(data[bodyLength..]))
        {
            return null;
        }

        Dictionary<ulong, RawEntry> entries = new((int)count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> slot = data.Slice(HeaderSize + i * EntrySize, EntrySize);
            ulong key = BinaryPrimitives.ReadUInt64LittleEndian(slot);
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(slot[8..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(slot[12..]);
            uint flag = BinaryPrimitives.ReadUInt32LittleEndian(slot[16..]);
            entries[key] = new RawEntry(key, offset, size, flag);
        }

        return entries;
    }

    /// <summary>
    ///     Reads a single virtual file out of a v4 MPK archive set (such as <c>pkgversion</c> inside
    ///     <c>Resources.mpkinfo</c> + <c>Resources*.mpk</c>).
    /// </summary>
    public static bool TryReadFileFromArchive(
        string mpkInfoPath,
        string archiveDirectory,
        string archivePrefix,
        string virtualPath,
        out byte[] data)
    {
        data = [];
        if (string.IsNullOrEmpty(mpkInfoPath) || !File.Exists(mpkInfoPath))
        {
            return false;
        }

        try
        {
            byte[] rawIndex = File.ReadAllBytes(mpkInfoPath);
            Dictionary<ulong, RawEntry>? index = Parse(rawIndex);
            if (index is null)
            {
                return false;
            }

            ulong key = MakeKeyUInt64(virtualPath);
            if (!index.TryGetValue(key, out RawEntry entry) || entry.IsDirectory || entry.Size == 0)
            {
                return false;
            }

            string shardName = entry.ShardIndex == 0
                ? $"{archivePrefix}.mpk"
                : $"{archivePrefix}{entry.ShardIndex}.mpk";
            string shardPath = Path.Combine(archiveDirectory, shardName);
            if (!File.Exists(shardPath))
            {
                return false;
            }

            using FileStream shard = new(shardPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (entry.Offset + (long)entry.Size > shard.Length)
            {
                return false;
            }

            shard.Position = entry.Offset;
            byte[] buffer = new byte[entry.Size];
            shard.ReadExactly(buffer);
            data = buffer;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsUuidResourcePath(string path)
    {
        // Matches `XX/XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX` with optional `.digits` suffix.
        if (path.Length < 39 || path[2] != '/')
        {
            return false;
        }

        if (!IsHex(path[0]) || !IsHex(path[1]))
        {
            return false;
        }

        if (path[11] != '-' || path[16] != '-' || path[21] != '-' || path[26] != '-')
        {
            return false;
        }

        for (int i = 3; i < 39; i++)
        {
            if (i is 11 or 16 or 21 or 26)
            {
                continue;
            }

            if (!IsHex(path[i]))
            {
                return false;
            }
        }

        if (path.Length == 39)
        {
            return true;
        }

        if (path[39] != '.' || path.Length == 40)
        {
            return false;
        }

        for (int i = 40; i < path.Length; i++)
        {
            if (!char.IsAsciiDigit(path[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHex(char c)
        => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
}
