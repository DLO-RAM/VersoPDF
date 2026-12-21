using System.Buffers.Binary;
using System.Security.Cryptography;

namespace VersoPdf.Signatures;

// DisplayName: the file name, the technical key (settings, test state). Label: what menus show (F19), the name without extension,
// with the extension in parentheses when two files share it ("Marie (png)").
public sealed record SignatureImage(string Id, string DisplayName)
{
    public string Label { get; init; } = Path.GetFileNameWithoutExtension(DisplayName);
}

public sealed record SignatureData(byte[] Bytes, string ContentType);

public enum RenameOutcome
{
    Renamed,
    Taken,
    Missing,
    Failed,
}

// Sends a file to the Recycle Bin (F19); false when it was not sent. Replaced by a recorder in test mode.
public interface IRecycleBin
{
    bool Send(string path);
}

// The user's signature images (F7): real PNG/JPEG of 5 MiB at most. The page only ever sees opaque ids.
public sealed class SignatureStore(string directory, IRecycleBin? recycleBin = null)
{
    public const long MaxBytes = 5 << 20;
    const int ErrorFileExists = unchecked((int)0x80070050);
    const int ErrorAlreadyExists = unchecked((int)0x800700B7);
    readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal); // id -> full path, for the session
    readonly Lock _lock = new();

    public string Directory { get; } = directory;

    public IReadOnlyList<SignatureImage> List()
    {
        string[] files;
        try
        {
            files = System.IO.Directory.GetFiles(Directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        List<SignatureImage> list;
        lock (_lock)
        {
            list = files.Where(f => Read(f, headOnly: true) is not null).Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => new SignatureImage(IdOf(f), Path.GetFileName(f))).ToList();
        }
        return [.. list.Select(s => WithLabel(s, list))];
    }

    // Two files with the same name without extension (copied by hand): each label names its extension.
    static SignatureImage WithLabel(SignatureImage image, List<SignatureImage> all)
    {
        var stem = Path.GetFileNameWithoutExtension(image.DisplayName);
        var shared = all.Count(s => string.Equals(Path.GetFileNameWithoutExtension(s.DisplayName), stem, StringComparison.OrdinalIgnoreCase)) > 1;
        return shared ? image with { Label = stem + " (" + Path.GetExtension(image.DisplayName).TrimStart('.').ToLowerInvariant() + ")" } : image;
    }

    string IdOf(string path)
    {
        foreach (var (id, known) in _ids)
        {
            if (string.Equals(known, path, StringComparison.OrdinalIgnoreCase)) return id;
        }
        return NewId(path);
    }

    public SignatureData? TryGet(string id)
    {
        lock (_lock) return _ids.TryGetValue(id, out var path) ? Read(path) : null;
    }

    // The full path behind an id, or null.
    public string? PathOf(string id)
    {
        lock (_lock) return _ids.TryGetValue(id, out var path) ? path : null;
    }

    // F19: newName without extension (validated by SignatureNames), the extension kept, never overwriting; the id keeps pointing
    // at the file.
    public RenameOutcome Rename(string id, string newName)
    {
        ArgumentNullException.ThrowIfNull(newName);
        if (PathOf(id) is not { } path) return RenameOutcome.Missing;
        var newFileName = SignatureNames.FileName(newName, path);
        if (newName.Length == 0 || Path.GetFileName(newFileName) != newFileName) return RenameOutcome.Failed;
        var target = Path.Combine(Path.GetDirectoryName(path) ?? Directory, newFileName);
        try
        {
            if (!File.Exists(path)) return RenameOutcome.Missing;
            // A change of case alone is the same file: File.Move renames it in place.
            File.Move(path, target, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (e.HResult is ErrorFileExists or ErrorAlreadyExists) return RenameOutcome.Taken;
            if (e is FileNotFoundException or DirectoryNotFoundException) return RenameOutcome.Missing;
            return RenameOutcome.Failed;
        }
        lock (_lock) _ids[id] = target;
        return RenameOutcome.Renamed;
    }

    // F19: to the Recycle Bin, never destroyed silently (ShellRecycleBin); the id is forgotten once the file is gone.
    // False: unknown id, file already gone, or the Recycle Bin did not take it.
    public bool Delete(string id)
    {
        if (PathOf(id) is not { } path || !File.Exists(path)) return false;
        if (recycleBin is null || !recycleBin.Send(path) || File.Exists(path)) return false;
        lock (_lock) _ids.Remove(id);
        return true;
    }

    // Copies a valid image into the folder under a free name; the source is only read. Null: not a valid image.
    public SignatureImage? Import(string source) =>
        Read(source) is { } data ? Write(data.Bytes, Path.GetFileNameWithoutExtension(source), Path.GetExtension(source)) : null;

    // F32: a PNG made in the application, under its name, or "name (2)" and so on when taken (never over a file). Null: not a PNG,
    // too large, a name Windows refuses (SignatureNames.ValidateNew), or not written.
    public SignatureImage? Save(byte[] png, string name)
    {
        ArgumentNullException.ThrowIfNull(png);
        ArgumentNullException.ThrowIfNull(name);
        if (png is not [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] || png.Length > MaxBytes) return null;
        if (SignatureNames.ValidateNew(name, Directory) != SignatureNameCheck.Ok) return null;
        return Write(png, name, ".png");
    }

    // The bytes under the first free name stem.ext, stem (2).ext...; no partial file left behind.
    SignatureImage? Write(byte[] bytes, string stem, string ext)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        for (var i = 1; i < 1000; i++)
        {
            var target = Path.Combine(Directory, i == 1 ? stem + ext : $"{stem} ({i}){ext}");
            FileStream fs;
            try
            {
                fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (e.HResult == ErrorFileExists) continue;
                return null;
            } // FILE_EXISTS: next name
            try
            {
                using (fs) fs.Write(bytes);
            }
            catch (IOException)
            {
                try
                {
                    File.Delete(target);
                }
                catch (IOException) { }
                return null;
            } // no partial image left behind
            return List().FirstOrDefault(s => s.DisplayName == Path.GetFileName(target));
        }
        return null;
    }

    string NewId(string path)
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        _ids[id] = path;
        return id;
    }

    // The type comes from the first bytes, never from the name; the host does not decode the image (the renderer does).
    // headOnly: the first 8 bytes are enough to list it (the bytes returned are then those 8).
    static SignatureData? Read(string path, bool headOnly = false)
    {
        if (Path.GetExtension(path).ToUpperInvariant() is not (".PNG" or ".JPG" or ".JPEG")) return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes) return null;
            byte[] bytes;
            if (headOnly)
            {
                using var fs = File.OpenRead(path);
                bytes = new byte[Math.Min(8, info.Length)];
                fs.ReadExactly(bytes);
            }
            else
                bytes = File.ReadAllBytes(path);
            return bytes switch
            {
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => new(bytes, "image/png"),
                [0xFF, 0xD8, 0xFF, ..] => new(bytes, "image/jpeg"),
                _ => null,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

// Default size of an inserted signature (F7): 5 cm wide, at most 3 cm high, proportions kept. Points.
public static class SignatureSize
{
    public const double WidthPt = 50 / 25.4 * 72, MaxHeightPt = 30 / 25.4 * 72;

    public static (double Width, double Height) Default(int pixelWidth, int pixelHeight)
    {
        var h = WidthPt * pixelHeight / pixelWidth;
        return h <= MaxHeightPt ? (WidthPt, h) : (MaxHeightPt * pixelWidth / pixelHeight, MaxHeightPt);
    }

    // Pixel size from the PNG IHDR or a JPEG SOF segment (headers only, no decoding); null when absent or zero.
    public static (int Width, int Height)? Of(byte[] b)
    {
        ArgumentNullException.ThrowIfNull(b);
        (int, int)? Valid(int w, int h) => w > 0 && h > 0 ? (w, h) : null;
        if (b is [0x89, 0x50, ..] && b.Length >= 24) return Valid(BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(20)));
        for (var i = 2; i + 9 < b.Length && b[i] == 0xFF; i += 2 + BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2)))
            if (b[i + 1] is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return Valid(BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 7)), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 5)));
        return null;
    }
}
