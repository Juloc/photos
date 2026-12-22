using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Photos.Import;

/// <summary>A zip that cannot be read, or an entry that is not what it says. Never carries a path.</summary>
public sealed class ZipDataException(string message) : Exception(message);

/// <summary>Bytes that can be read at any place: a file of a source through its gate.</summary>
public interface IRandomRead
{
    long Length { get; }

    /// <summary>Reads at most <paramref name="count"/> bytes at <paramref name="position"/>; 0 only at the end.</summary>
    ValueTask<int> ReadAsync(byte[] buffer, int count, long position, CancellationToken ct);
}

/// <summary>One entry as the central directory states it. The name is only ever read as text: it is never used as a path.</summary>
public sealed record ZipItem(string Name, long Compressed, long Size, uint Crc, int Method, long HeaderAt, bool Readable);

/// <summary>
/// Reads a zip in place (an export is many gigabytes: nothing is unpacked but the one entry that is taken): the central directory with zip64, then an entry at a time. The limits are checked before anything is held: the number of entries, the size
/// of the directory, that the compressed entries fit into the file (a bomb of overlapping entries does not), and for each entry that what comes out is exactly the size and checksum that were stated.
/// </summary>
public static class ZipReader
{
    // a name (the whole path inside the zip) stays short enough to be kept in an index of the database
    public const int MaxEntries = 200_000, MaxName = 600, MaxRatio = 200;
    public const long MaxDirectory = 64 * 1024 * 1024;
    private const uint EndSign = 0x06054b50, End64Sign = 0x06064b50, Locator64Sign = 0x07064b50, DirectorySign = 0x02014b50, LocalSign = 0x04034b50;

    /// <summary>A central directory and where it starts (every entry's data lies before it).</summary>
    public sealed record Directory(IReadOnlyList<ZipItem> Items, long At);

    public static async Task<Directory> ReadDirectoryAsync(IRandomRead file, CancellationToken ct)
    {
        // the end record: in the last 64 KiB, its comment reaching exactly to the end of the file
        var tail = new byte[(int)Math.Min(file.Length, 22 + 65535 + 20)];
        await ReadExactAsync(file, tail, tail.Length, file.Length - tail.Length, ct);
        var end = -1;
        for (var i = tail.Length - 22; i >= 0; i--)
            if (U32(tail, i) == EndSign && i + 22 + U16(tail, i + 20) == tail.Length) { end = i; break; }
        if (end < 0) throw new ZipDataException("This is no zip file, or it is cut off.");
        long endAt = file.Length - tail.Length + end;
        long disk = U16(tail, end + 4), count = U16(tail, end + 10), size = U32(tail, end + 12), at = U32(tail, end + 16);
        if (disk == 0xFFFF || count == 0xFFFF || size == 0xFFFFFFFF || at == 0xFFFFFFFF)
        {
            if (end < 20 || U32(tail, end - 20) != Locator64Sign) throw new ZipDataException("The zip64 record is missing.");
            var at64 = I64(tail, end - 20 + 8);
            var record = new byte[56];
            if (at64 < 0 || at64 > endAt - 20 - record.Length) throw new ZipDataException("The zip64 record is wrong.");
            await ReadExactAsync(file, record, record.Length, at64, ct);
            if (U32(record, 0) != End64Sign) throw new ZipDataException("The zip64 record is wrong.");
            (disk, count, size, at) = (U32(record, 16), I64(record, 32), I64(record, 40), I64(record, 48));
            endAt = at64;
        }
        if (disk != 0) throw new ZipDataException("A zip in several pieces is not supported.");
        if (count is < 0 or > MaxEntries) throw new ZipDataException("The zip has too many entries.");
        if (size is < 0 or > MaxDirectory || at < 0 || size > endAt || at > endAt - size) throw new ZipDataException("The list of the zip's entries is wrong.");

        var list = new byte[size];
        await ReadExactAsync(file, list, list.Length, at, ct);
        var items = new List<ZipItem>((int)count);
        long compressed = 0;
        var p = 0;
        for (var n = 0; n < count; n++)
        {
            if (p + 46 > list.Length || U32(list, p) != DirectorySign) throw new ZipDataException("The list of the zip's entries is wrong.");
            int flags = U16(list, p + 8), method = U16(list, p + 10), nameLength = U16(list, p + 28), extraLength = U16(list, p + 30), commentLength = U16(list, p + 32);
            var crc = U32(list, p + 16);
            long packed = U32(list, p + 20), full = U32(list, p + 24), header = U32(list, p + 42);
            var next = p + 46 + nameLength + extraLength + commentLength;
            if (next > list.Length) throw new ZipDataException("The list of the zip's entries is wrong.");
            Zip64(list.AsSpan(p + 46 + nameLength, extraLength), ref full, ref packed, ref header);
            if (packed < 0 || full < 0 || header < 0 || header > at - 30 || packed > at - header) throw new ZipDataException("An entry of the zip lies outside of it.");
            compressed += packed;
            if (compressed > at) throw new ZipDataException("The entries of the zip overlap.");
            var name = nameLength is > 0 and <= MaxName ? Encoding.UTF8.GetString(list, p + 46, nameLength) : "";
            var readable = name.Length > 0 && (flags & 1) == 0 && (method == 8 || (method == 0 && packed == full)) && (full <= 1024 * 1024 || full / MaxRatio <= packed);
            items.Add(new ZipItem(name, packed, full, crc, method, header, readable));
            p = next;
        }
        return new Directory(items, at);
    }

