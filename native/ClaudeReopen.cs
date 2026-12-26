using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

/// <summary>What reopening Claude's relay session touches on the desktop; the tests stand in for it.</summary>
public interface IClaudeDesktop
{
    /// <summary>Opens the link with the app registered for it.</summary>
    void Open(string link);
    /// <summary>Whether the Windows session is locked (a disconnected remote session is).</summary>
    bool Locked();
    /// <summary>Whether a full-screen game, a presentation or another full-screen app is running.</summary>
    bool FullScreen();
    /// <summary>Whether Windows is asking to approve an elevation (UAC): no window is in front then, though the user is there.</summary>
    bool Elevating();
    /// <summary>The window in front; 0 when there is none: for good in a remote session whose own window is minimized,
    /// for an instant while the front window changes, and under an elevation prompt.</summary>
    nint Foreground();
    /// <summary>The first app window on screen from the top, whether or not one is in front; 0 when there is none.</summary>
    nint Top();
    bool IsClaude(nint window);
    /// <summary>The taskbar, the Start menu, search or the Alt+Tab list: what comes in front next may be the user's choice.</summary>
    bool IsSwitcher(nint window);
    /// <summary>Since the last call, the user clicked what brings another window in front: the Claude app, the desktop or
    /// a switcher. Clicking elsewhere is not one.</summary>
    bool Clicked();
    /// <summary>The left Alt or Windows key is down, or was pressed since the last call.</summary>
    bool SwitchKey();
    /// <summary>When the user last touched the keyboard or mouse (any value that changes with it).</summary>
    uint LastInput();
    /// <summary>Puts <paramref name="window"/> back in front of the Claude app; false when the Claude app is still in front.</summary>
    bool GiveBack(nint window);
}

/// <summary>
/// Reopens Claude's relay session when its process has ended (PC restarted, or stopped by the Claude app), so that a
/// message wakes it. claude://claude.ai/epitaxy/&lt;hostSessionId&gt; is the link the Claude app itself gives to open a
/// session from outside: it started the process again in 0.9 s, without a message (22/12/2026, app 19.39161.7, Claude
/// Code 2.1.354). The app then shows that session in place of the conversation on screen, so the link is never opened
/// while the Claude app is in front, nor while Windows is locked: the app shows the session there but does not start its
/// process (measured the same day). The session's registry entry goes with its process: the relay keeps the id while the
/// session is alive (state "claude-session"). With a folder, the session is the one the user named for that project
/// (ProjectFolder.Designate, state "claude-session-…"), reopened the same way.
/// </summary>
public sealed partial class ClaudeReopen(RelayBox box, IClaudeDesktop? desktop = null, Func<double>? clock = null, Action<double>? pause = null, string? folder = null, CancellationToken stop = default)
{
    public const string State = "claude-session";
    /// <summary>Opened in vain this many times in a row (session deleted, other account), the id is left alone until a relay session is seen alive.</summary>
    public const int MaxFailures = 2;
    /// <summary>At most one opening in this time, all topics together: the longest wait between two tries of a wake.</summary>
    public const double RetrySeconds = 300;
    public const double WaitSeconds = 20;
    /// <summary>The foreground is watched until it has been quiet this long since the session came back (or the wait for it
    /// ended) and since the Claude app last took it: an app may come in front late, and more than once.</summary>
    public const double SettleSeconds = 2;
    /// <summary>The hard bound of the watch.</summary>
    public const double WatchSeconds = 30;
    /// <summary>The Claude app in front this soon after a gesture that switches windows is the user's choice.</summary>
    public const double ReachSeconds = 2;
    /// <summary>Alt or Windows counts only while it is held (fast Alt+Tab shows no switcher), give or take a few reads.</summary>
    public const double HeldSeconds = 0.2;
    /// <summary>The link waits for a pause this long in the user's typing and clicks…</summary>
    public const double QuietSeconds = 2;
    /// <summary>…for this long at most: then the wake is tried again later.</summary>
    public const double QuietWaitSeconds = 15;
    /// <summary>No window in front for this long: there is really none.</summary>
    public const double NoWindowSeconds = 1.5;

