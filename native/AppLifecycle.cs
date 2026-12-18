using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace NexusRelay;

public static partial class AppLifecycle
{
    // Processes found for an app, disposed together.
    private sealed class ProcessList : List<Process>, IDisposable
    {
        public void Dispose() { foreach (var process in this) process.Dispose(); }
    }
    public static bool Busy(string app)
        => Activity(app)["status"]?.ToString() != "idle";
    public static JsonObject Activity(string app)
    {
        try
        {
            if (app == "codex")
            {
                if (!File.Exists(Path.Join(AppSessions.CodexHome, "state_5.sqlite"))) return AppTransport.Result("unknown", "Codex activity database unavailable");
                // Subagents run inside their parent's turn and `codex exec` runs outside the app: only open app chats count.
                // A blank chat (no first message, no tokens) never ran a turn: 2026-12-01, one left open since 06/11 without a journal
                // kept Codex "unknown" and every wake was deferred.
                foreach (var chat in AppSessions.CodexChats().Where(c => !c.Archived && !c.Child && !c.Headless && c.Started))
                {
                    if (AppSessions.CodexJournal(chat.Path) is not string journal) return AppTransport.Result("unknown", "An open Codex chat has no readable turn journal");
                    var turn = AppSessions.CodexTurn(journal);
                    if (!turn.Finished) return AppTransport.Result(turn.At is null ? "unknown" : "working", "An open Codex turn has no durable completion; its age does not establish idleness");
                }
                return AppTransport.Result("idle", "All open Codex turns have durable completion records");
            }
            string conversations = Path.Join(RelayPaths.GeminiHome(), "antigravity", "conversations");
            if (!Directory.Exists(conversations)) return AppTransport.Result("unknown", "Antigravity conversation inventory unavailable");
            double now = Reservations.Now();
            foreach (string id in Directory.EnumerateFiles(conversations, "*.db").Select(file => Path.GetFileNameWithoutExtension(file)).Where(id => RelayPaths.IsConversationId(id) && RelayPaths.ConversationAlive(id)))
            {
                var turn = AppSessions.AntigravityError(id) ?? AppSessions.AntigravityTurn(id);
                if (!turn.Finished && !Abandoned(turn, now)) return AppTransport.Result(turn.At is null ? "unknown" : "working", "An Antigravity conversation has no durable completion; old timestamps do not establish idleness");
            }
            return AppTransport.Result("idle", "All live Antigravity conversations have durable completion records or were abandoned long ago");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RelayError) { return AppTransport.Result("unknown", e.Message); }
    }
    /// <summary>
    /// A step still running (a long command, an approval waiting for Julien) keeps its turn busy whatever its age. But a
    /// last step that is itself over (DONE, ERROR) is followed by the next one within seconds: with nothing after it for
    /// 30 minutes (the delay after which the sidecar also gives up a stalled conversation), the turn was abandoned.
    /// 11/11: three conversations of 29/10 that stopped on a failed hook or a system message, never archived, made
    /// "an agent is working" true for good, and every wake of Antigravity was postponed 17 times instead of restarting it
    /// with its sidecar.
    /// </summary>
    public const double AbandonedTurnSeconds = 30 * 60.0;
    public static bool Abandoned(AppTurn turn, double now)
        => !turn.Finished && turn.Status is "DONE" or "ERROR" && turn.At is double at && now - at > AbandonedTurnSeconds;
    public static bool InstalledExecutable(string app, string path)
    {
        string full = Path.GetFullPath(path);
        if (app == "codex") return full.StartsWith(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", "OpenAI.Codex_"), StringComparison.OrdinalIgnoreCase) && full.EndsWith(@"\app\ChatGPT.exe", StringComparison.OrdinalIgnoreCase);
        return new[] { Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity", "Antigravity.exe"), Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Antigravity", "Antigravity.exe") }.Any(expected => full.Equals(expected, StringComparison.OrdinalIgnoreCase));
    }
    private static ProcessList Processes(string app)
    {
        var result = new ProcessList();
        foreach (var process in Process.GetProcessesByName(app == "codex" ? "ChatGPT" : "Antigravity"))
        {
            try { if (process.MainModule?.FileName is string path && InstalledExecutable(app, path)) { result.Add(process); continue; } }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* Inaccessible or exited process: not the installed app. */ }
            process.Dispose();
        }
        return result;
    }
    private static bool Running(string app) { using var processes = Processes(app); return processes.Count > 0; }
    /// <summary>Once the windows of a launch appear: every one of them is minimized without activation (whatever Julien
    /// is typing elsewhere), and the foreground goes back to his previous window only when the launch took it. The
    /// emergency stop leaves everything as it is.</summary>
    public static (IReadOnlyList<nint> Minimize, bool Restore) AfterLaunch(IReadOnlyList<nint> launched, nint foreground, nint previous, bool emergencyStop)
        => emergencyStop ? ([], false) : (launched, previous != 0 && launched.Contains(foreground) && !launched.Contains(previous));
    /// <summary>A launch whose outcome is unknown blocks a duplicate only while it can still be under way: past this
    /// age (Antigravity starts in seconds) it is settled, and a closed Antigravity may be started again. 18/12/2026: a
    /// launch of 14/12 stayed "submitted" for good, and an "uncertain" one would have refused every later launch.</summary>
    public const double LaunchSettleSeconds = 10 * 60.0;
    public static string? PendingLaunch(JsonObject? state, bool pageReady, DateTimeOffset? now = null)
    {
        if (pageReady || state?["status"]?.ToString() is not ("submitting" or "uncertain")) return null;
        if (DateTimeOffset.TryParse(state["at"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) &&
            (now ?? DateTimeOffset.UtcNow) - at > TimeSpan.FromSeconds(LaunchSettleSeconds)) return null;
        return "Previous app launch is uncertain; no stop or duplicate submitted";
    }
    public static bool IsRunning(string app) => Running(app);
    /// <summary>
    /// Starts a closed Antigravity as it is, without a debugging port (the relay reaches it through its sidecar's
    /// official agentapi and Conversation API), its windows minimized without taking Julien's foreground. A running
    /// Antigravity is never restarted.
    /// </summary>
    public static JsonObject StartAntigravity()
    {
        if (AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Emergency stop active");
        if (Running("antigravity")) return AppTransport.Result("ready");
        if (AppTransport.Executable("antigravity") is not string exe) return AppTransport.Result("failed", "antigravity installation not found");
        if (PendingLaunch(new RelayBox().State("launch-antigravity"), false) is string previous) return AppTransport.Result("deferred", previous);
        nint before = GetForegroundWindow();
        var launchState = new RelayBox();
        try
        {
            DetachedProcess.Start(exe, [], () => launchState.SetState("launch-antigravity", new() { ["status"] = "submitting", ["at"] = RelayBox.NowIso() }));
            launchState.SetState("launch-antigravity", new() { ["status"] = "submitted", ["at"] = RelayBox.NowIso() });
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            launchState.SetState("launch-antigravity", new() { ["status"] = "uncertain", ["at"] = RelayBox.NowIso(), ["reason"] = e.Message });
            return AppTransport.Result("deferred", "Antigravity launch outcome uncertain; no automatic duplicate");
        }
        var visible = Stopwatch.StartNew();
        while (visible.Elapsed.TotalSeconds < 15 && !AppTransport.EmergencyStop())
        {
            var windows = new List<nint>();
            using (var processes = Processes("antigravity"))
            {
                var ids = processes.Select(p => p.Id).ToHashSet();
                ForEachWindow(hwnd => { GetWindowThreadProcessId(hwnd, out uint pid); if (ids.Contains((int)pid) && IsWindowVisible(hwnd)) { windows.Add(hwnd); } });
            }
            if (windows.Count > 0)
            {
                var (minimize, restore) = AfterLaunch(windows, GetForegroundWindow(), before, AppTransport.EmergencyStop());
                foreach (nint hwnd in minimize) ShowWindowAsync(hwnd, 7);
                if (restore) SetForegroundWindow(before);
                break;
            }
            Thread.Sleep(100);
        }
        bool started = Running("antigravity");
        // The launch's outcome replaces "submitted": the state names what happened, never a launch still in flight.
        launchState.SetState("launch-antigravity", new() { ["status"] = started ? "ready" : "failed", ["at"] = RelayBox.NowIso() });
        return new() { ["status"] = started ? "ready" : "failed", ["reason"] = started ? null : "Antigravity did not start", ["launched"] = true };
    }
    // EnumWindows with a function pointer to an UnmanagedCallersOnly callback (no marshalled delegate, Native AOT
    // compatible); the managed visitor travels in a GCHandle and an exception it raises is rethrown after the walk.
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> callback, nint parameter);
    private sealed class WindowWalk(Action<nint> visit) { public readonly Action<nint> Visit = visit; public Exception? Error; }
    private static unsafe void ForEachWindow(Action<nint> visit)
    {
        var walk = new WindowWalk(visit);
        var handle = GCHandle.Alloc(walk);
        try { EnumWindows(&VisitWindow, GCHandle.ToIntPtr(handle)); }
        finally { handle.Free(); }
        if (walk.Error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(walk.Error);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int VisitWindow(nint hwnd, nint state)
    {
        var walk = (WindowWalk)GCHandle.FromIntPtr(state).Target!;
        try { walk.Visit(hwnd); return 1; }
        catch (Exception e) { walk.Error = e; return 0; } // Boundary: an exception must not cross the native frame; rethrown by ForEachWindow.
    }
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindowAsync(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
}
