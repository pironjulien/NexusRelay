using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>Black-box MCP protocol of the native engine (stdio and loopback HTTP), no AI touched.</summary>
public sealed class ProtocolTests : IDisposable
{
    private readonly Isolation iso = new();
    public ProtocolTests() => iso.Set("NEXUS_RELAY_HOST", "claude");
    public void Dispose() => iso.Dispose();

    public static readonly string[] ExpectedTools =
        ["send", "close", "inbox", "read", "reply", "progress", "cancel", "wait_reply", "track", "reserve", "release", "reservations",
         "search", "summary", "status", "selftest"];

    /// <summary>initialize answers the client's version only when the engine speaks it, otherwise its latest one.</summary>
    [Theory]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2026-06-30", "2025-11-25")]
    [InlineData("2026-07-28", "2025-11-25")]
    [InlineData(null, "2025-11-25")]
    public void Initialize_negotiates_a_spoken_version(string? requested, string expected)
    {
        var init = Native.Rpc("initialize");
        if (requested is not null) init["params"]!["protocolVersion"] = requested;
        var answer = Native.Stdio("claude", init)[0]["result"]!;
        Assert.Equal(expected, answer["protocolVersion"]?.ToString());
    }

    /// <summary>MCP 2026-07-28 on HTTP: headers must repeat the body, unknown versions and removed methods are refused,
    /// answers carry resultType and no session.</summary>
    [Fact]
    public void Http_stateless_requests_follow_the_final_revision()
    {
        using var daemon = new Daemon(fixture: false, env: new Dictionary<string, string?> { ["NEXUS_RELAY_WAKE_SINCE"] = null });
        JsonObject Modern(string method, string version = "2026-07-28", JsonObject? extra = null)
        {
            var parameters = new JsonObject { ["_meta"] = new JsonObject { [StatelessMcp.MetaVersion] = version, ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject() } };
            foreach (var (key, value) in extra ?? []) parameters[key] = value?.DeepClone();
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 9, ["method"] = method, ["params"] = parameters };
        }
        Dictionary<string, string> Headers(string method, string version = "2026-07-28", string? name = null)
        {
            var headers = new Dictionary<string, string> { ["MCP-Protocol-Version"] = version, ["Mcp-Method"] = method };
            if (name is not null) headers["Mcp-Name"] = name;
            return headers;
        }