    // the zip64 field holds, in this order, only those of the values that did not fit into 32 bits
    private static void Zip64(ReadOnlySpan<byte> extra, ref long full, ref long packed, ref long header)
    {
        while (extra.Length >= 4)
        {
            int id = BinaryPrimitives.ReadUInt16LittleEndian(extra), length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (4 + length > extra.Length) return;
            var data = extra.Slice(4, length);
            if (id == 1)
            {
                if (full == 0xFFFFFFFF) full = Next(ref data);
                if (packed == 0xFFFFFFFF) packed = Next(ref data);
                if (header == 0xFFFFFFFF) header = Next(ref data);
                return;
            }
            extra = extra[(4 + length)..];
        }
        static long Next(ref ReadOnlySpan<byte> data)
        {
            if (data.Length < 8) throw new ZipDataException("The zip64 sizes of an entry are missing.");
            var value = BinaryPrimitives.ReadInt64LittleEndian(data);
            data = data[8..];
            return value;
        }
    }

    /// <summary>Writes an entry's content to <paramref name="to"/>, which gets exactly its stated size; anything else, and a wrong checksum, is a <see cref="ZipDataException"/>.</summary>
    public static async Task CopyAsync(IRandomRead file, ZipItem item, Stream to, long most, Action<ReadOnlyMemory<byte>>? piece, CancellationToken ct)
    {
        if (!item.Readable || item.Size > most) throw new ZipDataException("This entry cannot be taken.");
        var header = new byte[30];
        await ReadExactAsync(file, header, header.Length, item.HeaderAt, ct);
        if (U32(header, 0) != LocalSign) throw new ZipDataException("The entry is not where the zip says.");
        var start = item.HeaderAt + 30 + U16(header, 26) + U16(header, 28);
        if (start > file.Length - item.Compressed) throw new ZipDataException("The entry is cut off.");

        await using var packed = new Part(file, start, item.Compressed);
        await using var from = item.Method == 8 ? new DeflateStream(packed, CompressionMode.Decompress) : (Stream)packed;
        var buffer = new byte[64 * 1024];
        var crc = 0xFFFFFFFFu;
        long total = 0;
        try
        {
            int n;
            while ((n = await from.ReadAsync(buffer, ct)) > 0)
            {
                total += n;
                if (total > item.Size) throw new ZipDataException("The entry is larger than it says.");
                crc = Crc(crc, buffer.AsSpan(0, n));
                piece?.Invoke(buffer.AsMemory(0, n));
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
            }
        }
        catch (InvalidDataException) { throw new ZipDataException("The entry cannot be unpacked."); }
        if (total != item.Size || ~crc != item.Crc) throw new ZipDataException("The entry is not what it says: its size or checksum differs.");
    }

    private static readonly uint[] Table = MakeTable();

    private static uint[] MakeTable()
    {
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    /// <summary>The checksum of zip (CRC-32): it finds damage, it proves nothing against an attacker.</summary>
    private static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static async Task ReadExactAsync(IRandomRead file, byte[] into, int count, long position, CancellationToken ct)
    {
        if (position < 0 || position > file.Length - count) throw new ZipDataException("The zip is cut off.");
        var done = 0;
        var piece = new byte[Math.Min(count, 256 * 1024)];
        while (done < count)
        {
            var n = await file.ReadAsync(piece, Math.Min(piece.Length, count - done), position + done, ct);
            if (n == 0) throw new ZipDataException("The zip is cut off.");
            piece.AsSpan(0, n).CopyTo(into.AsSpan(done));
            done += n;
        }
    }

    private static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at));
    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
    private static long I64(byte[] b, int at) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(at));

    /// <summary>The bytes of one entry as a stream that only reads forward.</summary>
    private sealed class Part(IRandomRead file, long start, long length) : Stream
    {
        private long _read;
        private readonly byte[] _buffer = new byte[256 * 1024];
        private int _have, _used;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_used == _have)
            {
                var want = (int)Math.Min(_buffer.Length, length - _read);
                if (want <= 0) return 0;
                _have = await file.ReadAsync(_buffer, want, start + _read, cancellationToken);
                _used = 0;
                if (_have == 0) return 0;
                _read += _have;
            }
            var n = Math.Min(buffer.Length, _have - _used);
            _buffer.AsMemory(_used, n).CopyTo(buffer);
            _used += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("A zip entry is read with ReadAsync.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
    }
}
