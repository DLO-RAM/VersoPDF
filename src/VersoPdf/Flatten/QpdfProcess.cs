using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VersoPdf.Flatten;

// qpdf created by CreateProcessW inside its Job Object (S5): PROC_THREAD_ATTRIBUTE_JOB_LIST puts it in the job before its first
// instruction, PROC_THREAD_ATTRIBUTE_HANDLE_LIST limits what it inherits to its three standard handles. No shell, no console window,
// the environment of this process; stdin is a pipe that holds the given input (none by default), stdout and stderr are pipes read by
// the runner.
internal sealed partial class QpdfProcess : IDisposable
{
    const uint ExtendedStartupInfoPresent = 0x00080000;
    const uint CreateNoWindow = 0x08000000;
    const int UseStdHandles = 0x00000100;
    public const int MaxInputBytes = 4096; // what the pipe holds: written at once, whatever the child does
    const uint HandleFlagInherit = 0x1;
    const int ErrorInsufficientBuffer = 122;
    static readonly IntPtr HandleListAttribute = 0x20002; // PROC_THREAD_ATTRIBUTE_HANDLE_LIST
    static readonly IntPtr JobListAttribute = 0x2000D;    // PROC_THREAD_ATTRIBUTE_JOB_LIST

    QpdfProcess(SafeProcessHandle handle, FileStream output, FileStream error)
    {
        Handle = handle;
        Output = output;
        Error = error;
        Exited = new ExitWaitHandle(handle);
    }

    public SafeProcessHandle Handle { get; }
    public FileStream Output { get; }
    public FileStream Error { get; }
    public WaitHandle Exited { get; }

    public uint ExitCode => GetExitCodeProcess(Handle, out var code) ? code : throw new Win32Exception(Marshal.GetLastPInvokeError());

    public bool Terminate(uint exitCode) => TerminateProcess(Handle, exitCode);

    public void Dispose()
    {
        Exited.Dispose();
        Output.Dispose();
        Error.Dispose();
        Handle.Dispose();
    }

