using VersoPdf.Localization;
using VersoPdf.Resilience;
using VersoPdf.Signatures;

namespace VersoPdf.App;

public sealed partial class MainForm
{
    // F32: a signature drawn or typed in the application (IUserPrompt: the real dialog, or the test prompt), saved as a PNG in the
    // signatures folder; the Sign menu lists it at once.
    public void CreateSignature()
    {
        if (_options.Prompt.AskNewSignature(this, SignatureDrawing.HandwritingFonts()) is not { } draft) return;
        if (Signatures.Save(draft.Png, draft.Name) is null) _options.Prompt.ShowInfo(this, "signatureSaveFailed", Strings.SignatureSaveFailed, "saveFailed");
        Ui.Run(RefreshSignaturesAsync);
    }

    // F7, F32: no signature yet: the message offers to create one (kind noSignatures).
    void OfferToCreateSignature()
    {
        if (_options.Prompt.ConfirmContinue(this, "noSignatures", Strings.NoSignatures, Strings.SignatureCreate)) CreateSignature();
    }
}
