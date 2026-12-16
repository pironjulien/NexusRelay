using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace NexusRelay;

// Same Windows byte-range token as NexusWindows/Python: offset 2^32, released by Windows on process death.
public sealed class ForegroundToken : IDisposable
{
    private readonly FileStream stream;
    private ForegroundToken(FileStream stream) { this.stream = stream; }
    public static ForegroundToken? Acquire(string purpose, double seconds = 3)
    {
        string path = Path.Join(RelayPaths.UserHome(), ".nexus", "foreground.lock"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                stream.Lock(1L << 32, 1);
                stream.Position = 0; stream.SetLength(0);
                stream.Write(System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["owner"] = "NexusRelay", ["pid"] = Environment.ProcessId, ["since"] = Reservations.Now(), ["purpose"] = purpose }.ToJsonString())); stream.Flush();
                return new(stream);
            }
            catch (IOException) { if (timer.Elapsed.TotalSeconds >= seconds || AppTransport.EmergencyStop()) { stream.Dispose(); return null; } Thread.Sleep(50); }
        }
    }
    public void Dispose() { using (stream) { stream.Position = 0; stream.SetLength(0); stream.Flush(); stream.Unlock(1L << 32, 1); } }
}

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
                // kept Codex "unknown", so the relay never restarted it with its debugging port and every wake was deferred.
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
    public static double HungFor(string key, bool observed, RelayBox? box = null, double? now = null)
    {
        box ??= new(); double at = now ?? Reservations.Now();
        if (!observed)
        {
            if (box.State("hung-" + key) is not null) box.SetState("hung-" + key, new());
            return 0;
        }
        double since = box.State("hung-" + key)?["since"]?.GetValue<double>() ?? at;
        box.SetState("hung-" + key, new() { ["since"] = since }); return at - since;
    }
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
    public static bool HungWindow(string app)
    {
        using var processes = Processes(app); var ids = processes.Select(p => p.Id).ToHashSet(); bool hung = false;
        ForEachWindow(hwnd => { GetWindowThreadProcessId(hwnd, out uint pid); if (ids.Contains((int)pid) && IsWindowVisible(hwnd) && IsHungAppWindow(hwnd)) { hung = true; } });
        return hung;
    }
    private static bool Responsive(string url) { try { using var page = new CdpPage(url); return page.Eval("1 + 1")?.ToString() == "2"; } catch (Exception e) when (e is IOException or RelayError or System.Net.WebSockets.WebSocketException or OperationCanceledException) { return false; } }
    public static string? RestartGuard(string app, bool frozen, bool present, bool busy, bool token)
        => present ? "Julien is using the app; restart postponed" : busy ? "An agent is working or activity is unknown; restart postponed" : !token ? "Foreground held by another agent; restart postponed" : null;
    /// <summary>Once the windows of a launch appear: every one of them is minimized without activation (whatever Julien
    /// is typing elsewhere), and the foreground goes back to his previous window only when the launch took it. The
    /// emergency stop leaves everything as it is.</summary>
    public static (IReadOnlyList<nint> Minimize, bool Restore) AfterLaunch(IReadOnlyList<nint> launched, nint foreground, nint previous, bool emergencyStop)
        => emergencyStop ? ([], false) : (launched, previous != 0 && launched.Contains(foreground) && !launched.Contains(previous));
    public static string? PendingLaunch(JsonObject? state, bool pageReady)
        => !pageReady && state?["status"]?.ToString() is "submitting" or "uncertain" ? "Previous app launch is uncertain; no stop or duplicate submitted" : null;
    /// <summary>Makes Codex's page reachable on its debugging port, restarting Codex with it when needed. Never for
    /// Antigravity: <see cref="StartAntigravity"/> starts it as it is.</summary>
    public static JsonObject Ensure(string app, bool forceFrozen = false)
    {
        if (app != "codex") return AppTransport.Result("refused", AppTransport.AntigravitySidecarOnly);
        if (AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Emergency stop active");
        bool running = Running(app), frozen = HungFor(app, running && HungWindow(app)) >= 120;
        string? url = AppTransport.PageUrl(app);
        if (url is not null && !frozen)
        {
            bool responsive = Responsive(url);
            if (responsive) { HungFor(app + "-page", false); new RelayBox().SetState("launch-" + app, new() { ["status"] = "ready", ["at"] = RelayBox.NowIso() }); return AppTransport.Result("ready"); }
            if (HungFor(app + "-page", true) < 120) return AppTransport.Result("deferred", "App page not responsive yet");
            frozen = true;
        }
        if (PendingLaunch(new RelayBox().State("launch-" + app), false) is string previousLaunch) return AppTransport.Result("deferred", previousLaunch);
        if (RestartGuard(app, frozen, AppTransport.UserPresent(app), running && Busy(app), true) is string reason) return AppTransport.Result("deferred", reason);
        string? exe = AppTransport.Executable(app);
        var package = CodexPackage();
        if (exe is null && package is null) return AppTransport.Result("failed", $"{app} installation not found");
        using var token = ForegroundToken.Acquire("restart " + app + " with its debugging port");
        if (RestartGuard(app, frozen, AppTransport.UserPresent(app), Running(app) && Busy(app), token is not null) is string guard) return AppTransport.Result("deferred", guard);
        if (PendingLaunch(new RelayBox().State("launch-" + app), false) is string afterWait) return AppTransport.Result("deferred", afterWait);
        if ((url = AppTransport.PageUrl(app)) is not null && !frozen && Responsive(url)) return AppTransport.Result("ready");
        bool restarted = Running(app);
        if (restarted)
        {
            using (var processes = Processes(app))
            {
                var identities = processes.Select(p => (Process: p, Born: p.StartTime.ToUniversalTime().Ticks, Path: p.MainModule!.FileName)).ToList();
                var ids = identities.Select(i => i.Process.Id).ToHashSet(); var windows = new List<nint>(); var hidden = new List<nint>();
                ForEachWindow(hwnd => { GetWindowThreadProcessId(hwnd, out uint pid); if (ids.Contains((int)pid) && GetWindow(hwnd, 4) == 0) { if (IsWindowVisible(hwnd)) windows.Add(hwnd); else if (ClassName(hwnd) == "Chrome_WidgetWin_1") hidden.Add(hwnd); } });
                // 13/12/2026 17:33: Codex's own updater (Store route) closed Codex and Windows restarted it with the arguments
                // Codex registers (RegisterApplicationRestart: --codex-update-attempt=…), without the debugging port, in
                // its notification area: no visible window. WM_CLOSE went only to visible windows, so nothing was asked
                // to close and every wake waited. Codex closes itself on the session-end messages the Store's update
                // used (it saves each window on query-session-end and closes on session-end): with no window Julien
                // could be using, no turn running and no unsent draft in its saved state, Relay asks the same.
                if (app == "codex" && windows.Count == 0)
                {
                    if (HiddenCloseGuard(hidden.Count, Busy(app), AppAutomation.StoredNewChatDraft(AppAutomation.CodexStateFile)) is string held) return AppTransport.Result("deferred", held);
                    foreach (nint window in hidden)
                    {
                        if (AppTransport.UserPresent(app) || AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Julien returned to Codex; nothing closed");
                        if (SendMessageTimeoutW(window, 0x0011 /* WM_QUERYENDSESSION */, 0, EndSessionCloseApp, 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out nint agreed) == 0 || agreed == 0)
                            return AppTransport.Result("deferred", "Codex (no visible window) did not agree to close; nothing forced");
                    }
                    foreach (nint window in hidden) SendMessageTimeoutW(window, 0x0016 /* WM_ENDSESSION */, 1, EndSessionCloseApp, 0x0002, 5000, out _);
                    if (!AppTransport.Wait(() => !Running(app), 10))
                        foreach (nint window in hidden) PostMessageW(window, 0x0010, 0, 0); // after session-end Codex closes instead of hiding
                }
                foreach (nint window in windows)
                {
                    if (RestartGuard(app, frozen, AppTransport.UserPresent(app) || AppTransport.EmergencyStop(), Busy(app), true) is string changed) return AppTransport.Result("deferred", changed);
                    GetWindowThreadProcessId(window, out uint pid);
                    var identity = identities.FirstOrDefault(i => i.Process.Id == (int)pid);
                    if (identity.Process is null || identity.Process.HasExited || identity.Process.StartTime.ToUniversalTime().Ticks != identity.Born || identity.Process.MainModule?.FileName != identity.Path) continue;
                    PostMessageW(window, 0x0010, 0, 0); // WM_CLOSE: normal application shutdown; no dialog is accepted.
                }
                if (!AppTransport.Wait(() => !Running(app), 15))
                {
                    if (!forceFrozen || !frozen) return AppTransport.Result("deferred", "Normal close was not confirmed; possible user dialog is preserved. A missing port never authorizes forced termination");
                    foreach (var item in identities)
                    {
                        if (RestartGuard(app, frozen, AppTransport.UserPresent(app) || AppTransport.EmergencyStop(), Busy(app), true) is string changed) return AppTransport.Result("deferred", changed);
                        try { if (!item.Process.HasExited && item.Process.StartTime.ToUniversalTime().Ticks == item.Born && item.Process.MainModule?.FileName == item.Path && InstalledExecutable(app, item.Path)) item.Process.Kill(); }
                        catch (InvalidOperationException) { /* Exited meanwhile: nothing left to stop. */ }
                    }
                }
            }
            Thread.Sleep(2000);
        }
        if (RestartGuard(app, frozen, AppTransport.UserPresent(app) || AppTransport.EmergencyStop(), Running(app) && Busy(app), true) is string beforeLaunch) return AppTransport.Result("deferred", beforeLaunch);
        HungFor(app, false); HungFor(app + "-page", false);
        nint previous = GetForegroundWindow();
        var launchState = new RelayBox(); bool entered = false;
        void BeforeLaunch() { launchState.SetState("launch-" + app, new() { ["status"] = "submitting", ["at"] = RelayBox.NowIso() }); entered = true; }
        try
        {
            if (package is not null)
            {
                var activation = ComObjects.Create<IApplicationActivationManager>(ComObjects.ApplicationActivationManager, 0x17 /* CLSCTX_SERVER */);
                try { BeforeLaunch(); int hr = activation.ActivateApplication(package + "!App", $"--remote-debugging-port={AppTransport.Port(app)} --remote-debugging-address=127.0.0.1", 0, out _); Marshal.ThrowExceptionForHR(hr); }
                finally { ((System.Runtime.InteropServices.Marshalling.ComObject)(object)activation).FinalRelease(); }
            }
            else DetachedProcess.Start(exe!, [$"--remote-debugging-port={AppTransport.Port(app)}", "--remote-debugging-address=127.0.0.1"], BeforeLaunch);
            launchState.SetState("launch-" + app, new() { ["status"] = "submitted", ["at"] = RelayBox.NowIso() });
        }
        catch (Exception e) when (entered) { launchState.SetState("launch-" + app, new() { ["status"] = "uncertain", ["at"] = RelayBox.NowIso(), ["reason"] = e.Message }); return AppTransport.Result("deferred", "App launch outcome uncertain; no automatic duplicate"); }
        // The windows this launch opens are the relay's, not Julien's: they are minimized without activation as soon as
        // they appear, even while Julien types elsewhere (2026-11-24: Codex launched for a selftest stayed maximized in
        // front of him because his typing stopped this step, then every wake was deferred as "Julien is using Codex").
        // Focus goes back to his window only when the launch took it from him.
        var visible = Stopwatch.StartNew();
        while (visible.Elapsed.TotalSeconds < 15 && !AppTransport.EmergencyStop())
        {
            var windows = new List<nint>();
            using (var processes = Processes(app))
            {
                var ids = processes.Select(p => p.Id).ToHashSet();
                ForEachWindow(hwnd => { GetWindowThreadProcessId(hwnd, out uint pid); if (ids.Contains((int)pid) && IsWindowVisible(hwnd)) { windows.Add(hwnd); } });
            }
            if (windows.Count > 0)
            {
                var (minimize, restore) = AfterLaunch(windows, GetForegroundWindow(), previous, AppTransport.EmergencyStop());
                foreach (nint hwnd in minimize)
                    ShowWindowAsync(hwnd, 7);
                if (restore) SetForegroundWindow(previous);
                break;
            }
            Thread.Sleep(100);
        }
        bool ready = AppTransport.Wait(() => AppTransport.PageUrl(app) is not null, 40);
        return new() { ["status"] = ready ? "ready" : "failed", ["reason"] = ready ? null : $"{app} port did not become available", ["launched"] = true, ["restarted"] = restarted, ["frozen"] = frozen };
    }
    public static bool IsRunning(string app) => Running(app);
    private const nint EndSessionCloseApp = 0x1; // ENDSESSION_CLOSEAPP: an installer or update needs the app closed.
    /// <summary>
    /// Why a Codex with no visible window must not be asked to close, or null when it may: it has at least one hidden
    /// window to receive the request, no turn is running, and its saved state proves there is no unsent new-chat draft.
    /// Without a visible window Julien cannot be typing in it.
    /// </summary>
    public static string? HiddenCloseGuard(int hiddenWindows, bool busy, (bool Proven, string? Draft) stored) =>
        hiddenWindows == 0 ? "Codex runs without any window to ask to close; nothing forced"
        : busy ? "An agent is working in Codex or its activity is unknown; restart postponed"
        : !stored.Proven ? "Codex's saved state cannot be read, so an unsent draft cannot be ruled out; nothing closed"
        : stored.Draft is not null ? "Julien has an unsent new-chat draft saved in Codex; nothing closed"
        : null;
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
        return new() { ["status"] = Running("antigravity") ? "ready" : "failed", ["reason"] = Running("antigravity") ? null : "Antigravity did not start", ["launched"] = true };
    }
    // Native lookup, no PowerShell child: Windows creates %LOCALAPPDATA%\Packages\<family> for each package registered
    // to the user; the family is kept only when the package manager still reports a package in it.
    private static string? CodexPackage()
    {
        string packages = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        if (!Directory.Exists(packages)) return null;
        return Directory.EnumerateDirectories(packages, "OpenAI.Codex_*").Select(Path.GetFileName).OfType<string>().FirstOrDefault(PackageFamilyInstalled);
    }
    /// <summary>True when at least one package of this family is registered for the current user (kernel32 appmodel API).</summary>
    public static bool PackageFamilyInstalled(string family)
    {
        uint count = 0, length = 0;
        int status = GetPackagesByPackageFamily(family, ref count, 0, ref length, 0);
        return status is 0 or 122 && count > 0; // 122 = ERROR_INSUFFICIENT_BUFFER: packages exist, names not requested.
    }
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetPackagesByPackageFamily(string family, ref uint count, nint fullNames, ref uint bufferLength, nint buffer);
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
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsHungAppWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindowAsync(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hwnd, uint command);
    /// <summary>Electron's application windows (BrowserWindow): the ones Codex listens to for session-end.</summary>
    private static unsafe string ClassName(nint hwnd) { char* buffer = stackalloc char[256]; int length = GetClassNameW(hwnd, buffer, 256); return new string(buffer, 0, Math.Max(0, length)); }
    [LibraryImport("user32.dll")] private static unsafe partial int GetClassNameW(nint hwnd, char* name, int length);
    [LibraryImport("user32.dll")] private static partial nint SendMessageTimeoutW(nint hwnd, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
}
