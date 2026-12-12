using System.Runtime.InteropServices;
using VersoPdf.Resilience;

namespace VersoPdf.Signatures;

// F19: IFileOperation, the documented shell API (SHFileOperation is deprecated). Windows warns before destroying a file
// that cannot go to the Recycle Bin (FOF_WANTNUKEWARNING): never a silent permanent delete. Runs on an STA thread.
// owner: the window that owns the warning Windows may show (read on the calling thread).
public sealed partial class ShellRecycleBin(Func<IntPtr>? owner = null) : IRecycleBin
{
    const uint FofSilent = 0x0004;
    const uint FofNoConfirmation = 0x0010;
    const uint FofAllowUndo = 0x0040;
    const uint FofNoErrorUi = 0x0400;
    const uint FofWantNukeWarning = 0x4000;
    const uint FofxRecycleOnDelete = 0x0008_0000;
    static readonly Guid s_fileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    static readonly Guid s_shellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public bool Send(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var window = owner?.Invoke() ?? IntPtr.Zero;
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return SendHere(path, window);
        var sent = false;
        var thread = new Thread(() => sent = SendHere(path, window));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return sent;
    }

    static bool SendHere(string path, IntPtr window)
    {
        object? operation = null;
        object? item = null;
        try
        {
            var type = Type.GetTypeFromCLSID(s_fileOperation, throwOnError: true)!;
            operation = Activator.CreateInstance(type)!;
            var fileOperation = (IFileOperation)operation;
            fileOperation.SetOperationFlags(FofAllowUndo | FofxRecycleOnDelete | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning);
            if (window != IntPtr.Zero) fileOperation.SetOwnerWindow(window);
            var hr = SHCreateItemFromParsingName(path, IntPtr.Zero, s_shellItem, out var pointer);
            if (hr < 0) return false;
            try
            {
                item = Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
            fileOperation.DeleteItem((IShellItem)item, IntPtr.Zero);
            fileOperation.PerformOperations();
            return !fileOperation.GetAnyOperationsAborted();
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or TypeLoadException or UnauthorizedAccessException)
        {
            Log.Write("recycle bin: " + e.GetType().Name + " " + e.HResult.ToString("x8", System.Globalization.CultureInfo.InvariantCulture));
            return false;
        }
        finally
        {
            if (item is not null) Marshal.FinalReleaseComObject(item);
            if (operation is not null) Marshal.FinalReleaseComObject(operation);
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid riid, out IntPtr item);

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
    }

    // Methods in vtable order (ShObjIdl_core.h); only the ones used here are called.
    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        void MoveItems(IntPtr items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string copyName, IntPtr sink);
        void CopyItems(IntPtr items, IShellItem destination);
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, IntPtr sink);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool GetAnyOperationsAborted();
    }
}
