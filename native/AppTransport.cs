using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace NexusRelay;

public static partial class AppTransport
{
    public static readonly Dictionary<string, SemaphoreSlim> Locks = new() { ["codex"] = new(1), ["antigravity"] = new(1) };
    /// <summary>Why the relay never reaches Antigravity through a debugging port: Antigravity is started without one and
    /// reached only through the interfaces it gives its sidecars (agentapi, Conversation API).</summary>
    public const string AntigravitySidecarOnly = "Antigravity is reached through its sidecar's official agentapi and Conversation API; it has no debugging port";
    public static bool Wait(Func<bool> probe, double seconds = 6)
    {
        var deadline = Stopwatch.StartNew();
        do { if (probe()) return true; Thread.Sleep(100); } while (deadline.Elapsed.TotalSeconds < seconds);
        return false;
    }
    public static string Quote(string? text) => System.Text.Json.JsonSerializer.Serialize(text, RelayJsonContext.Default.String);
    public static bool Truth(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static bool UserPresent(string app)
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) return true; // No evidence of absence: keep the user's window alone.
        if (unchecked((uint)Environment.TickCount - info.Tick) > 120_000) return false;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        try { return Process.GetProcessById((int)pid).ProcessName.Equals(app == "codex" ? "ChatGPT" : "Antigravity", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }
    public static uint InputTick() { var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() }; return GetLastInputInfo(ref info) ? info.Tick : unchecked((uint)Environment.TickCount); }
    public static bool EmergencyStop()
    {
        string stop = Path.Join(RelayPaths.UserHome(), ".nexus", "stop");
        return File.Exists(stop) && DateTime.UtcNow - File.GetLastWriteTimeUtc(stop) < TimeSpan.FromSeconds(120);
    }
    public static JsonObject Result(string status, string? reason = null) => new() { ["status"] = status, ["reason"] = reason };
    public static string? Executable(string app)
    {
        var names = app == "codex" ? new[] { "ChatGPT" } : new[] { "Antigravity" };
        foreach (var name in names) foreach (var process in Process.GetProcessesByName(name))
            using (process) { try { if (process.MainModule?.FileName is string exe && AppLifecycle.InstalledExecutable(app, exe)) return exe; } catch (System.ComponentModel.Win32Exception) { /* Inaccessible process: not the installed app. */ } }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (app == "antigravity")
            return new[] { Path.Join(local, "Programs", "Antigravity", "Antigravity.exe"), Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Antigravity", "Antigravity.exe") }.FirstOrDefault(File.Exists);
        return null;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size; public uint Tick; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetLastInputInfo(ref LastInput input);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
