using System.Diagnostics;
using System.Text.Json.Nodes;

namespace NexusRelay;

public static class AppTransport
{
    public static readonly Dictionary<string, SemaphoreSlim> Locks = new() { ["codex"] = new(1), ["antigravity"] = new(1) };
    public static bool Wait(Func<bool> probe, double seconds = 6)
    {
        var deadline = Stopwatch.StartNew();
        do { if (probe()) return true; Thread.Sleep(100); } while (deadline.Elapsed.TotalSeconds < seconds);
        return false;
    }
    public static bool Truth(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;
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
}
