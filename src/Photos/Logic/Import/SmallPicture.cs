using NetVips;

namespace Photos.Import;

/// <summary>
/// A simple own likeness of two pictures: each shrunk to 8 x 8 grey values, and how far they lie apart on average. Read from the tile the app made itself, never from a stranger's file.
/// </summary>
public static class SmallPicture
{
    private const int Side = 8;

    /// <summary>The average difference of two pictures that still count as alike (of 255).</summary>
    public const int Alike = 10;

    public static byte[]? Grey(string tile)
    {
        try
        {
            using var small = Image.Thumbnail(tile, Side, height: Side, size: Enums.Size.Force);
            using var grey = small.Colourspace(Enums.Interpretation.Bw);
            using var one = grey.ExtractBand(0);
            var bytes = one.WriteToMemory<byte>();
            return bytes.Length == Side * Side ? bytes : null;
        }
        catch (VipsException) { return null; }
    }

    public static bool LookAlike(byte[] a, byte[] b) => a.Length == b.Length && a.Zip(b, (x, y) => Math.Abs(x - y)).Sum() <= Alike * a.Length;
}
