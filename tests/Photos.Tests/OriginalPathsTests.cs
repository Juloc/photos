using Photos.Library;

namespace Photos.Tests;

/// <summary>The pure logic of where an original lies (ARCHITECTURE "Originals on disk"): the day, no day, the extension from the sniffed type, and no way out of the root.</summary>
public class OriginalPathsTests
{
    private static readonly byte[] Sha = Convert.FromHexString("ab12cd34ef567890ab12cd34ef567890ab12cd34ef567890ab12cd34ef567890");

    [Fact]
    public void A_dated_picture_lies_in_year_and_month_with_the_day_and_eight_hex_digits()
    {
        var path = OriginalPaths.Relative(new DateTime(2026, 12, 9, 15, 42, 7), Sha, "image/jpeg");
        Assert.Equal("2026/12/2026-12-09_15-42-07_ab12cd34.jpg", path);
    }

    [Fact]
    public void A_picture_without_a_day_lies_in_undated()
    {
        Assert.Equal("undated/ab12cd34.png", OriginalPaths.Relative(null, Sha, "image/png"));
        // a camera whose clock was never set (year 1970 or 0001) is not a day either... 1970 is accepted as a day, year 1 is not
        Assert.StartsWith("undated/", OriginalPaths.Relative(new DateTime(1, 1, 1), Sha, "image/webp"));
    }

    [Theory]
    [InlineData("image/jpeg", "jpg")]
    [InlineData("image/png", "png")]
    [InlineData("image/gif", "gif")]
    [InlineData("image/webp", "webp")]
    public void The_extension_comes_from_the_sniffed_type(string type, string ext) => Assert.Equal(ext, OriginalPaths.Extension(type));

    [Theory]
    [InlineData("image/svg+xml")]
    [InlineData("application/pdf")]
    [InlineData("text/html")]
    public void No_other_type_has_an_extension(string type) => Assert.Throws<ArgumentException>(() => OriginalPaths.Extension(type));

    [Theory]
    [InlineData("../etc/passwd")]
    [InlineData("2026/../../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData("..\\x")]
    [InlineData("a//b.jpg")]
    [InlineData(".tmp/x.upload")]
    [InlineData("")]
    public void A_path_that_leaves_the_root_is_refused(string relative) => Assert.Null(OriginalPaths.Resolve("/srv/originals", relative));

    [Fact]
    public void A_path_inside_the_root_resolves_below_it()
    {
        var full = OriginalPaths.Resolve("/srv/originals", "2026/12/x.jpg");
        Assert.Equal(Path.GetFullPath("/srv/originals/2026/12/x.jpg"), full);
    }

    [Fact]
    public void The_originals_folder_is_the_mount_when_it_can_be_written_else_the_data_folder()
    {
        var data = Path.Combine(Path.GetTempPath(), "photos-root-" + Guid.NewGuid().ToString("N"));
        var mount = Path.Combine(data, "mount");
        try
        {
            Assert.Equal(Path.GetFullPath(Path.Combine(data, "originals")), OriginalsRoot.Resolve(data, mount).Path);       // no such folder: the data folder
            Directory.CreateDirectory(mount);
            Assert.Equal(Path.GetFullPath(mount), OriginalsRoot.Resolve(data, mount).Path);
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, true); }
    }

    [Fact]
    public void A_derived_file_lies_in_a_folder_of_the_first_two_hex_digits_with_the_side_and_the_edit()
    {
        var cache = new DerivedCache("/srv/cache");
        Assert.Equal(Path.GetFullPath("/srv/cache/ab/" + Convert.ToHexString(Sha).ToLowerInvariant() + "-256.webp"), cache.PathOf(Sha, 256));
        Assert.Contains("-1600-", cache.PathOf(Sha, 1600, "{\"rotate\":90}"));
    }
}
