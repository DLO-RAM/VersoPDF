namespace VersoPdf.Documents;

// F5: a PDF opened from a mail is a copy in the mail client's temporary folder. Saved there, a change never reaches the mail and is
// deleted with the folder, so Save asks for a place. Decided on the path alone: no disk access.
public static class MailAttachments
{
    // Classic Outlook (its folder since Windows 8, then the older one) and the new Outlook, under the user's local data folder.
    static readonly string[] s_folders = [@"\INetCache\Content.Outlook\", @"\Temporary Internet Files\Content.Outlook\", @"\Microsoft\Olk\Attachments\"];

    public static bool IsTemporaryCopy(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return s_folders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase));
    }
}
