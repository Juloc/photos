using Base.Service;
using Base.Ui;

namespace Photos.Library;

/// <summary>
/// The upload page: a file input with several pictures (the base's <see cref="FileDrop"/>: a real multipart form that posts to <c>/api/photos/upload</c> with the session's token first, so it works without script, SEC-04). The door answers with a
/// redirect and a hint: back to the timeline, or here with the words of what was refused.
/// </summary>
[Page("/upload", PhotoPermissions.Write)]
public sealed class UploadPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("photos.upload").Back("/").Layout("narrow stack");
        page.Add(new Card(null,
            new El(Tag.P, new T("photos.upload_intro")).Class("muted"),
            new FileDrop(PhotoDoors.UploadPath, "file") { Accept = "image/jpeg,image/png,image/gif,image/webp", Multiple = true, TitleKey = "photos.drop_title", HintKey = "photos.drop_hint", SubmitKey = "photos.upload", Hidden = [(PhotoDoors.TimesField, "")] },
            new FileTimesScript()));
    }

    /// <summary>Loads UploadPage.js, which tells the door the times of the chosen files (a picture without a day taken then stands at its file's time).</summary>
    private sealed class FileTimesScript : IComponent
    {
        public void Write(ref Html h) => h.Use("p/UploadPage.js");
    }
}
