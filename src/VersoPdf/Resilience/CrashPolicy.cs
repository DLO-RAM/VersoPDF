namespace VersoPdf.Resilience;

// Mirrors CoreWebView2ProcessFailedKind / Reason so the policy stays pure and testable.
public enum ProcessFailureKind
{
    BrowserProcessExited, RenderProcessExited, RenderProcessUnresponsive, FrameRenderProcessExited, UtilityProcessExited,
    SandboxHelperProcessExited, GpuProcessExited, PpapiPluginProcessExited, PpapiBrokerProcessExited, UnknownProcessExited,
}

public enum ProcessFailureReason { Unexpected, Unresponsive, Terminated, Crashed, LaunchFailed, OutOfMemory, ProfileDeleted }

public enum CrashAction { LogOnly, ReloadTab, ShowErrorPanel, ShowUnresponsiveBanner, RecreateEnvironmentAndReloadAll, GiveUp }

public enum CrashMessage { Generic, OutOfMemory, LaunchFailed }

// Now: the clock. RenderCrashes and Recreations: earlier events (the current one excluded).
// ConsecutiveUnresponsive: count including the current event.
public sealed record CrashHistory(DateTimeOffset Now, IReadOnlyList<DateTimeOffset> RenderCrashes, int ConsecutiveUnresponsive,
    IReadOnlyList<DateTimeOffset> Recreations, bool Dirty);

public sealed record CrashDecision(CrashAction Action, bool UnsavedChangesLost, CrashMessage Message);

// What to do after a WebView2 process failure, as a pure table (U-CR-*).
public static class CrashPolicy
{
    public static readonly TimeSpan RenderCrashWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RecreationWindow = TimeSpan.FromMinutes(5);
    public const int MaxRecreations = 2;

    public static CrashDecision Decide(ProcessFailureKind kind, ProcessFailureReason reason, CrashHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var action = kind switch
        {
            ProcessFailureKind.RenderProcessExited or ProcessFailureKind.FrameRenderProcessExited =>
                history.RenderCrashes.Any(t => history.Now - t < RenderCrashWindow) ? CrashAction.ShowErrorPanel : CrashAction.ReloadTab,
            ProcessFailureKind.RenderProcessUnresponsive =>
                history.ConsecutiveUnresponsive >= 2 ? CrashAction.ShowUnresponsiveBanner : CrashAction.LogOnly,
            ProcessFailureKind.BrowserProcessExited =>
                history.Recreations.Count(t => history.Now - t < RecreationWindow) >= MaxRecreations ? CrashAction.GiveUp : CrashAction.RecreateEnvironmentAndReloadAll,
            _ => CrashAction.LogOnly,
        };
        var lost = history.Dirty && action is CrashAction.ReloadTab or CrashAction.ShowErrorPanel or CrashAction.RecreateEnvironmentAndReloadAll or CrashAction.GiveUp;
        var message = reason switch
        {
            ProcessFailureReason.OutOfMemory => CrashMessage.OutOfMemory,
            ProcessFailureReason.LaunchFailed => CrashMessage.LaunchFailed,
            _ => CrashMessage.Generic,
        };
        return new CrashDecision(action, lost, message);
    }
}
