using System.Runtime.InteropServices;
using static VersoPdf.Ocr.WindowsOcrInterop;

namespace VersoPdf.Ocr;

// A word as it was read, with its box in pixels of the picture.
public sealed record OcrWord(string Text, double X, double Y, double Width, double Height);

// Angle: degrees clockwise by which the text leans; the boxes are then those of the picture once straightened around its centre. Null: no direction
// found, which is how a page lying on its side comes out.
public sealed record OcrPage(IReadOnlyList<IReadOnlyList<OcrWord>> Lines, double? Angle);

// The text recognition of Windows. Languages are those installed in Windows (a feature an administrator adds).
public static class WindowsOcr
{
    const string Engine = "Windows.Media.Ocr.OcrEngine";

    public static IReadOnlyList<string> Languages()
    {
        Factory<IOcrEngineStatics>(Engine).GetAvailableRecognizerLanguages(out var languages);
        languages.GetSize(out var count);
        var tags = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            languages.GetAt(i, out var language);
            language.GetLanguageTag(out var tag);
            tags.Add(TakeString(tag));
        }
        return tags;
    }

    public static int MaxSide()
    {
        Factory<IOcrEngineStatics>(Engine).GetMaxImageDimension(out var side);
        return (int)side;
    }

    // grey: width * height bytes, row by row. Call it off the UI thread.
    public static async Task<OcrPage> ReadAsync(byte[] grey, int width, int height, string language, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(grey);
        if (width <= 0 || height <= 0 || grey.LongLength != (long)width * height) throw new ArgumentException("size", nameof(grey));
        nint buffer = 0, bitmap = 0, name = 0, tag = 0;
        try
        {
            Factory<ICryptographicBufferStatics>("Windows.Security.Cryptography.CryptographicBuffer").CreateFromByteArray((uint)grey.Length, grey, out buffer);
            Factory<ISoftwareBitmapStatics>("Windows.Graphics.Imaging.SoftwareBitmap").CreateCopyFromBuffer(buffer, Gray8, width, height, out bitmap);
            name = CreateString(language);
            Factory<ILanguageFactory>("Windows.Globalization.Language").CreateLanguage(name, out tag);
            Factory<IOcrEngineStatics>(Engine).TryCreateFromLanguage(tag, out var engine);
            if (engine is null) throw new InvalidOperationException("language not installed");
            engine.RecognizeAsync(bitmap, out var operation);
            var info = (IAsyncInfo)operation;
            while (true)
            {
                info.GetStatus(out var status);
                if (status == 1) break; // completed
                if (status != 0)
                {
                    info.GetErrorCode(out var error);
                    throw new InvalidOperationException($"recognition {status} 0x{error:x8}");
                }
                await Task.Delay(5, cancellation).ConfigureAwait(false);
            }
            operation.GetResults(out var result);
            return Read(result);
        }
        finally
        {
            foreach (var pointer in new[] { buffer, bitmap, tag })
                if (pointer != 0) Marshal.Release(pointer);
            if (name != 0) DeleteString(name);
        }
    }

    static OcrPage Read(IOcrResult result)
    {
        double? angle = null;
        result.GetTextAngle(out var reference);
        if (reference is not null)
        {
            reference.GetValue(out var value);
            angle = value;
        }
        result.GetLines(out var lines);
        lines.GetSize(out var count);
        var read = new List<IReadOnlyList<OcrWord>>();
        for (uint i = 0; i < count; i++)
        {
            lines.GetAt(i, out var line);
            line.GetWords(out var words);
            words.GetSize(out var size);
            var row = new List<OcrWord>();
            for (uint j = 0; j < size; j++)
            {
                words.GetAt(j, out var word);
                word.GetText(out var text);
                word.GetBoundingRect(out var box);
                row.Add(new OcrWord(TakeString(text), box.X, box.Y, box.Width, box.Height));
            }
            read.Add(row);
        }
        return new OcrPage(read, angle);
    }
}
