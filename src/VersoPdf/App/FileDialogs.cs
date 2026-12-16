using VersoPdf.Documents;
using VersoPdf.Localization;

namespace VersoPdf.App;

public enum FileDialogPurpose { PdfOpen, PdfSave, SignatureImage, Attachment }

// What a host file dialog starts with (F13): Folder null = Windows' memory for the purpose's client GUID.
public sealed record FileDialogRequest(FileDialogPurpose Purpose, string? Folder, string? FileName);

// Folders and names of the host dialogs, computed from the document (F13). Pure: the caller drops a folder that does not exist.
public static class FileDialogs
{
    // Windows keeps one "last folder" per client GUID: never change these values. Open and save share the "last PDF folder".
    static readonly Guid s_pdf = new("39bc882d-aa7a-4180-a736-be4448f4e91c");
    static readonly Guid s_signatureImage = new("29e27df7-63d9-4e7b-9544-205a14d1112a");
    static readonly Guid s_attachment = new("b9f1c4ec-18eb-4c1d-9312-f61931a670fa");

    public static Guid ClientGuid(FileDialogPurpose purpose) => purpose switch
    {
        FileDialogPurpose.SignatureImage => s_signatureImage,
        FileDialogPurpose.Attachment => s_attachment,
        _ => s_pdf,
    };

    // The document's folder, or Documents for an attachment opened from a mail: its temporary folder is no place to save (F5).
    static string? FolderOf(string documentPath) => MailAttachments.IsTemporaryCopy(documentPath)
        ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        : Path.GetDirectoryName(documentPath);

    // The active document's folder; without one, Windows' last PDF folder.
    public static FileDialogRequest Open(string? activeDocumentPath) =>
        new(FileDialogPurpose.PdfOpen, activeDocumentPath is null ? null : FolderOf(activeDocumentPath), null);

    public static FileDialogRequest SaveAs(string documentPath) =>
        new(FileDialogPurpose.PdfSave, FolderOf(documentPath), Path.GetFileName(documentPath));

    public static FileDialogRequest Flatten(string documentPath) =>
        new(FileDialogPurpose.PdfSave, FolderOf(documentPath), Strings.Format(Strings.FlattenSuggestedName, Path.GetFileNameWithoutExtension(documentPath)));

    // F21: "Export selected…" — the document's folder, "<name> (pages).pdf".
    public static FileDialogRequest ExportPages(string documentPath) =>
        new(FileDialogPurpose.PdfSave, FolderOf(documentPath), Strings.Format(Strings.ExportPagesFileName, Path.GetFileNameWithoutExtension(documentPath)));

    // Its own folder memory: choosing an image never moves the PDF dialogs.
    public static FileDialogRequest SignatureImage() => new(FileDialogPurpose.SignatureImage, null, null);

    public static FileDialogRequest Attachment(string suggestedName) => new(FileDialogPurpose.Attachment, null, suggestedName);
}
