using System.Diagnostics;
using System.Security.Principal;

namespace VersoPdf.Instance;

// Per user, per session, per elevation (and per test scope): F1. Pipe names are machine-wide, hence the SID.
public sealed record InstanceNames(string MutexName, string PipeName)
{
    public static InstanceNames Create(string? scope, bool elevated)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var sid = identity.User!.Value;
        var session = process.SessionId;
        var suffix = $"{sid}.{session}.{(elevated ? 'a' : 'u')}" + (string.IsNullOrEmpty(scope) ? "" : "." + scope);
        return new InstanceNames(Product.MutexPrefix + suffix, Product.PipePrefix + suffix);
    }

    public static InstanceNames ForCurrentProcess(string? scope) => Create(scope, Environment.IsPrivilegedProcess);
}
