namespace VersoPdf.Signatures;

// F19: the default signature the Sign button inserts in one click.
public static class SignatureMenu
{
    // The saved file if listed (any case); else the only signature; else none. The saved name is never cleared here.
    public static SignatureImage? EffectiveDefault(IReadOnlyList<SignatureImage> signatures, string? savedFile)
    {
        ArgumentNullException.ThrowIfNull(signatures);
        if (savedFile is not null && signatures.FirstOrDefault(s => string.Equals(s.DisplayName, savedFile, StringComparison.OrdinalIgnoreCase)) is { } saved)
            return saved;
        return signatures.Count == 1 ? signatures[0] : null;
    }

    // A saved default as read from settings.json: a bare file name of 1..255 characters, .png/.jpg/.jpeg, no invalid character.
    public static bool IsValidSavedName(string? value) =>
        value is { Length: >= 1 and <= 255 }
        && Path.GetFileName(value) == value
        && Path.GetExtension(value).ToUpperInvariant() is ".PNG" or ".JPG" or ".JPEG"
        && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}
