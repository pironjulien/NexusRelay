using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

public static class NativeUpdater
{
    private static readonly Lock Gate = new();
    private static string StateFile => Path.Join(RelayPaths.UserHome(), ".nexus", "status", "relay.json");
    private static string ProductState => Path.Join(RelayPaths.UserHome(), ".nexus", "nexus-relay");
    private static string Marker => Path.Join(ProductState, "update.json");
    private static string Source => Environment.GetEnvironmentVariable("NEXUS_RELAY_SOURCE_ROOT") ?? RelayBox.ReadJson(Path.Join(ProductState, "settings.json"))?["installed_source"]?.ToString() ?? "";
    private static bool Managed => Source.Length > 0 && RelayBox.PlainPath(Source) == RelayBox.PlainPath(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusRelay", "app")) && File.Exists(Path.Join(Source, "get.ps1")) && !Directory.Exists(Path.Join(Source, ".git"));
    private static Version Parse(string? value) => Version.TryParse(Regex.Match(value ?? "", @"\d+\.\d+\.\d+").Value, out var version) ? version : new(0, 0, 0);
    public static JsonObject Status(JsonObject? changes = null)
    {
        lock (Gate)
        {
            var data = RelayBox.ReadJson(StateFile) ?? new JsonObject { ["latest"] = null, ["state"] = "idle", ["checked_at"] = null };
            data["product"] = "relay"; data["version"] = RelayPaths.Version; data["runtime"] = "native"; data["self_updatable"] = Managed; data["source"] = Source;
            if (changes is not null) foreach (var kv in changes) data[kv.Key] = kv.Value?.DeepClone();
            RelayBox.WriteState(StateFile, data); return data;
        }
    }
    /// <summary>An update whose process never reported itself is given up on after this long (a blocked or removed engine).</summary>
    public const double LaunchSeconds = 600;
    /// <summary>What a submitted update has become: at start, and again at each update request. A failure only written in
    /// update.log left "updating" until the relay restarted, and a launch that never started left it for good.</summary>
    public static void Resume()
    {
        var marker = RelayBox.ReadJson(Marker);
        if (marker is null) { Status(); return; }
        string? target = marker["target"]?.ToString();
        if (target is not null && Parse(RelayPaths.Version) >= Parse(target)) { File.Delete(Marker); Status(new() { ["state"] = "done", ["message"] = "updated to " + RelayPaths.Version }); return; }
        if (RelayBox.PidAlive(marker["pid"]?.GetValue<int>())) { Status(new() { ["state"] = "updating" }); return; }
        if (marker["launch"]?.ToString() == "installed" && Reservations.Now() - (AppSessions.Epoch(marker["installed_at"]?.ToString()) ?? 0) < 3600) { Status(new() { ["state"] = "updating", ["message"] = "Installed; the relay restarts on it as soon as it is idle" }); return; }
        if (marker["pid"] is null && marker["launch"]?.ToString() == "pending" && Reservations.Now() - (AppSessions.Epoch(marker["started_at"]?.ToString()) ?? 0) < LaunchSeconds) { Status(new() { ["state"] = "updating", ["message"] = "Installer launch awaiting confirmation; no duplicate is submitted" }); return; }
        File.Delete(Marker); Status(new() { ["state"] = "failed", ["message"] = marker["failed"]?.ToString() is { Length: > 0 } why ? $"Update failed: {why}" : "Update did not complete; see update.log" });
    }
    /// <summary>The cached latest version is read again from GitHub when asked (an update request), when the last
    /// check is a day old, or, at most hourly, when the cache names a version older than the running one: it is then
    /// stale (14/12: 1.18.24 running, cache 1.18.23, so an update request answered "Already up to date" while 1.18.25
    /// was out, for up to a day). The hourly bound keeps a build ahead of the public release from asking every loop.</summary>
    public static bool NeedsRefresh(double now, double checkedAt, string? latest, string running, bool force) =>
        force || now - checkedAt >= 24 * 3600 || (latest is not null && Parse(latest) < Parse(running) && now - checkedAt >= 3600);

    public static void RefreshDue(bool force = false)
    {
        if (File.Exists(Marker)) Resume(); // The state file, which the NexusSystem app reads, follows an update that failed.
        var data = Status(); double checkedAt = AppSessions.Epoch(data["checked_at"]?.ToString()) ?? 0;
        if (!Managed || Environment.GetEnvironmentVariable("NEXUS_RELAY_UPDATE_CHECK") == "0" ||
            !NeedsRefresh(Reservations.Now(), checkedAt, data["latest"]?.ToString(), RelayPaths.Version, force)) return;
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, "https://github.com/pironjulien/NexusRelay/releases/latest");
            using var response = client.Send(request);
            var match = Regex.Match(response.Headers.Location?.ToString() ?? "", @"/tag/v?(\d+\.\d+\.\d+)$");
            Status(new() { ["latest"] = match.Success ? match.Groups[1].Value : null, ["checked_at"] = RelayBox.NowIso(), ["message"] = match.Success ? null : "Latest version unavailable" });
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Status(new() { ["checked_at"] = RelayBox.NowIso(), ["message"] = "Latest version unavailable (offline?)" }); }
    }
    public static (int Http, JsonObject Data) Start()
    {
        if (!Managed) return (409, Status(new() { ["message"] = "This development checkout follows git; no public updater is run" }));
        if (File.Exists(Marker)) Resume();
        var data = Status(); if (data["state"]?.ToString() == "updating" && File.Exists(Marker)) return (202, data);
        RefreshDue(force: true); data = Status(); string? latest = data["latest"]?.ToString();
        if (latest is not null && Parse(latest) <= Parse(RelayPaths.Version)) return (200, Status(new() { ["message"] = "Already up to date" }));
        Directory.CreateDirectory(ProductState);
        RelayBox.WriteState(Marker, new JsonObject { ["target"] = latest, ["started_at"] = RelayBox.NowIso(), ["launch"] = "pending" });
        bool entered = false;
        try
        {
            // The engine updates itself (NexusRelay.exe --update: download, checks, the new package's own --install),
            // started by Explorer outside the daemon's job so that it survives the daemon's restart. No script host.
            string self = Environment.ProcessPath ?? throw new InvalidOperationException("Engine path unknown");
            DetachedProcess.Start(self, ["--update"], () => entered = true, show: 0);
        }
        catch (Exception e) // Boundary: any launch failure is reported as the update status, never thrown to the HTTP caller.
        {
            if (!entered) File.Delete(Marker);
            return (409, Status(new() { ["state"] = entered ? "updating" : "failed", ["message"] = e.Message }));
        }
        return (202, Status(new() { ["state"] = "updating", ["message"] = "Updating to " + (latest ?? "latest") }));
    }
}
