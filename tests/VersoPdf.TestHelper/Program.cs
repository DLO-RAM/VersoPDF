using System.Diagnostics;
using System.Text;

Console.OutputEncoding = new UTF8Encoding(false); // real qpdf writes UTF-8

// Fake qpdf for QpdfRunner tests (U-QP-*). Usage: <mode> [args]; the pid file (last arg) lets the test check the process is gone.
static void Pid(string[] a)
{
    if (a.Length > 1) File.WriteAllText(a[^1], Environment.ProcessId.ToString());
}
switch (args.Length > 0 ? args[0] : "")
{
    case "echo-args":
        Console.WriteLine(Environment.CurrentDirectory);
        foreach (var a in args.Skip(1)) Console.WriteLine(a);
        break;
    case "sleep":
        Pid(args);
        Thread.Sleep(TimeSpan.FromSeconds(double.Parse(args[1])));
        break;
    case "child": // qpdf never spawns children: under the runner's Job Object (ActiveProcessLimit = 1) this must fail
        Pid(args);
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["sleep", "60", args[^1] + ".child"]) { UseShellExecute = false });
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("spawn refused: " + e.Message);
            return 42;
        }
        Thread.Sleep(60_000);
        break;
    case "leak-stdout": // "leak-stdout <pid file>": starts a child that inherits stdout and stderr and sleeps 60 s, then exits at once
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["sleep", "60", args[^1] + ".child"]) { UseShellExecute = false });
        for (var i = 0; i < 200 && !File.Exists(args[^1] + ".child"); i++) Thread.Sleep(50);
        Pid(args);
        break;
    case "alloc": {
        var keep = new List<byte[]>();
        for (var i = 0; i < int.Parse(args[1]); i++)
        {
            var b = new byte[1 << 20];
            Array.Fill(b, (byte)1);
            keep.Add(b);
        }
        Thread.Sleep(2000);
        GC.KeepAlive(keep);
        break;
    }
    case "flood": {
        var chunk = new string('x', 1 << 20);
        for (var i = 0; i < int.Parse(args[1]); i++)
        {
            Console.Out.Write(chunk);
            Console.Error.Write(chunk);
        }
        break;
    }
    case "exit":
        Console.Error.WriteLine("simulated failure: " + args[2]);
        return unchecked((int)uint.Parse(args[1]));
    case "job-probe": // prints the Job Object this process is in (Probes.cs)
        Console.WriteLine(Probes.Job());
        break;
    case "handle-probe": // "handle-probe <event handle value>": signals that event if it was inherited (Probes.cs)
        Console.WriteLine(Probes.SignalEvent(args[1]));
        break;
    // Fake process trees for the ProcessTree self-check (E2E), all without a console (Detached.cs).
    case "tree": // fake app: "tree <respawn|spawn> <n>" starts that child, then sleeps
        Detached.StartOnly($"{args[1]} {args[2]}");
        Thread.Sleep(Timeout.Infinite);
        break;
    case "spawn": // a parent that keeps creating children: starts N sleeping children back to back
        for (var i = 0; i < int.Parse(args[1]); i++) Detached.StartOnly("hold");
        Thread.Sleep(Timeout.Infinite);
        break;
    case "respawn": // fake WebView2 browser: keeps N sleeping children, restarting each one as soon as it dies
        for (var i = 0; i < int.Parse(args[1]); i++)
        {
            new Thread(() =>
            {
                while (true) Detached.StartAndWait("hold");
            }).Start();
        }
        Thread.Sleep(Timeout.Infinite);
        break;
    case "hold":
        Thread.Sleep(Timeout.Infinite);
        break;
    // Real qpdf arguments (cleaner, page count, password check), scripted by the input PDF (FakeQpdf.cs).
    case "--decode-level=none":
    case "--show-npages":
    case "--requires-password":
        return FakeQpdf.Run(args);
}
return 0;
