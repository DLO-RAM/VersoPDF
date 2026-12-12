using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Fake qpdf called with real qpdf arguments, scripted by the PDF it is given: comment lines "%fake-qpdf key=value ..." in the
// first 64 KiB of its input. Keys: sleep-ms (every run waits that long first), pages (printed by --show-npages),
// output-bytes (the rewrite of the cleaner is extended to that size, sparse, still ending with %%EOF).
// Copied next to the app as qpdf.exe (--qpdf-dir), or given to QpdfRunner directly.
static class FakeQpdf
{
    const int ScanBytes = 64 << 10;

    public static int Run(string[] args)
    {
        var input = args[0] switch
        {
            "--decode-level=none" => args[^2],
            _ => args[^1],
        };
        var directives = Directives(input);
        if (directives.TryGetValue("sleep-ms", out var sleep)) Thread.Sleep(int.Parse(sleep, System.Globalization.CultureInfo.InvariantCulture));
        switch (args[0])
        {
            case "--decode-level=none": // the cleaner's rewrite: <options> <in> <out>
                File.Copy(args[^2], args[^1], overwrite: true);
                if (directives.TryGetValue("output-bytes", out var size)) Extend(args[^1], long.Parse(size, System.Globalization.CultureInfo.InvariantCulture));
                return 0;
            case "--show-npages":
                Console.WriteLine(directives.TryGetValue("pages", out var pages) ? pages : "1");
                return 0;
            case "--requires-password":
                return 2; // not encrypted
            default:
                return 2;
        }
    }

    static Dictionary<string, string> Directives(string path)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return found;
        var head = new byte[ScanBytes];
        int read;
        using (var stream = File.OpenRead(path))
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        foreach (var line in Encoding.Latin1.GetString(head, 0, read).Split('\n'))
        {
            if (!line.StartsWith("%fake-qpdf ", StringComparison.Ordinal)) continue;
            foreach (var pair in line["%fake-qpdf ".Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0) found[pair[..eq]] = pair[(eq + 1)..];
            }
        }
        return found;
    }

    // Sparse: a file of more than 1 GiB without writing (or allocating) its zeros.
    static void Extend(string path, long size)
    {
        var tail = Encoding.ASCII.GetBytes("\n%%EOF\n");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (!DeviceIoControl(stream.SafeFileHandle, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new IOException("FSCTL_SET_SPARSE failed: " + Marshal.GetLastWin32Error());
        stream.SetLength(size);
        stream.Position = size - tail.Length;
        stream.Write(tail);
    }

    const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, int inSize, IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);
}