    /// <summary>Whether the last opening put the Claude app in front (Taken: there was no window to give the place back to),
    /// and whether the window that was there got its place back.</summary>
    public enum Front { Kept, Taken, GivenBack, NotGivenBack }
    /// <summary>With a <paramref name="Reason"/>, nothing is to be written to the session, even one that came back.</summary>
    public sealed record Opening(ClaudeInbox.Session? Session, string? Reason, Front? Front);

    private readonly IClaudeDesktop desktop = desktop ?? new WindowsDesktop();
    private readonly Func<double> clock = clock ?? Reservations.Now;
    private readonly Action<double> pause = pause ?? (seconds => stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds)));

    [GeneratedRegex(@"\Alocal_[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\z")]
    private static partial Regex SessionId();

    public static bool IsSessionId(string? id) => id is not null && SessionId().IsMatch(id);
    private readonly string name = State + ProjectFolder.Suffix(folder);
    public ClaudeInbox.Session? Find()
    {
        if (folder is null) return ClaudeInbox.Find();
        var known = box.State(name);
        var session = ClaudeInbox.Find(folder, KnownId(known));
        if (session is not null && Failures(known) > 0) { known!["failures"] = 0; box.SetState(name, known); }
        return session;
    }
    /// <summary>The session's process has ended: one that runs without an inbox or a key is not closed.</summary>
    public bool Closed() => folder is null ? ClaudeInbox.Diagnose()["state"]?.ToString() is "process ended" or "absent" : KnownId(box.State(name)) is string id && ClaudeInbox.LiveFolders(id).Count == 0;

    private static int Failures(JsonObject? state) => state?["failures"] is JsonValue v && v.TryGetValue(out int failures) ? failures : 0;
    private static string? KnownId(JsonObject? state) => state?["id"]?.ToString() is string id && SessionId().IsMatch(id) ? id : null;

    /// <summary>Notes the live relay session's id, for the day its process has ended.</summary>
    public static void Remember(RelayBox box)
    {
        if (ClaudeInbox.Find()?.HostSessionId is not string id || !SessionId().IsMatch(id)) return;
        var state = box.State(State) ?? new();
        if (state["id"]?.ToString() == id && Failures(state) == 0) return;
        state["id"] = id; state["failures"] = 0; state["seen_at"] = RelayBox.NowIso();
        box.SetState(State, state);
    }

    /// <summary>Whether the next message that wakes Claude may reopen its session.</summary>
    public static bool Possible(RelayBox box, string? folder = null)
        => Environment.GetEnvironmentVariable("NEXUS_RELAY_CLAUDE_REOPEN") != "0" && box.State(State + ProjectFolder.Suffix(folder)) is var state && KnownId(state) is not null && Failures(state) < MaxFailures;

    /// <summary>Opens the session's link and waits for the session; null when nothing may be opened (cut off, id unknown, given up).</summary>
    public Opening? Open()
    {
        if (!Possible(box, folder)) return null;
        var state = box.State(name)!;
        string id = KnownId(state)!;
        double begun = clock();
        // One limit for every session, whichever project it serves.
        if (Directory.EnumerateFiles(Path.Join(box.Root, "state"), State + "*.json").Select(f => RelayBox.ReadJson(f)?["opened_at"] is JsonValue last && last.TryGetValue(out double opened) ? begun - opened : -1).Any(ago => ago is >= 0 and < RetrySeconds))
            return new(null, RelayPaths.Tr(
                "Claude's relay session is closed; its link was opened less than five minutes ago, the wake is tried again later",
                "session relais de Claude fermée ; son lien a été ouvert il y a moins de cinq minutes, le réveil est retenté plus tard"), null);
        // A pause in the user's typing, and a window in front (or none) that is not just passing.
        double still = begun, shown = begun;
        uint input = desktop.LastInput();
        nint inFront;
        while (true)
        {
            double at = clock();
            inFront = desktop.Foreground();
            if (Hindrance(inFront) is string reason) return new(null, reason, null);
            if (desktop.LastInput() is var touch && touch != input) { input = touch; still = at; }
            if (inFront != 0) shown = at;
            if (at - still >= QuietSeconds && (inFront != 0 || at - shown >= NoWindowSeconds)) break;
            if (at - begun >= QuietWaitSeconds) return new(null, InUse(), null);
            pause(0.05);
        }
        if (Find() is { } back) return new(back, null, null);   // The user opened it meanwhile.

        // Written before the opening: a daemon stopped halfway never opens the link again at once.
        double start = clock();
        var unspent = state.DeepClone().AsObject();
        int failures = Failures(state) + 1;
        state["opened_at"] = start; state["failures"] = failures;
        box.SetState(name, state);

        desktop.Clicked(); desktop.SwitchKey();   // What was pressed before the opening does not count.
        nint atOpening = desktop.Foreground();
        if ((Hindrance(atOpening) ?? (atOpening == 0 && inFront != 0 ? InUse() : null)) is string late)
        {
            box.SetState(name, unspent);
            return new(null, late, null);
        }
        // The window that gets its place back: with none in front, or the taskbar, the first one on screen.
        nint previous = atOpening == 0 || desktop.IsSwitcher(atOpening) ? desktop.Top() : atOpening, lastFront = atOpening;
        try { desktop.Open("claude://claude.ai/epitaxy/" + id); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(null, RelayPaths.Tr($"Claude's relay session is closed and its link did not open: {e.Message}", $"session relais de Claude fermée et son lien ne s'est pas ouvert : {e.Message}"), null);
        }
        ClaudeInbox.Session? session = null;
        Front front = Front.Kept;
        bool usersChoice = false, locked = false, stopped;
        double touched = double.NegativeInfinity, switched = double.NegativeInfinity, held = double.NegativeInfinity, quietSince = start + WaitSeconds;
        while (true)
        {
            double at = clock();
            if (session is null && (session = Find()) is not null) quietSince = at;
            stopped = AppTransport.EmergencyStop();
            locked |= desktop.Locked();
            bool clicked = desktop.Clicked();
            if (desktop.SwitchKey()) held = at;
            nint now = desktop.Foreground();
            if (desktop.LastInput() is var touch && touch != input) { input = touch; touched = at; }
            // A shell window may also stay in front with nobody there: it counts only with the user's hand on it.
            if (clicked || desktop.IsSwitcher(now) && at - touched <= ReachSeconds) switched = at;
            if (now != 0 && !desktop.IsClaude(now))
            {
                usersChoice = false;
                if (!desktop.IsSwitcher(now))
                {
                    if (now != lastFront) switched = double.NegativeInfinity;   // That gesture led here, not to the Claude app.
                    previous = now;
                }
            }
            else if (now != 0 && front != Front.NotGivenBack)
            {
                // The user who goes to the Claude app keeps it, its next windows included; typing elsewhere is no such choice.
                usersChoice |= at - switched <= ReachSeconds || at - held <= HeldSeconds;
                if (usersChoice) switched = at;
                else if (previous == 0) front = Front.Taken;   // Nothing was on screen: nothing is owed.
                else
                {
                    front = !stopped && desktop.GiveBack(previous) ? Front.GivenBack : Front.NotGivenBack;
                    if (front == Front.GivenBack) now = previous;
                    quietSince = Math.Max(quietSince, at);
                }
            }
            if (now != 0) lastFront = now;
            if (stopped || stop.IsCancellationRequested || at >= Math.Min(quietSince + SettleSeconds, start + WatchSeconds)) break;
            pause(0.05);
        }
        bool emergency = stopped;
        stopped |= stop.IsCancellationRequested;
        Console.Error.WriteLine($"claude: relay session {(session is null ? "not back" : "reopened")} after its link was opened; foreground {front switch { Front.GivenBack => "taken and given back", Front.NotGivenBack => "taken, NOT given back", Front.Taken => "taken, no window to give it back to", _ => "not taken" }}{(usersChoice ? "; the user went to the Claude app" : "")}");
        if (session is not null || stopped || locked)
        {
            state = box.State(name) ?? state;   // Remember may have written it meanwhile.
            state["failures"] = session is not null ? 0 : failures - 1;
            box.SetState(name, state);
        }
        return new(session, emergency ? Stopped(emergency) : session is not null ? null : stopped ? Stopped() : locked ? LockedReason() : RelayPaths.Tr(
            $"Claude's relay session did not come back within {WaitSeconds:0} s of opening its link (try {failures} of {MaxFailures}); the message waits in inbox",
            $"session relais de Claude pas revenue dans les {WaitSeconds:0} s après l'ouverture de son lien (essai {failures} sur {MaxFailures}) ; le message attend dans inbox"), front);
    }

    /// <summary>Why the link is not opened now, with <paramref name="front"/> in front; null when it may be.</summary>
    private string? Hindrance(nint front)
        => AppTransport.EmergencyStop() ? Stopped(emergency: true)
        : stop.IsCancellationRequested ? Stopped()
        : desktop.Locked() ? LockedReason()
        : desktop.FullScreen() ? RelayPaths.Tr(
            "Claude's relay session is closed and a full-screen app or a presentation is running: it is not reopened over it; the wake is tried again",
            "session relais de Claude fermée et une appli en plein écran ou une présentation est en cours : elle n'est pas rouverte par-dessus ; le réveil est retenté")
        : front == 0 && desktop.Elevating() ? RelayPaths.Tr(
            "Claude's relay session is closed and Windows is asking the user to approve an elevation: it is not reopened behind that; the wake is tried again",
            "session relais de Claude fermée et Windows demande une élévation à l'utilisateur : elle n'est pas rouverte derrière cette demande ; le réveil est retenté")
        : desktop.IsClaude(front == 0 || desktop.IsSwitcher(front) ? desktop.Top() : front) ? RelayPaths.Tr(
            "Claude's relay session is closed and the user is in the Claude app: it is not reopened over their conversation; the message is announced at their next prompt, and the wake is tried again",
            "session relais de Claude fermée et l'utilisateur est dans l'appli Claude : elle n'est pas rouverte par-dessus sa conversation ; le message lui est annoncé à son prochain message, et le réveil est retenté")
        : null;

    private static string Stopped(bool emergency = false) => emergency
        ? RelayPaths.Tr("The emergency stop is active: Claude is not woken; the wake is tried again", "arrêt d'urgence actif : Claude n'est pas réveillé ; le réveil est retenté")
        : RelayPaths.Tr("Claude's relay session is closed and the relay is stopping; the wake is tried again", "session relais de Claude fermée et le relais s'arrête ; le réveil est retenté");
    private static string LockedReason() => RelayPaths.Tr(
        "Claude's relay session is closed and Windows is locked: the Claude app does not start it there; the wake is tried again",
        "session relais de Claude fermée et Windows est verrouillé : l'appli Claude ne la relance pas dans cet état ; le réveil est retenté");
    private static string InUse() => RelayPaths.Tr(
        "Claude's relay session is closed and the user is typing, clicking or changing windows: it is not reopened in the middle of that; the wake is tried again",
        "session relais de Claude fermée et l'utilisateur tape, clique ou change de fenêtre : elle n'est pas rouverte à ce moment-là ; le réveil est retenté");

    public sealed partial class WindowsDesktop : IClaudeDesktop
    {
        public void Open(string link) => Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
        public bool FullScreen() => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;   // busy, Direct3D full screen, presentation
        public bool Elevating()
        {
            using var own = Process.GetCurrentProcess();
            bool found = false;
            foreach (var prompt in Process.GetProcessesByName("consent"))
                using (prompt)
                    try { found |= prompt.SessionId == own.SessionId; }
                    catch (InvalidOperationException) { } // Boundary: the prompt has just been answered.
            return found;
        }
        public nint Foreground() => GetForegroundWindow();
        public nint Top()
        {
            nint top = 0;
            AppLifecycle.ForEachWindow(window =>   // From the top down. Tool windows and those never activated (overlays) are not apps.
            {
                if (top == 0 && OnScreen(window) && (GetWindowLong(window, -20 /* GWL_EXSTYLE */) & 0x08000080) == 0) top = window;
            });
            return top;
        }
        private bool OnScreen(nint window) => Showable(window) && Cloak(window) == 0;
        private bool Showable(nint window) => IsWindowVisible(window) && !IsIconic(window) && !IsSwitcher(window);
        private static int Cloak(nint window) => DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 ? cloaked : 0;
        /// <summary>The shell (2) hides the windows of the other virtual desktops: giving one its place back returns to its
        /// desktop, which the Claude app may have left. A window hidden by its own app (1) or its owner (4) stays hidden.</summary>
        public static bool CanComeBack(int cloaked) => (cloaked & ~2) == 0;
        public bool IsClaude(nint window)
        {
            if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0) return false;
            try { using var process = Process.GetProcessById((int)pid); return process.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; } // Boundary: the window's process has just ended.
        }
        private static unsafe string ClassOf(nint window)
        {
            char* name = stackalloc char[64];
            return new string(name, 0, window == 0 ? 0 : GetClassName(window, name, 64));
        }
        // CoreWindow: the Start menu, search and notifications (an app's own window is an ApplicationFrameWindow).
        public bool IsSwitcher(nint window) => ClassOf(window) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland" or "Windows.UI.Core.CoreWindow"
            or "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "ForegroundStaging";
        // Every key is read each time (|, not ||): a read also clears "pressed since the last read". The right Alt key is AltGr, a typing key.
        public bool SwitchKey() => Pressed(0xA4) | Pressed(0x5B) | Pressed(0x5C);
        public bool Clicked()
        {
            if (!(Pressed(0x01) | Pressed(0x02)) || !GetCursorPos(out var point)) return false;
            nint pointed = GetAncestor(WindowFromPoint(point), 2 /* GA_ROOT */);
            return IsClaude(pointed) || IsSwitcher(pointed) || ClassOf(pointed) is "Progman" or "WorkerW";
        }
        private static bool Pressed(int key) => GetAsyncKeyState(key) != 0;
        /// <summary>WTSSessionInfoEx of this session: SessionFlags (offset 16) is 1 when it is unlocked. In doubt, locked.</summary>
        public unsafe bool Locked()
        {
            if (!WTSQuerySessionInformation(0, uint.MaxValue, 25, out nint info, out uint bytes)) return true;
            try { return bytes < 20 || *(int*)info != 1 || *(int*)(info + 16) != 1; }
            finally { WTSFreeMemory(info); }
        }
        public uint LastInput()
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return GetLastInputInfo(ref info) ? info.Time : 0;
        }
        // As NexusWindows' ForegroundReturn: Windows accepts the change from a thread that shares the input queue of the one in front.
        public bool GiveBack(nint window)
        {
            // A window that no longer answers would hold this thread in the calls below.
            if (!Showable(window) || !CanComeBack(Cloak(window)) || IsHungAppWindow(window)) return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                nint taker = GetForegroundWindow();
                if (taker != 0 && !IsClaude(taker)) return true;
                uint own = GetCurrentThreadId(), thread = GetWindowThreadProcessId(taker, out _);
                bool attached = thread != 0 && thread != own && !IsHungAppWindow(taker) && AttachThreadInput(own, thread, true);
                try { if (GetForegroundWindow() == taker) { BringWindowToTop(window); SetForegroundWindow(window); } }
                finally { if (attached) AttachThreadInput(own, thread, false); }
                if (AppTransport.Wait(() => GetForegroundWindow() is var now && now != 0 && !IsClaude(now), 0.15)) return true;
            }
            return false;
        }
        [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo { public uint Size; public uint Time; }
        [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
        [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
        [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")] private static unsafe partial int GetClassName(nint hwnd, char* name, int length);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetLastInputInfo(ref LastInputInfo info);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachThreadInput(uint from, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BringWindowToTop(nint hwnd);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsHungAppWindow(nint hwnd);
        [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")] private static partial int GetWindowLong(nint hwnd, int index);
        [LibraryImport("shell32.dll")] private static partial int SHQueryUserNotificationState(out int state);
        [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }
        [LibraryImport("user32.dll")] private static partial short GetAsyncKeyState(int key);
        [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point point);
        [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(Point point);
        [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint hwnd, uint flags);
        [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);
        [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformation(nint server, uint session, int infoClass, out nint buffer, out uint bytes);
        [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint buffer);
    }
}
