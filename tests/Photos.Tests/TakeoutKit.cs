using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NetVips;
using Photos.Import;

namespace Photos.Tests;

/// <summary>A zip made here byte by byte, so a test can also say what is not true: sizes, checksums, offsets, names, and the zip64 records.</summary>
internal sealed class ZipMaker
{
    private sealed record Item(string Name, byte[] Data, byte[] Packed, int Method, long Size, uint Crc);
    private readonly List<Item> _items = [];

    public ZipMaker Add(string name, byte[] data, bool deflate = true, long? sizeSaid = null, uint? crcSaid = null)
    {
        var packed = data;
        if (deflate)
        {
            using var into = new MemoryStream();
            using (var pack = new DeflateStream(into, CompressionLevel.Fastest, leaveOpen: true)) pack.Write(data);
            packed = into.ToArray();
        }
        _items.Add(new Item(name, data, packed, deflate ? 8 : 0, sizeSaid ?? data.Length, crcSaid ?? Crc(data)));
        return this;
    }

    public ZipMaker Text(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));

    public ZipMaker Json(string name, object value) => Text(name, JsonSerializer.Serialize(value));

    private static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    /// <param name="zip64">Every size and offset stands in the zip64 fields, as in an export of many gigabytes.</param>
    /// <param name="countSaid">The number of entries the end record says.</param>
    public byte[] Build(bool zip64 = false, long? countSaid = null)
    {
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        var offsets = new List<long>();
        foreach (var item in _items)
        {
            offsets.Add(file.Position);
            var name = Encoding.UTF8.GetBytes(item.Name);
            writer.Write(0x04034b50u); writer.Write((ushort)45); writer.Write((ushort)0x0800); writer.Write((ushort)item.Method); writer.Write(0u);
            writer.Write(item.Crc); writer.Write((uint)item.Packed.Length); writer.Write((uint)item.Size); writer.Write((ushort)name.Length); writer.Write((ushort)0);
            writer.Write(name); writer.Write(item.Packed);
        }
        var start = file.Position;
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var name = Encoding.UTF8.GetBytes(item.Name);
            writer.Write(0x02014b50u); writer.Write((ushort)45); writer.Write((ushort)45); writer.Write((ushort)0x0800); writer.Write((ushort)item.Method); writer.Write(0u); writer.Write(item.Crc);
            writer.Write(zip64 ? uint.MaxValue : (uint)item.Packed.Length); writer.Write(zip64 ? uint.MaxValue : (uint)item.Size);
            writer.Write((ushort)name.Length); writer.Write((ushort)(zip64 ? 28 : 0)); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write(0u);
            writer.Write(zip64 ? uint.MaxValue : (uint)offsets[i]); writer.Write(name);
            if (zip64) { writer.Write((ushort)1); writer.Write((ushort)24); writer.Write(item.Size); writer.Write((long)item.Packed.Length); writer.Write(offsets[i]); }
        }
        var length = file.Position - start;
        var count = countSaid ?? _items.Count;
        if (zip64)
        {
            var at = file.Position;
            writer.Write(0x06064b50u); writer.Write(44L); writer.Write((ushort)45); writer.Write((ushort)45); writer.Write(0u); writer.Write(0u); writer.Write(count); writer.Write(count); writer.Write(length); writer.Write(start);
            writer.Write(0x07064b50u); writer.Write(0u); writer.Write(at); writer.Write(1u);
        }
        writer.Write(0x06054b50u); writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write(zip64 ? ushort.MaxValue : (ushort)count); writer.Write(zip64 ? ushort.MaxValue : (ushort)count);
        writer.Write(zip64 ? uint.MaxValue : (uint)length); writer.Write(zip64 ? uint.MaxValue : (uint)start); writer.Write((ushort)0);
        writer.Flush();
        return file.ToArray();
    }
}

internal sealed class MemoryRead(byte[] bytes) : IRandomRead
{
    public long Length => bytes.Length;

    public ValueTask<int> ReadAsync(byte[] buffer, int count, long position, CancellationToken ct)
    {
        var n = (int)Math.Max(0, Math.Min(count, bytes.Length - position));
        if (n > 0) Array.Copy(bytes, position, buffer, 0, n);
        return ValueTask.FromResult(n);
    }
}

/// <summary>Made-up pictures with the facts a camera writes, and the JSON files of an export.</summary>
internal static class Takeout
{
    public static byte[] Jpeg(int width, int height, int shade, string? taken = null, string? camera = null, (int Lat, int Lon)? place = null)
    {
        using var black = Image.Black(width, height);
        using var plain = (black + shade).Cast(Enums.BandFormat.Uchar);
        using var image = plain.Mutate(m =>
        {
            void Set(string name, string value) => m.Set(GValue.GStrType, name, value);
            if (taken is not null) Set("exif-ifd2-DateTimeOriginal", taken);
            if (camera is not null) Set("exif-ifd0-Model", camera);
            if (place is { } p)
            {
                Set("exif-ifd3-GPSLatitude", p.Lat + "/1 0/1 0/1");
                Set("exif-ifd3-GPSLatitudeRef", "N");
                Set("exif-ifd3-GPSLongitude", p.Lon + "/1 0/1 0/1");
                Set("exif-ifd3-GPSLongitudeRef", "E");
            }
        });
        return image.JpegsaveBuffer();
    }

    public static object Facts(string title, long? taken = null, double lat = 0, double lon = 0, string description = "", bool favourite = false) => new
    {
        title,
        description,
        photoTakenTime = taken is null ? null : new { timestamp = taken.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        geoData = new { latitude = lat, longitude = lon, altitude = 0.0 },
        favorited = favourite,
    };

    public static object Album(string title) => new { title, description = "", access = "protected", date = new { timestamp = "1557000000" } };
}
