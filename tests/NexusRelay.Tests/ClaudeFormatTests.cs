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

    /// <summary>A whole call with the installed Claude Code: a local stand-in for the Messages API asks for reserve(), the
    /// real PreToolUse hook and the relay's own daemon handle it. The reservation must name the conversation, which holds
    /// only while Claude Code sends the call's id to MCP servers ("claudecode/toolUseId", undocumented). A sub-agent then calls
    /// too: its hook must say so (agent_id), and every hook must know its Claude Code process (CLAUDE_PID, undocumented).</summary>
    [Fact]
    public async Task Claude_Code_tells_the_relay_which_call_it_makes_so_a_reservation_names_its_conversation()
    {
        string? exe = InstalledClaude();
        if (exe is null) Assert.Skip("No Claude Code installed on this machine");
        string config = Path.Join(iso.Root, "claude-config"), home = Path.Join(iso.Root, "claude-home"), work = Path.Join(iso.Root, "claude-work");
        foreach (string dir in new[] { config, home, work }) Directory.CreateDirectory(dir);
        const string tool = "mcp__nexus-relay__reserve", look = "mcp__nexus-relay__reservations", child = "FIXTURE-CHILD";
        var token = TestContext.Current.CancellationToken;
        int port = Native.FreePort();
        using var api = new System.Net.HttpListener();
        api.Prefixes.Add($"http://localhost:{port}/");
        api.Start();
        var serving = Task.Run(async () =>
        {
            while (api.IsListening)
            {
                System.Net.HttpListenerContext context;
                try { context = await api.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                using var reader = new StreamReader(context.Request.InputStream);
                string body = await reader.ReadToEndAsync(token);
                bool Has(string text) => body.Contains(text, StringComparison.Ordinal);
                // The conversation reserves, then starts a sub-agent, which looks at the reservations.
                (string Id, string Name, JsonObject Input)? call = !Has(tool) ? null
                    : Has(child) && !Has("toolu_fixture02") ? Has("toolu_fixture03") ? null : ("toolu_fixture03", look, new())
                    : !Has("toolu_fixture01") ? ("toolu_fixture01", tool, new() { ["paths"] = new JsonArray(work), ["reason"] = "fixture" })
                    : !Has("toolu_fixture02") ? ("toolu_fixture02", "Agent", new() { ["description"] = "fixture", ["prompt"] = child, ["subagent_type"] = "general-purpose" }) : null;
                bool ask = call is not null;
                var block = ask ? new JsonObject { ["type"] = "tool_use", ["id"] = call!.Value.Id, ["name"] = call.Value.Name, ["input"] = new JsonObject() } : new JsonObject { ["type"] = "text", ["text"] = "" };
                var delta = ask ? new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = call!.Value.Input.ToJsonString() } : new JsonObject { ["type"] = "text_delta", ["text"] = "ok" };
                var events = new[]
                {
                    new JsonObject { ["type"] = "message_start", ["message"] = new JsonObject { ["id"] = "msg_fixture", ["type"] = "message", ["role"] = "assistant", ["model"] = "claude-fixture", ["content"] = new JsonArray(), ["stop_reason"] = null, ["stop_sequence"] = null, ["usage"] = new JsonObject { ["input_tokens"] = 1, ["output_tokens"] = 1 } } },
                    new JsonObject { ["type"] = "content_block_start", ["index"] = 0, ["content_block"] = block },
                    new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = delta },
                    new JsonObject { ["type"] = "content_block_stop", ["index"] = 0 },
                    new JsonObject { ["type"] = "message_delta", ["delta"] = new JsonObject { ["stop_reason"] = ask ? "tool_use" : "end_turn", ["stop_sequence"] = null }, ["usage"] = new JsonObject { ["output_tokens"] = 1 } },
                    new JsonObject { ["type"] = "message_stop" },
                };
                context.Response.ContentType = "text/event-stream";
                byte[] payload = System.Text.Encoding.UTF8.GetBytes(string.Concat(events.Select(e => $"event: {e["type"]}\ndata: {e.ToJsonString()}\n\n")));
                try { await context.Response.OutputStream.WriteAsync(payload, token); context.Response.Close(); } catch (System.Net.HttpListenerException) { /* The client left. */ }
            }
        }, token);
        using var daemon = new Daemon(env: new Dictionary<string, string?> { ["NEXUS_RELAY_HOST"] = "all" });
        string mcp = Path.Join(iso.Root, "mcp.json"), settings = Path.Join(iso.Root, "claude-settings.json"), session = Guid.NewGuid().ToString();
        File.WriteAllText(mcp, new JsonObject { ["mcpServers"] = new JsonObject { ["nexus-relay"] = new JsonObject { ["type"] = "http", ["url"] = $"http://127.0.0.1:{daemon.Port}/mcp?agent=claude", ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + Daemon.Token } } } }.ToJsonString());
        // The plugin's own matcher, on the engine under test.
        string matcher = JsonNode.Parse(File.ReadAllText(Path.Join(Paths.Repo(), "plugin", "hooks", "hooks.json")))!["hooks"]!["PreToolUse"]!.AsArray().Single()!["matcher"]!.ToString();
        File.WriteAllText(settings, new JsonObject { ["hooks"] = new JsonObject { ["PreToolUse"] = new JsonArray(new JsonObject { ["matcher"] = matcher, ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = $"\"{Native.Exe.Replace('\\', '/')}\" --edit-guard claude" }, new JsonObject { ["type"] = "command", ["command"] = "[ -f \"$CLAUDE_CONFIG_DIR/sessions/$CLAUDE_PID.json\" ] && echo known > \"$CLAUDE_CONFIG_DIR/pid.txt\"; true" }) }) } }.ToJsonString());
        var ran = await Task.Run(() => Native.RunFile(exe, ["-p", "Reserve the folder.", "--model", "claude-fixture", "--session-id", session, "--mcp-config", mcp, "--strict-mcp-config", "--settings", settings, "--allowedTools", $"{tool},{look},Agent"], "", work, new Dictionary<string, string?>
        {
            ["CLAUDE_CONFIG_DIR"] = config, ["USERPROFILE"] = home, ["HOME"] = home, ["ANTHROPIC_API_KEY"] = "sk-ant-test-nexusrelay", ["ANTHROPIC_AUTH_TOKEN"] = null, ["CLAUDE_CODE_OAUTH_TOKEN"] = null,
            ["ANTHROPIC_BASE_URL"] = $"http://localhost:{port}", ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1", ["ENABLE_TOOL_SEARCH"] = "false", ["CLAUDE_CODE_SESSION_ID"] = null, ["CLAUDECODE"] = null,
        }, timeoutS: 90), token);
        api.Stop();
        await serving;
        var held = Reservations.Active(iso.Box());
        Assert.True(held.Count == 1, $"no reservation: exit {ran.Code} {ran.Out} {ran.Err}");
        Assert.Equal(session, held[0]["session"]?.ToString());
        // The same note says which folder the conversation was opened in (ProjectFolder).
        Assert.True(ProjectFolder.SameFolder(work, ToolCaller.FolderOf(iso.Box(), new JsonObject { [ToolCaller.MetaKey] = "toolu_fixture01" })));
        bool Child(string call) => Asker.IsSubAgent(iso.Box(), "claude", new JsonObject { [ToolCaller.MetaKey] = call });
        Assert.False(Child("toolu_fixture01")); Assert.True(Child("toolu_fixture03"), $"no sub-agent seen: {ran.Out} {ran.Err}");
        Assert.True(File.Exists(Path.Join(config, "pid.txt")), "CLAUDE_PID no longer names the Claude Code process in its hooks");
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
            // The entry is written at start, then completed with the session's state (updatedAt) a moment later (22/12/2026).
            AppTransport.Wait(() => RelayBox.ReadJson(entryPath)?["updatedAt"] is not null, 30);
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
