using System.IO.Compression;
using VersoPdf.Signatures;

namespace VersoPdf.Documents;

// F28: what a page becomes. Scale: pixels a point; Colours: 1 or 3; Data: as it goes into the file, pixels compressed here without loss or a JPEG of
// the page's own.
public sealed record PagePicture(int Page, int Width, int Height, double Scale, int Colours, bool Jpeg, byte[] Data)
{
    // Rows of 8-bit grey or red, green and blue values.
    public static PagePicture FromPixels(int page, int width, int height, double scale, int colours, ReadOnlySpan<byte> pixels)
    {
        var stride = checked(width * colours);
        if (colours is not (1 or 3) || pixels.Length != checked(stride * height)) throw new ArgumentException("pixels");
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            Span<byte> none = new byte[stride + 1], left = new byte[stride + 1], above = new byte[stride + 1];
            left[0] = 1;
            above[0] = 2;
            var before = (ReadOnlySpan<byte>)new byte[stride];
            for (var y = 0; y < height; y++)
            {
                // The filters of PNG (predictor 15): each row as it is, or its differences with the pixel before or the row above, whichever is smallest.
                var row = pixels.Slice(y * stride, stride);
                long asIs = 0, sideways = 0, down = 0;
                for (var x = 0; x < stride; x++)
                {
                    asIs += Math.Abs((int)(sbyte)(none[x + 1] = row[x]));
                    sideways += Math.Abs((int)(sbyte)(left[x + 1] = (byte)(row[x] - (x < colours ? 0 : row[x - colours]))));
                    down += Math.Abs((int)(sbyte)(above[x + 1] = (byte)(row[x] - before[x])));
                }
                z.Write(down <= sideways && down <= asIs ? above : sideways < asIs ? left : none);
                before = row;
            }
        }
        return new PagePicture(page, width, height, scale, colours, false, packed.ToArray());
    }

    // A whole JPEG of that size in three colours, not decoded here; null otherwise.
    public static PagePicture? FromJpeg(int page, int width, int height, double scale, byte[] jpeg) =>
        jpeg is [0xFF, 0xD8, .., 0xFF, 0xD9] && SignatureSize.Of(jpeg) is { } size && size == (width, height) ? new PagePicture(page, width, height, scale, 3, true, jpeg) : null;
}