        using (var listed = daemon.Post("claude", Modern("tools/list"), headers: Headers("tools/list")))
        {
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            Assert.False(listed.Headers.Contains("Mcp-Session-Id"));
            var result = JsonNode.Parse(listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult())!["result"]!;
            Assert.Equal("complete", result["resultType"]?.ToString());
            Assert.Equal(McpServer.BuildToolsList().Count, result["tools"]!.AsArray().Count);
        }
        using (var called = daemon.Post("claude", Modern("tools/call", extra: new() { ["name"] = "status", ["arguments"] = new JsonObject() }), headers: Headers("tools/call", name: "status")))
            Assert.Equal("claude", JsonNode.Parse(called.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult())!["result"]!["structuredContent"]!["me"]?.ToString());
        using (var mismatch = daemon.Post("claude", Modern("tools/list"), headers: Headers("tools/call")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
            Assert.Equal(StatelessMcp.HeaderMismatch, JsonNode.Parse(mismatch.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult())!["error"]!["code"]!.GetValue<int>());
        }
        using (var wrongName = daemon.Post("claude", Modern("tools/call", extra: new() { ["name"] = "status", ["arguments"] = new JsonObject() }), headers: Headers("tools/call", name: "send")))
            Assert.Equal(HttpStatusCode.BadRequest, wrongName.StatusCode);
        using (var unsupported = daemon.Post("claude", Modern("tools/list", "2099-01-01"), headers: Headers("tools/list", "2099-01-01")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
            Assert.Equal(StatelessMcp.UnsupportedProtocolVersion, JsonNode.Parse(unsupported.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult())!["error"]!["code"]!.GetValue<int>());
        }
        using (var removed = daemon.Post("claude", Modern("ping"), headers: Headers("ping")))
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        var fromPage = Headers("tools/list");
        fromPage["Origin"] = "https://example.com";
        using (var refused = daemon.Post("claude", Modern("tools/list"), headers: fromPage))
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    /// <summary>With the default host (all), status() shows the last selftest of each direction, whoever ran it; the
    /// message of a selftest names nobody and claims no authorization.</summary>
    [Fact]
    public void Status_shows_the_last_selftest_of_each_agent_with_the_default_host()
    {
        iso.Set("NEXUS_RELAY_LANG", "en");
        using var daemon = new Daemon(env: new Dictionary<string, string?> { ["NEXUS_RELAY_HOST"] = "all" });
        var box = iso.Box();
        box.SetState("selftest-antigravity-codex", new() { ["source"] = "antigravity", ["to"] = "codex", ["at"] = "2026-01-01T00:00:00Z", ["result"] = "older" });
        box.SetState("selftest-codex-claude", new() { ["source"] = "codex", ["to"] = "claude", ["at"] = "2026-01-02T00:00:00Z", ["result"] = "confirmed by recipient reply" });

        string id = Native.Data(daemon.Rpc(Native.Call("selftest", new() { ["to"] = "codex", ["timeout_s"] = 1 }))!.AsObject())["test"]!["id"]!.ToString();
        string text = box.Get(id)!.Text;
        Assert.StartsWith("NexusRelay technical wake test.", text);
        Assert.DoesNotContain("authorized", text);

        var shown = Native.Data(daemon.Rpc(Native.Call("status"))!.AsObject())["selftest"]!.AsArray().ToDictionary(s => s!["to"]!.ToString(), s => s!);
        Assert.Equal(["antigravity", "claude", "codex"], shown.Keys.Order());
        Assert.Equal("claude", shown["codex"]["source"]?.ToString());
        Assert.Equal(id, shown["codex"]["id"]?.ToString());
        Assert.Equal("codex", shown["claude"]["source"]?.ToString());
        Assert.Equal("not tested", shown["antigravity"]["result"]?.ToString());
    }

    /// <summary>MCP Tasks: a client that declares the extension gets wait_reply as a task, polls tasks/get until the
    /// peer's answer is the result, and can cancel another wait; a client without it, or another agent, cannot.</summary>
    [Fact]
    public void Http_wait_reply_runs_as_a_task_for_a_declaring_client()
    {
        using var daemon = new Daemon(fixture: false, env: new Dictionary<string, string?> { ["NEXUS_RELAY_WAKE_SINCE"] = null });
        var ct = TestContext.Current.CancellationToken;
        JsonObject Modern(string method, JsonObject parameters, bool tasks = true)
        {
            var caps = new JsonObject();
            if (tasks) caps["extensions"] = new JsonObject { [RelayTasks.Extension] = new JsonObject() };
            parameters["_meta"] = new JsonObject { [StatelessMcp.MetaVersion] = StatelessMcp.Version, [RelayTasks.MetaClientCapabilities] = caps };
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 11, ["method"] = method, ["params"] = parameters };
        }
        Dictionary<string, string> Headers(string method, string? name = null)
        {
            var headers = new Dictionary<string, string> { ["MCP-Protocol-Version"] = StatelessMcp.Version, ["Mcp-Method"] = method };
            if (name is not null) headers["Mcp-Name"] = name;
            return headers;
        }
        JsonNode Send(string agent, JsonObject body, Dictionary<string, string> headers)
        {
            using var response = daemon.Post(agent, body, headers: headers);
            return JsonNode.Parse(response.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult())!;
        }
        JsonNode Wait(string id, bool tasks = true) => Send("claude",
            Modern("tools/call", new JsonObject { ["name"] = "wait_reply", ["arguments"] = new JsonObject { ["id"] = id, ["timeout_s"] = 60 } }, tasks), Headers("tools/call", "wait_reply"));
        JsonNode Get(string agent, string taskId) => Send(agent, Modern("tasks/get", new JsonObject { ["taskId"] = taskId }), Headers("tasks/get", taskId));

        using (var discovered = daemon.Post("claude", Modern("server/discover", new JsonObject()), headers: Headers("server/discover")))
            Assert.NotNull(JsonNode.Parse(discovered.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult())!["result"]!["capabilities"]!["extensions"]![RelayTasks.Extension]);

        string id = Native.Data(daemon.Rpc(Native.Call("send", new() { ["to"] = "codex", ["text"] = "Tâche de test", ["topic"] = "tasktest" }))!.AsObject())["id"]!.ToString();
        var created = Wait(id)["result"]!;
        Assert.Equal("task", created["resultType"]!.ToString());
        Assert.Equal("working", created["status"]!.ToString());
        string taskId = created["taskId"]!.ToString();
        Assert.Equal("working", Get("claude", taskId)["result"]!["status"]!.ToString());
        Assert.Equal(-32602, Get("codex", taskId)["error"]!["code"]!.GetValue<int>());

        daemon.Rpc(Native.Call("reply", new() { ["id"] = id, ["text"] = "Réponse de test", ["state"] = "done" }), agent: "codex");
        JsonNode? done = null;
        for (var deadline = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < deadline; Thread.Sleep(250))
        {
            done = Get("claude", taskId)["result"]!;
            if (done["status"]!.ToString() != "working") break;
        }
        Assert.Equal("completed", done!["status"]!.ToString());
        Assert.Equal("complete", done["resultType"]!.ToString());
        var answer = JsonNode.Parse(done["result"]!["content"]![0]!["text"]!.ToString())!;
        Assert.Equal("success", answer["status"]!.ToString());
        Assert.Contains("Réponse de test", answer.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        string other = Native.Data(daemon.Rpc(Native.Call("send", new() { ["to"] = "codex", ["text"] = "À annuler", ["topic"] = "tasktest" }))!.AsObject())["id"]!.ToString();
        string cancelled = Wait(other)["result"]!["taskId"]!.ToString();
        Send("claude", Modern("tasks/cancel", new JsonObject { ["taskId"] = cancelled }), Headers("tasks/cancel", cancelled));
        Assert.Equal("cancelled", Get("claude", cancelled)["result"]!["status"]!.ToString());

        string plain = Native.Data(daemon.Rpc(Native.Call("send", new() { ["to"] = "codex", ["text"] = "Sans tâche", ["topic"] = "tasktest" }))!.AsObject())["id"]!.ToString();
        var waited = Send("claude", Modern("tools/call", new JsonObject { ["name"] = "wait_reply", ["arguments"] = new JsonObject { ["id"] = plain, ["timeout_s"] = 1 } }, tasks: false), Headers("tools/call", "wait_reply"))["result"]!;
        Assert.Equal("complete", waited["resultType"]!.ToString());
    }

    /// <summary>A client gone without tasks/cancel (app closed): the answer that comes later is not marked read for nobody.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_task_nobody_polls_any_more_leaves_the_answer_unread(bool polled)
    {
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = iso.Box();
        var ask = box.Post("claude", "codex", "fixture", "tasktest");
        double now = 1000;
        string task = RelayTasks.Start("claude", "fixture", () => McpServer.CallToolPayload("wait_reply", new() { ["id"] = ask.Id, ["timeout_s"] = 30 }, "claude"), () => Volatile.Read(ref now))["taskId"]!.ToString();
        Wait.Until(() => box.State("waited")?.ContainsKey(ask.Id) == true, 5, "the wait reserved");
        Volatile.Write(ref now, now + RelayTasks.SilentSeconds - 1);
        Assert.Equal("working", RelayTasks.Get("claude", task)["status"]?.ToString());
        Volatile.Write(ref now, now + (polled ? RelayTasks.SilentSeconds - 1 : RelayTasks.SilentSeconds + 1));
        if (!polled) Wait.Until(() => box.Marked(RelayBox.AbandonedWaits, ask.Id), 5, "the wait given up");
        var answer = box.Post("codex", "claude", "fixture answer", "tasktest", replyTo: ask.Id);
        Wait.Until(() => RelayTasks.Get("claude", task)["status"]?.ToString() == (polled ? "completed" : "cancelled"), 5, "the task ended");
        Assert.Equal(polled, box.IsRead(answer));
    }

    /// <summary>The answer of a background wait is marked read when tasks/get returns it, and is reserved until then. The client that
    /// closed just after a poll used to lose it: marked read within the minute, for nobody.</summary>
    [Theory]
    [InlineData("polled")]
    [InlineData("fetched")]
    [InlineData("gone")]
    [InlineData("cancelled")]
    public void A_background_answer_is_read_only_once_fetched(string end)
    {
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = iso.Box();
        var ask = box.Post("claude", "codex", "fixture", "tasktest");
        var late = box.Post("claude", "codex", "earlier", "tasktest");
        box.Mark(RelayBox.AbandonedWaits, late.Id);
        var lateAnswer = box.Post("codex", "claude", "late answer", "tasktest", replyTo: late.Id);
        double now = 1000; bool done = false;
        string task = RelayTasks.Start("claude", "fixture", () =>
        {
            var payload = McpServer.CallToolPayload("wait_reply", new() { ["id"] = ask.Id, ["timeout_s"] = 30 }, "claude");
            Volatile.Write(ref done, true);
            return payload;
        }, () => Volatile.Read(ref now))["taskId"]!.ToString();
        var answer = box.Post("codex", "claude", "fixture answer", "tasktest", replyTo: ask.Id);
        if (end == "polled") // asked for without a pause: whatever the moment, the result is never given without being read
        {
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (RelayTasks.Get("claude", task)["result"] is null) Assert.True(limit.Elapsed.TotalSeconds < 5, "no result");
            Assert.True(box.IsRead(answer));
            return;
        }
        Wait.Until(() => Volatile.Read(ref done), 5, "the wait ended");
        Assert.False(box.IsRead(answer));
        Assert.False(box.IsRead(lateAnswer));   // not asked for: left to a call whose result is sure to be seen
        Assert.True(RelayRuntime.BeingWaitedFor(box, answer));
        Assert.Contains("already reserved", McpServer.CallToolPayload("wait_reply", new() { ["id"] = ask.Id, ["timeout_s"] = 1 }, "claude")["error"]?.ToString());
        Assert.True(box.Marked(RelayBox.AbandonedWaits, ask.Id));   // a restarted relay finds it again
        if (end == "gone") Volatile.Write(ref now, now + RelayTasks.SilentSeconds + 1);
        else if (end == "cancelled") RelayTasks.Cancel("claude", task);
        else Assert.Contains("fixture answer", RelayTasks.Get("claude", task)["result"]!.ToJsonString());
        Wait.Until(() => !RelayRuntime.BeingWaitedFor(box, answer), 5, "the reservation ended");
        Assert.Equal(end == "fetched", box.IsRead(answer));
    }

    /// <summary>The updater reads GitHub again on an update request, after a day, and, at most hourly, when its cache
    /// names a version older than the running one (it answered "up to date" from a stale cache for up to a day).</summary>
    [Theory]
    [InlineData(100, 0, "1.18.25", "1.18.25", false, false)]   // fresh cache, same version: no request
    [InlineData(100, 0, "1.18.25", "1.18.25", true, true)]     // update request: always checked
    [InlineData(90_000, 0, "1.18.25", "1.18.25", false, true)] // a day old
    [InlineData(4_000, 0, "1.18.23", "1.18.24", false, true)]  // cache older than the running build
    [InlineData(100, 0, "1.18.23", "1.18.24", false, false)]   // ... but not more than hourly
    [InlineData(100, 0, null, "1.18.24", false, false)]        // failed check: retried after a day, not every loop
    public void Updater_refreshes_a_stale_latest_version(double now, double checkedAt, string? latest, string running, bool force, bool expected) =>
        Assert.Equal(expected, NativeUpdater.NeedsRefresh(now, checkedAt, latest, running, force));

    [Theory]
    [InlineData("=?base64?c3RhdHVz?=", "status")]
    [InlineData("status", "status")]
    [InlineData("=?base64?not base64?=", "=?base64?not base64?=")]
    public void Header_values_in_base64_are_decoded(string raw, string expected) => Assert.Equal(expected, StatelessMcp.Decode(raw));

    [Fact]
    public void Stdio_discover_tools_and_full_room_cycle()
    {
        var first = Native.Stdio("claude", Native.Rpc("server/discover"), Native.Rpc("tools/list"));
        var discover = first[0]["result"]!;
        Assert.Equal("2026-07-28", discover["supportedVersions"]?[0]?.ToString());
        Assert.Equal("complete", discover["resultType"]?.ToString());
        Assert.Equal("private", discover["cacheScope"]?.ToString());
        Assert.True(discover["ttlMs"]!.GetValue<int>() > 0);
        Assert.Equal("nexus-relay", discover["_meta"]?[StatelessMcp.MetaServerInfo]?["name"]?.ToString());
        Assert.Equal(RelayPaths.Version, discover["_meta"]?[StatelessMcp.MetaServerInfo]?["version"]?.ToString());
        Assert.Equal(ExpectedTools.Order(), (first[1]["result"]!["tools"] as JsonArray)!.Select(t => t!["name"]!.ToString()).Order());

        var sent = Native.Data(Native.Stdio("claude", Native.Call("send", new() { ["to"] = "codex", ["text"] = "Vérifie la migration C# avec caractères accentués éèê", ["topic"] = "nexusrelay" }))[0]);
        Assert.Equal("success", sent["status"]?.ToString());
        string id = sent["id"]!.ToString();
        Assert.Equal("error", Native.Data(Native.Stdio("codex", Native.Call("send", new() { ["to"] = "claude", ["text"] = "Interdit", ["topic"] = "nexusrelay" }))[0])["status"]?.ToString());

        var codex = Native.Stdio("codex",
            Native.Call("inbox"),
            Native.Call("progress", new() { ["id"] = id, ["note"] = "Vérification en cours" }),
            Native.Call("read", new() { ["id"] = id }),
            Native.Call("reply", new() { ["id"] = id, ["text"] = "Parité confirmée dans Program.cs:10 (gravité basse).", ["vote"] = "agree", ["state"] = "done" }));
        var unread = Native.Data(codex[0])["unread"] as JsonArray;
        Assert.Single(unread!);
        Assert.Contains("⟦relay:", unread![0]!["text"]!.ToString());
        Assert.Equal("en cours", Native.Data(codex[1])["state"]?.ToString());
        Assert.Equal(id, Native.Data(codex[2])["message"]?["id"]?.ToString());
        Assert.Equal("success", Native.Data(codex[3])["status"]?.ToString());

        var follow = Native.Stdio("claude",
            Native.Call("track", new() { ["id"] = id }),
            Native.Call("search", new() { ["query"] = "accentues eee", ["topic"] = "nexusrelay" }),
            Native.Call("summary", new() { ["topic"] = "nexusrelay" }),
            Native.Call("close", new() { ["topic"] = "nexusrelay" }));
        Assert.Equal("répondu", Native.Data(follow[0])["state"]?.ToString());
        Assert.Equal(1, Native.Data(follow[1])["total"]!.GetValue<int>());
        Assert.Equal(1, Native.Data(follow[2])["answered_total"]!.GetValue<int>());
        Assert.Equal(0, Native.Data(follow[2])["open_total"]!.GetValue<int>());
        Assert.True(Native.Data(follow[3])["closed"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Join(iso.Relay, "v1", "salon", "nexusrelay.md")));
    }

    [Fact]
    public void Cancel_reservations_and_edit_guard_for_codex_and_antigravity()
    {
        var sent = Native.Stdio("claude",
            Native.Call("send", new() { ["to"] = "codex", ["text"] = "A annuler", ["topic"] = "canceltest" }),
            Native.Call("send", new() { ["to"] = "codex", ["text"] = "Deja lu", ["topic"] = "canceltest" }));
        string unread = Native.Data(sent[0])["id"]!.ToString(), read = Native.Data(sent[1])["id"]!.ToString();
        Native.Stdio("codex", Native.Call("read", new() { ["id"] = read }));
        var cancels = Native.Stdio("claude", Native.Call("cancel", new() { ["id"] = unread }), Native.Call("cancel", new() { ["id"] = read }));
        Assert.Equal("annulé", Native.Data(cancels[0])["state"]?.ToString());
        Assert.Equal("error", Native.Data(cancels[1])["status"]?.ToString());

        string protectedFile = Path.Join(iso.Root, "protected.py");
        Native.Stdio("claude", Native.Call("reserve", new() { ["paths"] = new JsonArray(protectedFile), ["reason"] = "refactoring critique" }));
        var codex = Native.Run(["--edit-guard", "codex"], new JsonObject { ["session_id"] = "sess-codex-1", ["tool_name"] = "apply_patch", ["tool_input"] = new JsonObject { ["command"] = $"*** Update File: {protectedFile}\n@@\n" } }.ToJsonString());
        Assert.Equal("deny", JsonNode.Parse(codex.Out)!["hookSpecificOutput"]?["permissionDecision"]?.ToString());
        var agy = Native.Run(["--edit-guard", "antigravity"], new JsonObject { ["conversationId"] = "conv-agy-1", ["stepIdx"] = 3, ["toolCall"] = new JsonObject { ["args"] = new JsonObject { ["Path"] = protectedFile } } }.ToJsonString());
        Assert.Equal("deny", JsonNode.Parse(agy.Out)!["decision"]?.ToString());

        // 30/11/2026: Defender quarantined the engine and the hooks of Codex and Antigravity, which then failed,
        // refused every file edit on the PC. Their command lines, run as both apps run them (cmd.exe /c), still carry
        // the engine's refusal, and exit 0 when the engine is missing or cannot be started.
        string agyEvent = new JsonObject { ["conversationId"] = "conv-agy-2", ["stepIdx"] = 4, ["toolCall"] = new JsonObject { ["args"] = new JsonObject { ["Path"] = protectedFile } } }.ToJsonString();
        Ran Hook(string command) => Native.RunFile("cmd.exe", ["/d", "/c", command], agyEvent);
        var guarded = Hook(Registration.Command(Native.Exe, "antigravity"));
        Assert.Equal(0, guarded.Code);
        Assert.Equal("deny", JsonNode.Parse(guarded.Out)!["decision"]?.ToString());
        string absent = Registration.Command(Path.Join(iso.Root, "absent", "NexusRelay.exe"), "antigravity");
        var open = Hook(absent);
        Assert.Equal(0, open.Code);
        Assert.Equal("", open.Out.Trim());
        Assert.NotEqual("", open.Err.Trim());  // cmd.exe names the missing engine: the agent is told, the edit goes through
        Assert.NotEqual(0, Hook(absent[..^Registration.FailOpen("antigravity").Length]).Code);  // what 1.18.3 declared
        // The Codex plugin and Claude's hooks carry the same rule in their own manifests.
        string manifests = Path.Join(Paths.Repo(), "plugin");
        foreach (var command in JsonNode.Parse(File.ReadAllText(Path.Join(manifests, ".codex-plugin", "plugin.json")))!["hooks"]!["hooks"]!.AsObject().SelectMany(e => e.Value!.AsArray()).SelectMany(g => g!["hooks"]!.AsArray()).Select(h => h!["command"]!.ToString()))
            Assert.EndsWith(Registration.FailOpen("codex"), command, StringComparison.Ordinal);
    }

    /// <summary>Raw cmd.exe /d /c line, as Codex and Antigravity hand it to cmd.exe (no argument re-quoting).</summary>
    private static Ran Cmd(string line, string input, IDictionary<string, string?> env, string? cwd = null)
    {
        var start = Native.Start("cmd.exe", [], cwd, env);
        start.Arguments = "/d /c " + line;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(input); process.StandardInput.Close();
        Assert.True(process.WaitForExit(30_000), line);
        return new(process.ExitCode, output.Result, error.Result);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("with space (and) & more")]
    public void The_codex_hook_line_gives_the_engine_s_answer_from_any_shell(string profile)
    {
        // 28/12/2026: Codex runs the line with PowerShell, where "&" starts a job and "exit /b 0" exits 1: every hook was
        // noted as failed, and its answer mixed with the job's text.
        string home = Path.Join(iso.Root, "profiles", profile), state = Path.Join(home, ".nexus", "nexus-relay"), bin = Path.Join(state, "bin");
        string project = Path.Join(iso.Root, "project"), kept = Path.Join(project, "réservé.py"), log = Path.Join(state, Registration.HookFailures);
        Directory.CreateDirectory(bin); Directory.CreateDirectory(project);
        foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Join(bin, Path.GetFileName(file)));
        Native.Stdio("claude", Native.Call("reserve", new() { ["paths"] = new JsonArray(kept), ["reason"] = "refactoring critique" }));
        // No cwd in the event: the relative path is resolved from the current folder, which the line must keep.
        string input = new JsonObject { ["session_id"] = "sess-codex-shell", ["tool_name"] = "apply_patch", ["tool_input"] = new JsonObject { ["command"] = "*** Update File: réservé.py\n@@\n" } }.ToJsonString();
        string plugin = JsonNode.Parse(File.ReadAllText(Path.Join(Paths.Repo(), "plugin", ".codex-plugin", "plugin.json")))!["hooks"]!["hooks"]!["PreToolUse"]![0]!["hooks"]![0]!["command"]!.ToString();
        var env = new Dictionary<string, string?> { ["USERPROFILE"] = home };
        Ran Shell(string shell, string line) => shell == "cmd" ? Cmd(line, input, env, project) : Native.RunFile(shell, ["-NoProfile", "-Command", line], input, project, env);
        string[] shells = ["pwsh", "powershell", "cmd"], lines = [plugin, Registration.Command(Path.Join(bin, "NexusRelay.exe"), "codex")];
        // The mark around a peer's words is drawn at each call.
        static Ran Same(Ran ran) => ran with { Out = System.Text.RegularExpressions.Regex.Replace(ran.Out, "relay:[0-9a-f]{8}", "relay:") };
        string direct = Same(Native.RunFile(Path.Join(bin, "NexusRelay.exe"), ["--edit-guard", "codex"], input, project, env)).Out;
        Assert.Equal("deny", JsonNode.Parse(direct)!["hookSpecificOutput"]?["permissionDecision"]?.ToString());
        foreach (string shell in shells)
            foreach (string line in lines)
                Assert.Equal(new Ran(0, direct, ""), Same(Shell(shell, line)));
        Assert.False(File.Exists(log));
        File.Delete(Path.Join(bin, "NexusRelay.exe"));
        foreach (string shell in shells)
            foreach (string line in lines)
            {
                var open = Shell(shell, line);
                Assert.True(open is { Code: 0, Out: "" } && open.Err.Length > 0, $"{shell}: {line} -> {open}");
            }
        Assert.Equal(shells.Length * lines.Length, File.ReadAllLines(log).Length);
    }

    [Fact]
    public void A_hook_that_cannot_start_the_engine_leaves_a_trace_and_never_blocks()
    {
        // 30/11/2026: the quarantined engine left no trace at all, the hooks' fallback being silent by design. Every hook
        // line now dates its failure in ~\.nexus\nexus-relay\hook-failures.log, and still never fails, whatever the profile path.
        const string agyEvent = """{"conversationId":"conv-trace","stepIdx":1,"toolCall":{"args":{"Path":"C:\\x.txt"}}}""";
        string codexManifest = Path.Join(Paths.Repo(), "plugin", ".codex-plugin", "plugin.json");
        var codexLines = JsonNode.Parse(File.ReadAllText(codexManifest))!["hooks"]!["hooks"]!.AsObject().SelectMany(e => e.Value!.AsArray()).SelectMany(g => g!["hooks"]!.AsArray()).Select(h => h!["command"]!.ToString()).ToList();
        Assert.Equal(3, codexLines.Count);
        foreach (string profile in new[] { "plain", "with space", "with(paren)" })
        {
            string home = Path.Join(iso.Root, "profiles", profile);
            string state = Path.Join(home, ".nexus", "nexus-relay");
            Directory.CreateDirectory(state);
            var env = new Dictionary<string, string?> { ["USERPROFILE"] = home };
            foreach (string line in codexLines.Append(Registration.Command(Path.Join(home, "absent", "NexusRelay.exe"), "antigravity")))
            {
                var ran = Cmd(line, agyEvent, env);
                Assert.True(ran.Code == 0, $"{profile}: {line} -> {ran.Code} {ran.Err}");
                Assert.Equal("", ran.Out.Trim());
            }
            string log = Path.Join(state, Registration.HookFailures);
            var lines = File.ReadAllLines(log);
            Assert.Equal(3, lines.Count(l => l.TrimEnd().EndsWith("edit_guard codex", StringComparison.Ordinal)));
            if (!profile.Contains(' ', StringComparison.Ordinal)) Assert.Single(lines, l => l.TrimEnd().EndsWith("edit_guard antigravity", StringComparison.Ordinal));
        }
        // With the engine present, the same lines answer as before and leave nothing.
        string installed = Path.Join(iso.Root, "profiles", "installed");
        string bin = Path.Join(installed, ".nexus", "nexus-relay", "bin");
        Directory.CreateDirectory(bin);
        var engine = Cmd(Registration.Command(Native.Exe, "antigravity"), agyEvent, new Dictionary<string, string?> { ["USERPROFILE"] = installed });
        Assert.Equal(0, engine.Code);
        Assert.False(File.Exists(Path.Join(installed, ".nexus", "nexus-relay", Registration.HookFailures)));

        // Claude Code's hooks run with bash (Git for Windows): same trace, never a failed hook.
        string bash = GitBash();
        string claudeHome = Path.Join(iso.Root, "profiles", "claude");
        Directory.CreateDirectory(Path.Join(claudeHome, ".nexus", "nexus-relay"));
        var hooks = JsonNode.Parse(File.ReadAllText(Path.Join(Paths.Repo(), "plugin", "hooks", "hooks.json")))!["hooks"]!.AsObject();
        var short_ = hooks.SelectMany(e => e.Value!.AsArray()).SelectMany(g => g!["hooks"]!.AsArray()).Where(h => h!["asyncRewake"] is null).Select(h => h!["command"]!.ToString()).ToList();
        Assert.Equal(8, short_.Count);
        // An interrupted turn has no Stop: Interrupt (Claude Code 2.1.335) releases the conversation's leases too.
        Assert.Contains("--edit-guard claude --finish-session", hooks["Interrupt"]!.AsArray().Single()!["hooks"]!.AsArray().Single()!["command"]!.ToString(), StringComparison.Ordinal);
        foreach (string line in short_)
        {
            string hook = line.Contains("--notice", StringComparison.Ordinal) ? "notice" : "edit_guard";
            Assert.EndsWith(Registration.ClaudeFailOpen(hook), line, StringComparison.Ordinal);
            var ran = Native.RunFile(bash, ["-c", line], "{}", env: new Dictionary<string, string?> { ["HOME"] = claudeHome.Replace('\\', '/') });
            Assert.True(ran.Code == 0, $"{line} -> {ran.Code} {ran.Err}");
        }
        var traces = File.ReadAllLines(Path.Join(claudeHome, ".nexus", "nexus-relay", Registration.HookFailures));
        Assert.Equal(8, traces.Length);
        Assert.Equal(2, traces.Count(l => l.EndsWith(" notice claude", StringComparison.Ordinal)));
        Assert.All(traces, l => Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z (edit_guard|notice) claude$", l));

        // status() names the file and its last lines.
        iso.Set("USERPROFILE", claudeHome);
        var logs = McpServer.Logs();
        Assert.Equal(Path.Join(claudeHome, ".nexus", "nexus-relay", Registration.HookFailures), logs["hook_failures"]!["path"]!.ToString());
        Assert.Equal(5, logs["hook_failures"]!["last"]!.AsArray().Count);
    }

    /// <summary>Git for Windows' bash, the one Claude Code runs hooks with (never WSL's bash.exe of System32).</summary>
    private static string GitBash()
    {
        string execPath = Native.RunFile("git", ["--exec-path"]).Out.Trim().Replace('/', '\\');
        for (var dir = new DirectoryInfo(execPath); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Join(dir.FullName, "bin", "bash.exe");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Git for Windows' bash.exe not found from " + execPath);
    }

    [Fact]
    public void Http_loopback_token_discover_status_and_exchange()
    {
        using var daemon = new Daemon(fixture: false, env: new Dictionary<string, string?> { ["NEXUS_RELAY_WAKE_SINCE"] = null });
        using (var unauthorized = daemon.Post("claude", new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "ping" }, token: null))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using (var http = new HttpClient())
        {
            http.DefaultRequestHeaders.Authorization = new("Bearer", Daemon.Token);
            foreach (string route in new[] { "/api/update", "/api/status" })  // the update state, read by NexusSystem
            {
                var state = JsonNode.Parse(http.GetStringAsync($"http://127.0.0.1:{daemon.Port}{route}", TestContext.Current.CancellationToken).GetAwaiter().GetResult())!;
                Assert.Equal("relay", state["product"]?.ToString());
                Assert.Equal(RelayPaths.Version, state["version"]?.ToString());
                Assert.Equal("native", state["runtime"]?.ToString());
            }
            // No standalone SSE stream: GET /mcp is a clean 405, not a dropped connection.
            using var get = http.GetAsync($"http://127.0.0.1:{daemon.Port}/mcp?agent=claude", TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        }
        var discover = daemon.Rpc(Native.Rpc("server/discover"))!["result"]!;
        Assert.Equal("2026-07-28", discover["supportedVersions"]?[0]?.ToString());
        var status = daemon.Rpc(Native.Call("status"))!["result"]!["structuredContent"]!;
        Assert.Equal("claude", status["me"]?.ToString());
        Assert.Equal("claude", status["host"]?.ToString());
        string id = Native.Data(daemon.Rpc(Native.Call("send", new() { ["to"] = "antigravity", ["text"] = "Ping HTTP", ["topic"] = "httptest" }))!.AsObject())["id"]!.ToString();
        Assert.Single((Native.Data(daemon.Rpc(Native.Call("inbox"), "antigravity")!.AsObject())["unread"] as JsonArray)!);
        Assert.Equal(id, Native.Data(daemon.Rpc(Native.Call("read", new() { ["id"] = id }), "antigravity")!.AsObject())["message"]?["id"]?.ToString());
        Assert.Equal("success", Native.Data(daemon.Rpc(Native.Call("reply", new() { ["id"] = id, ["text"] = "Pong HTTP", ["info"] = true }), "antigravity")!.AsObject())["status"]?.ToString());
    }

    [Fact]
    public void Http_health_reports_runtime_identity_and_graceful_restart()
    {
        using var daemon = new Daemon();
        var health = JsonNode.Parse(daemon.Health().Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult())!;
        Assert.Equal("ok", health["status"]?.ToString());
        Assert.Equal("nexus-relay", health["service"]?.ToString());
        Assert.Equal("native", health["runtime"]?.ToString());
        Assert.Equal(daemon.Process.Id, health["pid"]!.GetValue<int>());
        Assert.Null(health["activities"]);
        File.WriteAllText(Path.Join(iso.Relay, "daemon-restart.request"), "force test");
        Assert.True(daemon.Process.WaitForExit(10_000));
        Assert.Equal(0, daemon.Process.ExitCode);
    }

    [Fact]
    public void A_held_restart_file_delays_the_restart_without_losing_it()
    {
        using var daemon = new Daemon();
        string request = Path.Join(iso.Relay, "daemon-restart.request");
        using (File.Open(request + ".lue", FileMode.Create, FileAccess.Write, FileShare.Read))   // left by an earlier restart, held by another program
        {
            File.WriteAllText(request, "force test");
            Assert.False(daemon.Process.WaitForExit(3000));
        }
        Assert.True(daemon.Process.WaitForExit(10_000));
        Assert.Equal(0, daemon.Process.ExitCode);
    }

    private static JsonObject WaitCall(JsonArray ids, int requestId = 89, int timeout = 1) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = requestId, ["method"] = "tools/call",
        ["params"] = new JsonObject { ["name"] = "wait_reply", ["arguments"] = new JsonObject { ["id"] = ids, ["timeout_s"] = timeout }, ["_meta"] = new JsonObject { ["progressToken"] = "parity-progress" } },
    };
    private static JsonObject Cancelled(int requestId) => new() { ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled", ["params"] = new JsonObject { ["requestId"] = requestId, ["reason"] = "fixture interrupted" } };
    private static JsonObject Payload(JsonNode? response) => JsonNode.Parse(response!["result"]!["content"]![0]!["text"]!.ToString())!.AsObject();

    [Fact]
    public void Group_wait_has_one_deadline_and_real_sse_progress()
    {
        using var daemon = new Daemon();
        var box = iso.Box();
        var first = box.Post("claude", "codex", "fixture", "parity-a");
        var second = box.Post("claude", "antigravity", "fixture", "parity-b");
        // Warm the daemon's wait path first: a cold first call (JIT, app availability probe) cost seconds on a busy
        // CI runner and failed a fixed 1.8 s bound that had nothing to do with the deadline.
        var warm = box.Post("claude", "codex", "fixture", "parity-warm");
        daemon.Rpc(WaitCall([warm.Id], requestId: 88), accept: "text/event-stream");
        // One shared deadline: the group ends near T; a deadline per id would take at least 2 x T.
        const int timeout = 4;
        var clock = Stopwatch.StartNew();
        var events = (JsonArray)daemon.Rpc(WaitCall([first.Id, second.Id], timeout: timeout), accept: "text/event-stream")!;
        Assert.True(clock.Elapsed.TotalSeconds >= timeout - 0.5 && clock.Elapsed.TotalSeconds < 2 * timeout - 1, clock.Elapsed.ToString());
        var progress = events.Where(e => e?["method"]?.ToString() == "notifications/progress").ToList();
        Assert.NotEmpty(progress);
        Assert.Equal("parity-progress", progress[0]!["params"]!["progressToken"]?.ToString());
        var result = Payload(events[^1]);
        Assert.Equal("timeout", result["status"]?.ToString());
        Assert.Equal(2, result["total"]!.GetValue<int>());
        Assert.Equal(["timeout", "timeout"], (result["replies"] as JsonArray)!.Select(r => r!["status"]!.ToString()));
    }

    [Fact]
    public void Group_cancellation_does_not_consume_the_held_first_reply()
    {
        using var daemon = new Daemon();
        var box = iso.Box();
        var first = box.Post("claude", "codex", "fixture", "parity-a");
        var second = box.Post("claude", "antigravity", "fixture", "parity-b");
        var answer = box.Post("codex", "claude", "fixture answer", "parity-a", replyTo: first.Id);
        var waiting = Task.Run(() => daemon.Rpc(WaitCall([first.Id, second.Id], timeout: 10)));
        Wait.Until(() => (box.State("waited") ?? []).Select(p => p.Key).Order().SequenceEqual(new[] { first.Id, second.Id }.Order()), 5, "both waits reserved");
        Thread.Sleep(200);
        Assert.False(box.IsRead(answer));
        daemon.Rpc(Cancelled(89));
        Assert.True(waiting.Wait(5000, TestContext.Current.CancellationToken));
        Assert.NotNull(waiting.Result!["error"]);
        Assert.False(box.IsRead(answer));
        Assert.True(box.State("waited") is null or { Count: 0 });
    }

    [Fact]
    public void Second_wait_cannot_release_the_first_sessions_reservation()
    {
        using var daemon = new Daemon();
        var box = iso.Box();
        var ask = box.Post("claude", "codex", "fixture", "parity-exclusive");
        var first = Task.Run(() => daemon.Rpc(WaitCall([ask.Id], 100, 10)));
        Wait.Until(() => box.State("waited")?.ContainsKey(ask.Id) == true, 5, "wait reserved");
        var rejected = Payload(daemon.Rpc(WaitCall([ask.Id], 101, 1)));
        Assert.Equal("error", rejected["status"]?.ToString());
        Assert.Contains("reserved", rejected["error"]!.ToString());
        Assert.True(box.State("waited")?.ContainsKey(ask.Id) == true && !first.IsCompleted);
        daemon.Rpc(Cancelled(100));
        Assert.True(first.Wait(5000, TestContext.Current.CancellationToken));
        Assert.True(box.State("waited") is null or { Count: 0 });
    }

    [Fact]
    public void Restart_returns_held_results_and_preserves_unanswered_reservation()
    {
        using var daemon = new Daemon();
        var box = iso.Box();
        var first = box.Post("claude", "codex", "fixture", "parity-a");
        var second = box.Post("claude", "antigravity", "fixture", "parity-b");
        var answer = box.Post("codex", "claude", "fixture answer", "parity-a", replyTo: first.Id);
        var waiting = Task.Run(() => daemon.Rpc(WaitCall([first.Id, second.Id], timeout: 10)));
        Wait.Until(() => box.State("waited")?.Count == 2, 5, "both waits reserved");
        File.WriteAllText(Path.Join(iso.Relay, "daemon-restart.request"), "force fixture");
        Assert.True(waiting.Wait(6000, TestContext.Current.CancellationToken));
        var group = Payload(waiting.Result);
        Assert.Equal("partial", group["status"]?.ToString());
        Assert.Equal(["success", "restarting"], (group["replies"] as JsonArray)!.Select(r => r!["status"]!.ToString()));
        Assert.True(box.IsRead(answer) && box.State("waited")?.ContainsKey(second.Id) == true);
        Assert.True(daemon.Process.WaitForExit(15_000));
        Assert.Equal(0, daemon.Process.ExitCode);
    }

    [Fact]
    public void A_marker_whose_process_number_was_given_to_another_program_does_not_stop_an_update()
    {
        // 23/12/2026: after a restart of the PC, the closed sidecar's number was RuntimeBroker's, and 1.23.2 was refused.
        Directory.CreateDirectory(iso.Relay);
        string marker = Path.Join(iso.Relay, "sidecar-restart.pid");
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        void Mark(int pid, DateTime at) { File.WriteAllText(marker, pid.ToString(System.Globalization.CultureInfo.InvariantCulture)); File.SetLastWriteTimeUtc(marker, at); }
        Mark(self.Id, self.StartTime.ToUniversalTime().AddMinutes(-1));
        Assert.Null(RestartOwner.Find(iso.Relay, "sidecar", Native.Exe));
        // A process of Windows, which cannot be read: only a marker older than the PC's last start proves its owner gone.
        Mark(4, InstallNative.Started.AddHours(-1));
        Assert.Null(RestartOwner.Find(iso.Relay, "sidecar", Native.Exe));
        Mark(4, DateTime.UtcNow);
        Assert.Throws<InvalidOperationException>(() => RestartOwner.Find(iso.Relay, "sidecar", Native.Exe));
    }

    [Fact]
    public void A_relay_started_before_the_PC_slept_is_still_asked_to_restart()
    {
        // 01/01/2027: started 31/12 at 21:29, the PC slept 11 h, and two updates left it on its old version without a word.
        // Every process is younger than Windows' start, whatever the PC slept since.
        var oldest = DateTime.MaxValue;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
            using (process)
                try { if (process.StartTime.ToUniversalTime() is var birth && birth < oldest) oldest = birth; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* A process of Windows, or one that has just ended. */ }
        Assert.True(InstallNative.Started <= oldest.AddSeconds(5), $"Windows started {InstallNative.Started:o}, a process {oldest:o}");
    }

    [Fact]
    public void A_relay_several_updates_behind_is_asked_to_restart_and_does_not_stop_the_update()
    {
        // 01/01/2027: 1.25.6 at work, 1.25.8 installed: 1.25.9 was refused.
        Directory.CreateDirectory(iso.Relay);
        string Engine(params string[] folder) => Path.Join([iso.Root, .. folder, "NexusRelay.exe"]);
        string running = Engine("versions", "a");
        Directory.CreateDirectory(Path.GetDirectoryName(running)!);
        File.Copy(Path.Join(Environment.SystemDirectory, "ping.exe"), running);
        using var old = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(running, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            string marker = Path.Join(iso.Relay, "sidecar-restart.pid");
            File.WriteAllText(marker, old.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            // Written here at once, not by a process that had to start first: the files' clock runs up to 15 ms late on the processes'.
            File.SetLastWriteTimeUtc(marker, old.StartTime.ToUniversalTime().AddSeconds(1));
            Assert.Equal(old.Id, RestartOwner.Find(iso.Relay, "sidecar", Engine("versions", "b"))?.Pid);
            foreach (string other in new[] { Engine("elsewhere", "versions", "b"), Engine("versions"), Engine("versions", "b", "c"), Path.Join(iso.Root, "versions", "b", "Other.exe") })
                Assert.Throws<InvalidOperationException>(() => RestartOwner.Find(iso.Relay, "sidecar", other));
        }
        finally { old.Kill(); old.WaitForExit(); }
    }

    [Fact]
    public void A_second_daemon_refused_by_the_port_leaves_the_marker_of_the_one_at_work()
    {
        using var daemon = new Daemon();
        var start = Native.Start(Native.Exe, ["--http", daemon.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--protocol-fixture"],
            env: new Dictionary<string, string?> { ["NEXUS_RELAY_HOST"] = "claude", ["NEXUS_MCP_TOKEN"] = Daemon.Token });
        using var second = System.Diagnostics.Process.Start(start)!;
        second.StandardInput.Close();
        Assert.True(second.WaitForExit(15_000));
        Assert.NotEqual(0, second.ExitCode);
        Assert.Equal(daemon.Process.Id, RestartOwner.Find(iso.Relay, "daemon", Native.Exe, daemon.Port)?.Pid);
    }

    [Fact]
    public void Targeted_installer_restart_preserves_another_instance_on_another_port()
    {
        // The installer asks only the process named by the ownership marker, running the installed engine and owning
        // the port, to restart: never another instance (here the first daemon, on another port).
        using var first = new Daemon();
        using var second = new Daemon();
        string request = Path.Join(iso.Relay, "daemon-restart.request");
        var wrong = Assert.Throws<InvalidOperationException>(() => RestartOwner.Find(iso.Relay, "daemon", Native.Exe, first.Port));
        Assert.Contains("port", wrong.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => RestartOwner.Find(iso.Relay, "daemon", Path.Join(iso.Root, "other", "NexusRelay.exe"), second.Port));
        Assert.False(first.Process.HasExited || second.Process.HasExited);
        Assert.False(File.Exists(request));
        Assert.Equal(second.Process.Id, InstallNative.TcpListener(second.Port));
        var owner = RestartOwner.Find(iso.Relay, "daemon", Native.Exe, second.Port)!;
        Assert.Equal(second.Process.Id, owner.Pid);
        Assert.True(RestartOwner.Request(request, owner, "force", "sha256:fixture "));
        Assert.StartsWith($"force pid:{second.Process.Id} sha256:fixture ", File.ReadAllText(request), StringComparison.Ordinal);
        Assert.True(second.Process.WaitForExit(10_000));
        Assert.Equal(0, second.Process.ExitCode);
        Thread.Sleep(2100);  // the other watcher gets a full polling cycle and must remain alive
        Assert.False(first.Process.HasExited);
    }
}
