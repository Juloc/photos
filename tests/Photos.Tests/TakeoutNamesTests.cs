using Photos.Import;

namespace Photos.Tests;

/// <summary>The odd names of a Google export (made up here), as pure rules.</summary>
public sealed class TakeoutNamesTests
{
    private static Sidecar Json(string name, string? title = null) => new(name, title);

    private static string? Of(string picture, params Sidecar[] jsons) => TakeoutNames.Pair([picture], jsons).GetValueOrDefault(picture);

    [Theory]
    [InlineData("IMG_1.jpg", "IMG_1.jpg.json")]
    [InlineData("IMG_1.jpg", "IMG_1.jpg.supplemental-metadata.json")]
    [InlineData("IMG_1.jpg", "IMG_1.jpg.supplemental-metada.json")]
    [InlineData("IMG_1.jpg", "IMG_1.jpg.suppl.json")]
    [InlineData("IMG_1.jpg", "IMG_1.jpg.s.json")]
    [InlineData("IMG(1).jpg", "IMG(1).jpg.json")]
    [InlineData("IMG(1).jpg", "IMG.jpg(1).json")]
    [InlineData("IMG(1).jpg", "IMG.jpg.supplemental-metadata(1).json")]
    [InlineData("IMG(2).jpg", "IMG.jpg.suppl(2).json")]
    [InlineData("IMG-edited.jpg", "IMG.jpg.json")]
    [InlineData("IMG-bearbeitet.jpg", "IMG.jpg.supplemental-metadata.json")]
    [InlineData("IMG-edited(1).jpg", "IMG.jpg(1).json")]
    public void A_picture_finds_its_JSON(string picture, string json) => Assert.Equal(json, Of(picture, Json(json)));

    [Theory]
    [InlineData("IMG_1.jpg", "IMG_2.jpg.json")]
    [InlineData("IMG.jpg", "IMG.jpg(1).json")]
    [InlineData("IMG(1).jpg", "IMG.jpg.json")]
    [InlineData("IMG.png", "IMG.jpg.json")]
    public void Another_pictures_JSON_is_not_taken(string picture, string json) => Assert.Null(Of(picture, Json(json)));

    [Fact]
    public void Names_of_one_folder_each_keep_their_own()
    {
        var pairs = TakeoutNames.Pair(["IMG.jpg", "IMG(1).jpg", "IMG-edited.jpg"], [Json("IMG.jpg.json"), Json("IMG.jpg(1).json")]);
        Assert.Equal("IMG.jpg.json", pairs["IMG.jpg"]);
        Assert.Equal("IMG.jpg(1).json", pairs["IMG(1).jpg"]);
        Assert.Equal("IMG.jpg.json", pairs["IMG-edited.jpg"]);
    }

    [Fact]
    public void A_name_that_Google_cut_off_is_found_by_its_beginning_and_two_with_one_beginning_by_their_title()
    {
        const string name = "A_very_long_made_up_file_name_that_google_cuts_off_1.jpg", other = "A_very_long_made_up_file_name_that_google_cuts_off_2.jpg";
        var cut = name[..46] + ".json";
        Assert.Equal(cut, Of(name, Json(cut)));
        // cut inside the ending of the picture
        const string shorter = "A_made_up_name_of_the_length_of_42_chars.jpg";
        Assert.Equal(shorter[..^1] + ".json", Of(shorter, Json(shorter[..^1] + ".json")));
        // two pictures share the beginning: without a title none gets it, with one the right one
        Assert.Empty(TakeoutNames.Pair([name, other], [Json(cut)]));
        var titled = TakeoutNames.Pair([name, other], [Json(cut, other)]);
        Assert.Equal([other], titled.Keys);
    }

    [Fact]
    public void A_title_finds_the_JSON_whatever_it_is_called() =>
        Assert.Equal("something.json", Of("IMG_9.jpg", Json("something.json", "IMG_9.jpg")));

    [Theory]
    [InlineData("Takeout/Google Photos/Photos from 2019", true)]
    [InlineData("Takeout/Google Fotos/Fotos von 2020", true)]
    [InlineData("Takeout/Google Photos/Photos from 2019(1)", true)]
    [InlineData("Takeout/Google Photos/Trip 2019", false)]
    [InlineData("Takeout/Google Photos/Photos from the lake", false)]
    public void Googles_groups_by_year_are_no_albums(string folder, bool year) => Assert.Equal(year, TakeoutNames.IsYearFolder(folder));

    [Fact]
    public void Only_Google_Photos_of_a_larger_export_is_Google_Photos()
    {
        Assert.True(TakeoutNames.InGooglePhotos("Takeout/Google Photos/Trip"));
        Assert.True(TakeoutNames.InGooglePhotos("Takeout/Google Fotos"));
        Assert.False(TakeoutNames.InGooglePhotos("Takeout/Drive/Trip"));
    }

    [Fact]
    public void The_JSON_is_read_as_data_with_limits()
    {
        static TakeoutFacts? Read(string text) => TakeoutJson.Read(System.Text.Encoding.UTF8.GetBytes(text));
        var facts = Read("""{"title":"a<b>.jpg","description":" <script>x</script> ","photoTakenTime":{"timestamp":"1557000000"},"geoData":{"latitude":0.0,"longitude":0.0},"favorited":true}""")!;
        Assert.Equal("a<b>.jpg", facts.Title);
        Assert.Equal("<script>x</script>", facts.Description);
        Assert.Equal(1557000000, facts.Taken!.Value.ToUnixTimeSeconds());
        Assert.Null(facts.Latitude);       // 0 and 0 is no place
        Assert.True(facts.Favourite);
        Assert.False(facts.Album);
        Assert.True(Read("""{"title":"Trip","access":""}""")!.Album);
        Assert.Equal("Trip", Read("""{"albumData":{"title":"Trip","date":{"timestamp":"1"}}}""")!.Title);
        Assert.Null(Read("""{"photoTakenTime":{"timestamp":"99999999999999999999"}}""")!.Taken);
        Assert.Null(Read("""{"title":"""));
        Assert.Null(Read("[1,2]"));
        Assert.Null(Read("{\"title\":\"\\ud800\"}"));
        Assert.Null(Read("""{"geoData":{"latitude":1e999,"longitude":1}}""")?.Latitude);
        Assert.Null(Read(new string('[', 100)));
        Assert.Null(Read("{\"title\":\"" + new string('x', TakeoutJson.MaxBytes) + "\"}"));
    }
}