    // Throws Win32Exception if qpdf could not be created in the job: then it never ran.
    // input: written before this returns.
    public static QpdfProcess Start(string exe, IReadOnlyList<string> args, string workingDirectory, SafeHandle job, byte[]? input = null)
    {
        if (input?.Length > MaxInputBytes) throw new ArgumentException("input too long", nameof(input));
        var commandLine = (CommandLine(exe, args) + "\0").ToCharArray();
        SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null, errorRead = null, errorWrite = null;
        IntPtr attributes = IntPtr.Zero, handleList = IntPtr.Zero, jobList = IntPtr.Zero;
        var initialized = false;
        var referenced = new List<SafeHandle>();
        SafeProcessHandle? process = null;
        try
        {
            (inputRead, inputWrite) = Pipe(inheritRead: true);
            if (input is { Length: > 0 }) RandomAccess.Write(inputWrite, input, 0);
            (outputRead, outputWrite) = Pipe(inheritRead: false);
            (errorRead, errorWrite) = Pipe(inheritRead: false);
            SafeHandle[] inherited = [inputRead, outputWrite, errorWrite];
            foreach (var h in inherited.Append(job))
            {
                var added = false;
                h.DangerousAddRef(ref added);
                referenced.Add(h);
            }

            nint size = 0;
            if (InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size) || Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            initialized = true;

            handleList = Marshal.AllocHGlobal(IntPtr.Size * inherited.Length);
            for (var i = 0; i < inherited.Length; i++) Marshal.WriteIntPtr(handleList, i * IntPtr.Size, inherited[i].DangerousGetHandle());
            if (!UpdateProcThreadAttribute(attributes, 0, HandleListAttribute, handleList, IntPtr.Size * inherited.Length, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            jobList = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(jobList, job.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(attributes, 0, JobListAttribute, jobList, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            var startup = new StartupInfoEx
            {
                Size = Marshal.SizeOf<StartupInfoEx>(),
                Flags = UseStdHandles,
                StdInput = inputRead.DangerousGetHandle(),
                StdOutput = outputWrite.DangerousGetHandle(),
                StdError = errorWrite.DangerousGetHandle(),
                AttributeList = attributes,
            };
            var directory = string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory;
            if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, true, ExtendedStartupInfoPresent | CreateNoWindow, IntPtr.Zero, directory, ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            process = new SafeProcessHandle(info.Process, ownsHandle: true);
            CloseHandle(info.Thread);

            var started = new QpdfProcess(process, new FileStream(outputRead, FileAccess.Read, 4096, isAsync: false), new FileStream(errorRead, FileAccess.Read, 4096, isAsync: false));
            process = null;
            outputRead = null;
            errorRead = null;
            return started;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            if (handleList != IntPtr.Zero) Marshal.FreeHGlobal(handleList);
            if (jobList != IntPtr.Zero) Marshal.FreeHGlobal(jobList);
            foreach (var h in referenced) h.DangerousRelease();
            // The child holds its own copies; closing the write end of stdin ends its input.
            inputRead?.Dispose();
            inputWrite?.Dispose();
            outputWrite?.Dispose();
            errorWrite?.Dispose();
            outputRead?.Dispose();
            errorRead?.Dispose();
            process?.Dispose();
        }
    }

    // The quoted exe followed by each argument quoted by the rules of CommandLineToArgvW and the C runtime, so that qpdf
    // receives exactly this list (backslashes doubled only before a quote, quotes escaped).
    internal static string CommandLine(string exe, IReadOnlyList<string> args)
    {
        if (exe.Contains('"', StringComparison.Ordinal)) throw new ArgumentException("quote in the executable path", nameof(exe));
        var line = new StringBuilder().Append('"').Append(exe).Append('"');
        foreach (var a in args)
        {
            ArgumentNullException.ThrowIfNull(a, nameof(args));
            if (a.Contains('\0', StringComparison.Ordinal)) throw new ArgumentException("NUL in an argument", nameof(args));
            line.Append(' ');
            AppendQuoted(line, a);
        }
        return line.ToString();
    }

    static void AppendQuoted(StringBuilder line, string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            line.Append(arg);
            return;
        }
        line.Append('"');
        var i = 0;
        while (i < arg.Length)
        {
            var c = arg[i++];
            if (c == '\\')
            {
                var backslashes = 1;
                while (i < arg.Length && arg[i] == '\\')
                {
                    i++;
                    backslashes++;
                }
                if (i == arg.Length)
                {
                    line.Append('\\', backslashes * 2);
                }
                else if (arg[i] == '"')
                {
                    line.Append('\\', backslashes * 2 + 1).Append('"');
                    i++;
                }
                else
                {
                    line.Append('\\', backslashes);
                }
            }
            else if (c == '"')
            {
                line.Append('\\').Append('"');
            }
            else
            {
                line.Append(c);
            }
        }
        line.Append('"');
    }

    // Both ends are created non-inheritable; only the child's end is made inheritable, and only the handle list passes it on.
    static (SafeFileHandle Read, SafeFileHandle Write) Pipe(bool inheritRead)
    {
        if (!CreatePipe(out var read, out var write, IntPtr.Zero, MaxInputBytes))
        {
            var error = Marshal.GetLastPInvokeError();
            read.Dispose();
            write.Dispose();
            throw new Win32Exception(error);
        }
        if (!SetHandleInformation(inheritRead ? read : write, HandleFlagInherit, HandleFlagInherit))
        {
            var error = Marshal.GetLastPInvokeError();
            read.Dispose();
            write.Dispose();
            throw new Win32Exception(error);
        }
        return (read, write);
    }

    sealed class ExitWaitHandle : WaitHandle
    {
        // Does not own the handle: the process handle outlives it (Dispose order).
        public ExitWaitHandle(SafeProcessHandle process) => SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfoEx
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(SafeHandle handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, nint size, IntPtr previousValue, IntPtr returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(IntPtr list);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string applicationName, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory,
        ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process, uint exitCode);
}
