using System.IO.Compression;
using Photos.Import;

namespace Photos.Tests;

/// <summary>The reading of a zip in place, with zips made here: what is stated must be true, and what is hostile is refused.</summary>
public sealed class ZipReaderTests
{
    private static readonly byte[] Words = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("a made-up line of a picture ", 200)));

    private static async Task<IReadOnlyList<ZipItem>> List(byte[] zip) => (await ZipReader.ReadDirectoryAsync(new MemoryRead(zip), default)).Items;

    private static async Task<byte[]> Take(byte[] zip, ZipItem item)
    {
        using var into = new MemoryStream();
        await ZipReader.CopyAsync(new MemoryRead(zip), item, into, 10_000_000, null, default);
        return into.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stored_and_packed_entries_are_read_also_with_zip64(bool zip64)
    {
        var zip = new ZipMaker().Add("Takeout/a.jpg", Words, deflate: false).Add("Takeout/b.jpg", Words).Build(zip64);
        var items = await List(zip);
        Assert.Equal(["Takeout/a.jpg", "Takeout/b.jpg"], items.Select(i => i.Name));
        foreach (var item in items) Assert.Equal(Words, await Take(zip, item));
    }

    [Fact]
    public async Task A_zip_made_by_the_platform_is_read()
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("x/y.json").Open();
            entry.Write(Words);
        }
        var bytes = file.ToArray();
        Assert.Equal(Words, await Take(bytes, Assert.Single(await List(bytes))));
    }

    [Fact]
    public async Task A_cut_off_or_wrong_zip_is_refused()
    {
        var zip = new ZipMaker().Add("a.jpg", Words).Build();
        foreach (var bad in new[] { zip[..^10], zip[..(zip.Length / 2)], new byte[100], [], zip[5..] })
            await Assert.ThrowsAsync<ZipDataException>(() => List(bad));
        await Assert.ThrowsAsync<ZipDataException>(() => List(new ZipMaker().Add("a", Words).Build(countSaid: 2)));
        await Assert.ThrowsAsync<ZipDataException>(() => List(new ZipMaker().Add("a", Words).Build(zip64: true, countSaid: 1_000_000)));
    }

    [Fact]
    public async Task Sizes_and_checksums_that_are_not_true_are_found()
    {
        foreach (var maker in new[]
        {
            new ZipMaker().Add("a", Words, sizeSaid: 10), new ZipMaker().Add("a", Words, sizeSaid: Words.Length + 5),
            new ZipMaker().Add("a", Words, crcSaid: 1), new ZipMaker().Add("a", Words, deflate: false, crcSaid: 1),
        })
        {
            var zip = maker.Build();
            var item = Assert.Single(await List(zip));
            await Assert.ThrowsAsync<ZipDataException>(() => Take(zip, item));
        }
    }

    [Fact]
    public async Task A_bomb_is_not_unpacked_and_entries_that_overlap_are_refused()
    {
        var bomb = new ZipMaker().Add("big", new byte[20_000_000]).Build();
        var item = Assert.Single(await List(bomb));
        Assert.False(item.Readable);       // packed more than 200 times
        await Assert.ThrowsAsync<ZipDataException>(() => Take(bomb, item));

        // many entries of the list pointing at the same bytes: the classic overlapping bomb
        var one = new ZipMaker().Add("a", Words, deflate: false).Build();
        var end = one.Length - 22;
        var listAt = BitConverter.ToInt32(one, end + 16);
        var record = one[listAt..end];
        var many = one[..listAt].Concat(Enumerable.Range(0, 3).SelectMany(_ => record)).Concat(one[end..]).ToArray();
        var newEnd = many.Length - 22;
        BitConverter.GetBytes((ushort)3).CopyTo(many, newEnd + 8);
        BitConverter.GetBytes((ushort)3).CopyTo(many, newEnd + 10);
        BitConverter.GetBytes(record.Length * 3).CopyTo(many, newEnd + 12);
        await Assert.ThrowsAsync<ZipDataException>(() => List(many));
    }
}
