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
    /// <summary>The window in front; 0 when there is none or the Windows session is locked.</summary>
    nint Foreground();
    bool IsClaude(nint window);
    /// <summary>The taskbar, the Start menu, search or the Alt+Tab list: what comes in front next may be the user's choice.</summary>
    bool IsSwitcher(nint window);
    /// <summary>Since the last call, the user pressed what brings another window in front: a click on the Claude app, the
    /// desktop or a switcher, or the left Alt or Windows key. Typing or clicking elsewhere is not one.</summary>
    bool Switching();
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
/// while the Claude app is in front, nor while Windows is locked: the window under the lock is not known. The session's registry entry goes with its process: the relay keeps the id while
/// the session is alive (state "claude-session").
/// </summary>
public sealed partial class ClaudeReopen(RelayBox box, IClaudeDesktop? desktop = null, Func<double>? clock = null, Action<double>? pause = null, CancellationToken stop = default)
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

    /// <summary>Whether the last opening put the Claude app in front of another window, and whether that window got its place back.</summary>
    public enum Front { Kept, GivenBack, NotGivenBack }
    public sealed record Opening(ClaudeInbox.Session? Session, string? Reason, Front? Front);

    private readonly IClaudeDesktop desktop = desktop ?? new WindowsDesktop();
    private readonly Func<double> clock = clock ?? Reservations.Now;
    private readonly Action<double> pause = pause ?? (seconds => stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds)));

    [GeneratedRegex(@"\Alocal_[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\z")]
    private static partial Regex SessionId();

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
    public static bool Possible(RelayBox box)
        => Environment.GetEnvironmentVariable("NEXUS_RELAY_CLAUDE_REOPEN") != "0" && box.State(State) is var state && KnownId(state) is not null && Failures(state) < MaxFailures;

    /// <summary>Opens the session's link and waits for the session; null when nothing may be opened (cut off, id unknown, given up).</summary>
    public Opening? Open()
    {
        if (!Possible(box)) return null;
        var state = box.State(State)!;
        string id = KnownId(state)!;
        if (stop.IsCancellationRequested) return new(null, Stopped(), null);
        nint previous = desktop.Foreground();
        if (previous == 0)
            return new(null, RelayPaths.Tr(
                "Claude's relay session is closed and Windows is locked or shows no window: it is not reopened, the user's conversation may be under the lock; the wake is tried again",
                "session relais de Claude fermée et Windows est verrouillé ou n'affiche aucune fenêtre : elle n'est pas rouverte, la conversation de l'utilisateur est peut-être sous le verrou ; le réveil est retenté"), null);
        if (desktop.IsClaude(previous))
            return new(null, RelayPaths.Tr(
                "Claude's relay session is closed and the user is in the Claude app: it is not reopened over their conversation; the message is announced at their next prompt, and the wake is tried again",
                "session relais de Claude fermée et l'utilisateur est dans l'appli Claude : elle n'est pas rouverte par-dessus sa conversation ; le message lui est annoncé à son prochain message, et le réveil est retenté"), null);
        double start = clock();
        if (state["opened_at"] is JsonValue last && last.TryGetValue(out double opened) && start - opened is >= 0 and < RetrySeconds)
            return new(null, RelayPaths.Tr(
                "Claude's relay session is closed; its link was opened less than five minutes ago, the wake is tried again later",
                "session relais de Claude fermée ; son lien a été ouvert il y a moins de cinq minutes, le réveil est retenté plus tard"), null);
        // Written before the opening: a daemon stopped halfway never opens the link again at once.
        int failures = Failures(state) + 1;
        state["opened_at"] = start; state["failures"] = failures;
        box.SetState(State, state);

        uint input = desktop.LastInput();
        desktop.Switching();   // What was pressed before the opening does not count.
        try { desktop.Open("claude://claude.ai/epitaxy/" + id); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(null, RelayPaths.Tr($"Claude's relay session is closed and its link did not open: {e.Message}", $"session relais de Claude fermée et son lien ne s'est pas ouvert : {e.Message}"), null);
        }
        ClaudeInbox.Session? session = null;
        Front front = Front.Kept;
        bool usersChoice = false, stopped;
        double touched = double.NegativeInfinity, switched = double.NegativeInfinity, quietSince = start + WaitSeconds;
        while (true)
        {
            double at = clock();
            if (session is null && (session = ClaudeInbox.Find()) is not null) quietSince = at;
            stopped = AppTransport.EmergencyStop();
            bool switching = desktop.Switching();
            nint now = desktop.Foreground();
            if (desktop.LastInput() is var touch && touch != input) { input = touch; touched = at; }
            // A shell window may also stay in front with nobody there: it counts only with the user's hand on it.
            if (switching || desktop.IsSwitcher(now) && at - touched <= ReachSeconds) switched = at;
            if (now != 0 && !desktop.IsClaude(now)) { previous = now; usersChoice = false; }
            else if (now != 0 && front != Front.NotGivenBack)
            {
                // The user who goes to the Claude app keeps it, its next windows included; typing elsewhere is no such choice.
                usersChoice |= at - switched <= ReachSeconds;
                if (usersChoice) switched = at;
                else
                {
                    front = !stopped && desktop.GiveBack(previous) ? Front.GivenBack : Front.NotGivenBack;
                    quietSince = Math.Max(quietSince, at);
                }
            }
            if (stopped || stop.IsCancellationRequested || at >= Math.Min(quietSince + SettleSeconds, start + WatchSeconds)) break;
            pause(0.05);
        }
        stopped |= stop.IsCancellationRequested;
        Console.Error.WriteLine($"claude: relay session {(session is null ? "not back" : "reopened")} after its link was opened; foreground {front switch { Front.GivenBack => "taken and given back", Front.NotGivenBack => "taken, NOT given back", _ => "not taken" }}{(usersChoice ? "; the user went to the Claude app" : "")}");
        if (session is not null || stopped)
        {
            state = box.State(State) ?? state;   // Remember may have written it meanwhile.
            state["failures"] = session is not null ? 0 : failures - 1;
            box.SetState(State, state);
        }
        return new(session, session is not null ? null : stopped ? Stopped() : RelayPaths.Tr(
            $"Claude's relay session did not come back within {WaitSeconds:0} s of opening its link (try {failures} of {MaxFailures}); the message waits in inbox",
            $"session relais de Claude pas revenue dans les {WaitSeconds:0} s après l'ouverture de son lien (essai {failures} sur {MaxFailures}) ; le message attend dans inbox"), front);
    }

    private static string Stopped() => RelayPaths.Tr(
        "Claude's relay session is closed and the relay is stopping; the wake is tried again",
        "session relais de Claude fermée et le relais s'arrête ; le réveil est retenté");

    public sealed partial class WindowsDesktop : IClaudeDesktop
    {
        public void Open(string link) => Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
        public nint Foreground() => Locked() ? 0 : GetForegroundWindow();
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
        public bool Switching()
        {
            // Every key is read each time: a read also clears "pressed since the last read". The right Alt key is AltGr, a typing key.
            bool click = Pressed(0x01) | Pressed(0x02), keys = Pressed(0xA4) | Pressed(0x5B) | Pressed(0x5C);
            if (keys || !click || !GetCursorPos(out var point)) return keys;
            nint pointed = GetAncestor(WindowFromPoint(point), 2 /* GA_ROOT */);
            return IsClaude(pointed) || IsSwitcher(pointed) || ClassOf(pointed) is "Progman" or "WorkerW";
        }
        private static bool Pressed(int key) => GetAsyncKeyState(key) != 0;
        /// <summary>WTSSessionInfoEx of this session: SessionFlags (offset 16) is 0 when it is locked.</summary>
        private static unsafe bool Locked()
        {
            if (!WTSQuerySessionInformation(0, uint.MaxValue, 25, out nint info, out uint bytes)) return false;
            try { return bytes >= 20 && *(int*)info == 1 && *(int*)(info + 16) == 0; }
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
            if (!IsWindowVisible(window) || IsIconic(window) || DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0 || IsSwitcher(window)) return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                nint taker = GetForegroundWindow();
                if (taker != 0 && !IsClaude(taker)) return true;
                uint own = GetCurrentThreadId(), thread = GetWindowThreadProcessId(taker, out _);
                bool attached = thread != 0 && thread != own && AttachThreadInput(own, thread, true);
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
