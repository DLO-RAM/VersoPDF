using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace VersoPdf.Ocr;

// Windows.Media.Ocr, the text recognition of Windows, called through its binary interfaces (fixed since Windows 10). The .NET projection of the Windows
// SDK would add 25 MB and another target framework for five classes. Nothing here parses a file: the engine gets raw grey pixels.
// Objects only passed on (bitmap, buffer, language) stay raw pointers. The identifiers of generic interfaces are computed from their arguments.
internal static partial class WindowsOcrInterop
{
    internal const int Gray8 = 62; // BitmapPixelFormat

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [GeneratedComInterface]
    [Guid("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90")]
    internal partial interface IInspectable
    {
        void GetIids(out uint count, out nint iids);
        void GetRuntimeClassName(out nint name);
        void GetTrustLevel(out int level);
    }

    [GeneratedComInterface]
    [Guid("5bffa85a-3384-3540-9940-699120d428a8")]
    internal partial interface IOcrEngineStatics : IInspectable
    {
        void GetMaxImageDimension(out uint value);
        void GetAvailableRecognizerLanguages(out ILanguages languages);
        void IsLanguageSupported(nint language, out byte supported);
        void TryCreateFromLanguage(nint language, out IOcrEngine? engine);
        void TryCreateFromUserProfileLanguages(out IOcrEngine? engine);
    }

    [GeneratedComInterface]
    [Guid("5a14bc41-5b76-3140-b680-8825562683ac")]
    internal partial interface IOcrEngine : IInspectable
    {
        void RecognizeAsync(nint bitmap, out IOcrOperation operation);
        void GetRecognizerLanguage(out nint language);
    }

    [GeneratedComInterface]
    [Guid("c7d7118e-ae36-59c0-ac76-7badee711c8b")] // IAsyncOperation<OcrResult>
    internal partial interface IOcrOperation : IInspectable
    {
        void SetCompleted(nint handler);
        void GetCompleted(out nint handler);
        void GetResults(out IOcrResult result);
    }

    [GeneratedComInterface]
    [Guid("00000036-0000-0000-c000-000000000046")]
    internal partial interface IAsyncInfo : IInspectable
    {
        void GetId(out uint id);
        void GetStatus(out int status);
        void GetErrorCode(out int hresult);
        void Cancel();
        void Close();
    }

    [GeneratedComInterface]
    [Guid("9bd235b2-175b-3d6a-92e2-388c206e2f63")]
    internal partial interface IOcrResult : IInspectable
    {
        void GetLines(out ILines lines);
        void GetTextAngle(out IDoubleReference? angle);
        void GetText(out nint text);
    }

    [GeneratedComInterface]
    [Guid("0043a16f-e31f-3a24-899c-d444bd088124")]
    internal partial interface IOcrLine : IInspectable
    {
        void GetWords(out IWords words);
        void GetText(out nint text);
    }

    [GeneratedComInterface]
    [Guid("3c2a477a-5cd9-3525-ba2a-23d1e0a68a1d")]
    internal partial interface IOcrWord : IInspectable
    {
        void GetBoundingRect(out Rect rect);
        void GetText(out nint text);
    }

    [GeneratedComInterface]
    [Guid("60c76eac-8875-5ddb-a19b-65a3936279ea")] // IVectorView<OcrLine>
    internal partial interface ILines : IInspectable
    {
        void GetAt(uint index, out IOcrLine line);
        void GetSize(out uint size);
    }

    [GeneratedComInterface]
    [Guid("805a60c7-df4f-527c-86b2-e29e439a83d2")] // IVectorView<OcrWord>
    internal partial interface IWords : IInspectable
    {
        void GetAt(uint index, out IOcrWord word);
        void GetSize(out uint size);
    }

    [GeneratedComInterface]
    [Guid("144b0f3d-2d59-5dd2-b012-908ec3e06435")] // IVectorView<Language>
    internal partial interface ILanguages : IInspectable
    {
        void GetAt(uint index, out ILanguage language);
        void GetSize(out uint size);
    }

    [GeneratedComInterface]
    [Guid("2f2d6c29-5473-5f3e-92e7-96572bb990e2")] // IReference<Double>
    internal partial interface IDoubleReference : IInspectable
    {
        void GetValue(out double value);
    }

    [GeneratedComInterface]
    [Guid("ea79a752-f7c2-4265-b1bd-c4dec4e4f080")]
    internal partial interface ILanguage : IInspectable
    {
        void GetLanguageTag(out nint tag);
    }

    [GeneratedComInterface]
    [Guid("9b0252ac-0c27-44f8-b792-9793fb66c63e")]
    internal partial interface ILanguageFactory : IInspectable
    {
        void CreateLanguage(nint tag, out nint language);
    }

    [GeneratedComInterface]
    [Guid("320b7e22-3cb0-4cdf-8663-1d28910065eb")]
    internal partial interface ICryptographicBufferStatics : IInspectable
    {
        void Compare(nint a, nint b, out byte equal);
        void GenerateRandom(uint length, out nint buffer);
        void GenerateRandomNumber(out uint value);
        void CreateFromByteArray(uint length, [MarshalUsing(CountElementName = nameof(length))] byte[] value, out nint buffer);
    }

    [GeneratedComInterface]
    [Guid("df0385db-672f-4a9d-806e-c2442f343e86")]
    internal partial interface ISoftwareBitmapStatics : IInspectable
    {
        void Copy(nint source, out nint bitmap);
        void Convert(nint source, int format, out nint bitmap);
        void ConvertWithAlpha(nint source, int format, int alpha, out nint bitmap);
        void CreateCopyFromBuffer(nint buffer, int format, int width, int height, out nint bitmap);
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string text, int length, out nint value);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint value);

    [LibraryImport("combase.dll")]
    private static partial nint WindowsGetStringRawBuffer(nint value, out uint length);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint className, in Guid iid, out nint factory);

    static readonly StrategyBasedComWrappers s_wrappers = new();

    internal static T Factory<T>(string className) where T : class
    {
        var name = CreateString(className);
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, typeof(T).GUID, out var pointer));
            try
            {
                return (T)s_wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.None);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }
        finally
        {
            DeleteString(name);
        }
    }

    internal static nint CreateString(string text)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(text, text.Length, out var value));
        return value;
    }

    internal static void DeleteString(nint value) => _ = WindowsDeleteString(value);

    // Reads the string and frees it.
    internal static string TakeString(nint value)
    {
        try
        {
            var text = WindowsGetStringRawBuffer(value, out var length);
            return length == 0 ? "" : Marshal.PtrToStringUni(text, (int)length);
        }
        finally
        {
            DeleteString(value);
        }
    }
}
