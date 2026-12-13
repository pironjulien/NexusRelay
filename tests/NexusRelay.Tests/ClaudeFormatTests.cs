using System.Diagnostics;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>
/// The relay wakes Claude through files that Claude Code writes for its own peers and does not document: the session's
/// registry entry (~\.claude\sessions\&lt;pid&gt;.json) and its peer key (&lt;pid&gt;.&lt;sha256&gt;.key). This test runs the
/// Claude Code installed on the PC in an empty profile (its own CLAUDE_CONFIG_DIR and home, a made-up API key, an API
/// address nobody answers: no account, no network) and fails when the fields the relay reads move. hostSessionId is set
/// only for a session the desktop app hosts, so it is not checked here. Skipped where no Claude Code is installed.
/// </summary>
public sealed class ClaudeFormatTests : IDisposable
{
    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();

    private static string? InstalledClaude()
    {
        if (Environment.GetEnvironmentVariable("NEXUS_RELAY_TEST_CLAUDE_EXE") is string configured && File.Exists(configured)) return configured;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new[] { Path.Join(local, "Claude-Data"), Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude") }.Where(Directory.Exists);
        var found = roots.SelectMany(root => Directory.EnumerateDirectories(root, "claude-code", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
            .SelectMany(dir => Directory.EnumerateFiles(dir, "claude.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
            .Select(exe => (Exe: exe, Version: Version.TryParse(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(exe))), out var v) ? v : new Version(0, 0)))
            .OrderByDescending(x => x.Version).Select(x => x.Exe).FirstOrDefault();
        return found ?? (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Join(d, "claude.exe")).FirstOrDefault(File.Exists);
    }

    [Fact]
    public void Claude_Code_session_registry_and_peer_key_keep_the_fields_the_relay_reads()
    {
        string? exe = InstalledClaude();
        if (exe is null) Assert.Skip("No Claude Code installed on this machine");
        string config = Path.Join(iso.Root, "claude-config"), home = Path.Join(iso.Root, "claude-home"), work = Path.Join(iso.Root, "claude-work");
        foreach (string dir in new[] { config, home, work }) Directory.CreateDirectory(dir);
        var start = new ProcessStartInfo(exe) { WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose" }) start.ArgumentList.Add(arg);
        start.Environment["CLAUDE_CONFIG_DIR"] = config; start.Environment["USERPROFILE"] = home; start.Environment["HOME"] = home;
        start.Environment["ANTHROPIC_API_KEY"] = "sk-ant-test-nexusrelay"; start.Environment["ANTHROPIC_BASE_URL"] = "http://127.0.0.1:9";
        start.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        using var claude = Process.Start(start)!;
        claude.OutputDataReceived += (_, _) => { }; claude.ErrorDataReceived += (_, _) => { };
        claude.BeginOutputReadLine(); claude.BeginErrorReadLine();
        try
        {
            string sessions = Path.Join(config, "sessions"), entryPath = Path.Join(sessions, $"{claude.Id}.json");
            Assert.True(AppTransport.Wait(() => File.Exists(entryPath) && Directory.EnumerateFiles(sessions, $"{claude.Id}.*.key").Any(), 30), $"Claude Code {exe} wrote no session registry entry and peer key under {sessions}");
            var entry = JsonNode.Parse(File.ReadAllText(entryPath))!.AsObject();
            var key = JsonNode.Parse(File.ReadAllText(Directory.EnumerateFiles(sessions, $"{claude.Id}.*.key").Single()))!.AsObject();
            string fields = string.Join(", ", entry.Select(p => p.Key).Order(StringComparer.Ordinal)) + " | " + string.Join(", ", key.Select(p => p.Key).Order(StringComparer.Ordinal));

            // What ClaudeInbox.Find reads.
            Assert.Equal(claude.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), entry["pid"]?.ToString());
            Assert.Equal(RelayBox.PlainPath(work), RelayBox.PlainPath(entry["cwd"]?.ToString() ?? ""));
            Assert.NotNull(ClaudeInbox.PipeName(entry["messagingSocketPath"]?.ToString() ?? ""));
            Assert.True(double.TryParse(entry["updatedAt"]?.ToString(), out _), fields);
            Assert.Matches("^[0-9a-f]{32}$", key["peerToken"]?.ToString() ?? "");
            Assert.Equal(entry["procStart"]?.ToString(), key["procStartFt"]?.ToString());
            // The peer protocol it speaks: a new version or a dropped feature changes what a wake may send.
            Assert.Equal(1, entry["peerProtocol"]?.GetValue<int>());
            Assert.IsType<JsonArray>(entry["peerFeatures"]);

            // And the relay finds this very session by them.
            iso.Set("NEXUS_RELAY_CLAUDE_SESSIONS", sessions); iso.Set("NEXUS_RELAY_CLAUDE_PROJECT", work);
            Assert.Equal(claude.Id, ClaudeInbox.Find()?.Pid);
        }
        finally
        {
            try { claude.Kill(entireProcessTree: true); claude.WaitForExit(10_000); } catch (InvalidOperationException) { /* Already exited. */ }
        }
    }
}
