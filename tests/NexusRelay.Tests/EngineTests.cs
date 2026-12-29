using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>Former --selftest and --runtime-selftest of the engine, in process with an isolated mailbox.</summary>
public sealed class EngineTests : IDisposable
{
    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();

    private static JsonObject Tool(string name, JsonObject args, string agent) => McpServer.CallToolPayload(name, args, agent);

    [Fact]
    public void Room_cycle_send_inbox_progress_read_reply_track_search_summary_close()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var sent = Tool("send", new() { ["to"] = "codex", ["text"] = "Vérifie l'architecture C# de NexusRelay avec accents éèà", ["topic"] = "nexusrelay" }, "claude");
        Assert.Equal("success", sent["status"]?.ToString());
        string id = sent["id"]!.ToString();
        Assert.Equal("error", Tool("send", new() { ["to"] = "claude", ["text"] = "Tentative non-hote", ["topic"] = "nexusrelay" }, "codex")["status"]?.ToString());
        iso.Set("NEXUS_RELAY_HOST", "all");
        Assert.Equal("success", Tool("send", new() { ["to"] = "claude", ["text"] = "Message de pair", ["topic"] = "peer-test" }, "codex")["status"]?.ToString());
        iso.Set("NEXUS_RELAY_HOST", null);
        var unread = Tool("inbox", new(), "codex")["unread"] as JsonArray;
        Assert.Single(unread!);
        Assert.Contains("⟦relay:", unread![0]!["text"]!.ToString());
        Assert.Equal("en cours", Tool("progress", new() { ["id"] = id, ["note"] = "Analyse du code en cours" }, "codex")["state"]?.ToString());
        Assert.Contains("en cours", Tool("track", new() { ["id"] = id }, "claude")["state"]!.ToString());
        Assert.Equal(id, Tool("read", new() { ["id"] = id }, "codex")["message"]?["id"]?.ToString());
        var reply = Tool("reply", new() { ["id"] = id, ["text"] = "Tout est conforme dans RelayBox.cs:42 (gravité basse).", ["vote"] = "agree", ["state"] = "done" }, "codex");
        Assert.Equal("success", reply["status"]?.ToString());
        Assert.False(string.IsNullOrEmpty(reply["id"]?.ToString()));
        Assert.Equal("répondu", Tool("track", new() { ["id"] = id }, "claude")["state"]?.ToString());
        Assert.True(Tool("search", new() { ["query"] = "architecture eea", ["topic"] = "nexusrelay" }, "claude")["total"]!.GetValue<int>() >= 1);
        var summary = Tool("summary", new() { ["topic"] = "nexusrelay" }, "claude");
        Assert.Equal(1, summary["answered_total"]!.GetValue<int>());
        Assert.Equal(0, summary["open_total"]!.GetValue<int>());
        Assert.True(Tool("close", new() { ["topic"] = "nexusrelay" }, "claude")["closed"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Join(new RelayBox().Root, "salon", "nexusrelay.md")));
    }

    /// <summary>Two spellings of one project written to in the same second: the last one wins, whatever the order of the
    /// folders.</summary>
    [Theory]
    [InlineData("nexus-test", "nexustest")]
    [InlineData("nexustest", "nexus-test")]
    public void Twin_topics_of_the_same_second_keep_their_order(string first, string last)
    {
        var box = new RelayBox();
        var messages = Directory.CreateDirectory(Path.Join(box.Root, "messages")).FullName;
        foreach (var (stamp, topic) in new[] { ("001", first), ("999", last) })
        {
            Directory.CreateDirectory(Path.Join(box.Root, "topics", topic));
            File.WriteAllText(Path.Join(messages, $"20261228T143000{stamp}-abcdef.claude.codex.{topic}.json"), "{}");
        }
        Assert.Equal(last, box.ProjectTopic(first));
        Assert.Equal(last, box.ProjectTopic(last));
        Assert.Null(box.TopicLastAt("autre"));
    }

    [Theory]
    [InlineData("nexuswindows", "nexuswindows")]
    [InlineData("nexuswindows-relecture", "nexuswindows")]
    [InlineData("nexus-windows-relecture", "nexuswindows")]
    [InlineData("nexus-windows", "nexuswindows")]
    [InlineData("nexusbrowser", "nexusbrowser")]
    [InlineData("nexus-relecture", "nexus")]
    public void A_short_topic_takes_in_only_what_follows_it_after_a_hyphen(string asked, string expected)
    {
        var box = new RelayBox();
        foreach (string topic in new[] { "nexus", "nexuswindows" }) Directory.CreateDirectory(Path.Join(box.Root, "topics", topic));
        Assert.Equal(expected, box.ProjectTopic(asked));
    }

    /// <summary>In English, no value stored in French comes out of a tool or of its errors; the stored form stays.</summary>
    [Fact]
    public void English_shows_no_stored_French_value()
    {
        iso.Set("NEXUS_RELAY_LANG", "en");
        string[] french = ["terminé", "refusé", "échoué", "accord", "en cours", "répondu", "annulé", "relecture", "incomplète", "introuvable", "réveil", "sonnette", "modification"];
        JsonObject English(string name, JsonObject args, string agent)
        {
            var result = Tool(name, args, agent);
            string text = RelayText(result);
            Assert.All(french, word => Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase));
            return result;
        }
        string Send(string text, bool review = false) => English("send", new() { ["to"] = "codex", ["text"] = text, ["topic"] = "english", ["review"] = review }, "claude")["id"]!.ToString();
        JsonObject Answer(string id, string state, string vote = "agree", string text = "Answer") => English("reply", new() { ["id"] = id, ["text"] = text, ["state"] = state, ["vote"] = vote }, "codex");

        var box = new RelayBox();
        foreach (var (state, stored) in new[] { ("done", "terminé"), ("refused", "refusé"), ("failed", "échoué") })
        {
            string id = Send($"Request {state}");
            Assert.Equal("in progress", English("progress", new() { ["id"] = id, ["note"] = "Reading" }, "codex")["state"]?.ToString());
            Assert.StartsWith("in progress (", English("track", new() { ["id"] = id }, "claude")["state"]!.ToString());
            string reply = Answer(id, state, state == "done" ? "agree" : "disagree")["id"]!.ToString();
            Assert.Equal(stored, box.Get(reply)!.ExtraObj["state"]?.ToString());

            var track = English("track", new() { ["id"] = id }, "claude");
            Assert.Equal(state == "done" ? "answered" : $"answered: {state}", track["state"]?.ToString());
            Assert.Equal(["in progress", "answered"], track["events"]!.AsArray().Select(e => e!["kind"]!.ToString()));
            var listed = English("inbox", new(), "claude")["unread"]!.AsArray().Single(m => m!["id"]?.ToString() == reply)!;
            Assert.Equal(state, listed["state"]?.ToString());
            var read = English("read", new() { ["id"] = reply }, "claude")["message"]!;
            Assert.Equal((state, state == "done" ? "agree" : "disagree"), (read["state"]!.ToString(), read["vote"]!.ToString()));

            Assert.Equal($"request already closed by your reply: {state}", English("progress", new() { ["id"] = id, ["note"] = "Again" }, "codex")["error"]?.ToString());
            Assert.Equal($"already answered ({state}): too late", English("cancel", new() { ["id"] = id }, "claude")["error"]?.ToString());
            Assert.Equal($"outcome already set by your first reply: {state}", Answer(id, state == "failed" ? "refused" : "failed")["error"]?.ToString());
        }

        string review = Send("Review this change", review: true);
        Assert.StartsWith("review sent back", Answer(review, "done")["error"]?.ToString());
        Assert.Equal("incomplete", Answer(review, "done")["quality"]?.ToString());
        Assert.Equal(["review sent back", "answered"], English("track", new() { ["id"] = review }, "claude")["events"]!.AsArray().Select(e => e!["kind"]!.ToString()));

        string withdrawn = Send("Withdrawn");
        English("cancel", new() { ["id"] = withdrawn }, "claude");
        Assert.Equal("cancelled", English("track", new() { ["id"] = withdrawn }, "claude")["events"]![0]!["kind"]?.ToString());

        // Kept in rooms older than the native engine.
        box.Event(withdrawn, "nouvelle sonnette", new() { ["attempt"] = 2 });
        Assert.Equal("new ring", English("track", new() { ["id"] = withdrawn }, "claude")["events"]!.AsArray().Last()!["kind"]?.ToString());

        const string Automatic = "edit in progress (automatic reservation)";
        var lease = Reservations.Reserve(box, "claude", [Path.Join(iso.Root, "edited.txt")], Reservations.AutoReason, exclusive: false, automatic: true, tool: "edit");
        Assert.Equal(Automatic, English("reservations", new(), "claude")["active"]!.AsArray().Single()!["reason"]?.ToString());
        Assert.Contains($" {Automatic} ", English("reservations", new(), "codex")["active"]!.AsArray().Single()!["reason"]!.ToString());
        Assert.Equal(Automatic, English("status", new(), "claude")["reservations"]!.AsArray().Single()!["reason"]?.ToString());
        Assert.True(Reservations.IsAutomatic(Reservations.Active(box).Single(r => r["id"]?.ToString() == lease["id"]!.ToString())));

        var summary = English("summary", new() { ["topic"] = "english" }, "claude");
        Assert.Equal(["done", "refused", "failed", "done"], summary["answered"]!.AsArray().Where(a => a!["to"]?.ToString() == "codex").Select(a => a!["outcome"]!.ToString()));
    }

    /// <summary>What the workers are doing (`en_cours` of status) is said in the user's language.</summary>
    [Theory]
    [InlineData("en", "tidy-up and turn diagnosis", "waking codex")]
    [InlineData("fr", "rangement et diagnostic des tours", "réveil de codex")]
    public void Worker_activities_follow_the_language(string lang, string tidying, string waking)
    {
        iso.Set("NEXUS_RELAY_LANG", lang);
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = new RelayBox();
        box.Post("claude", "codex", "Question", "activities");
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var tidied = new ManualResetEventSlim();
        using var woken = new ManualResetEventSlim();
        void Look(ManualResetEventSlim done)
        {
            foreach (var activity in RelayActivity.Snapshot()) seen.Enqueue(activity!["quoi"]!.ToString());
            done.Set();
        }
        using (var runtime = new RelayRuntime(box, waker: (_, _, _) => { Look(woken); return AppTransport.Result("deferred", "isolated test adapter"); }, tidy: () => Look(tidied)))
        {
            runtime.Start();
            Assert.True(tidied.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
            Assert.True(woken.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        }
        Assert.Contains(tidying, seen);
        Assert.Contains(waking, seen);
    }

    /// <summary>Every text of a result, accents unescaped.</summary>
    private static string RelayText(JsonNode? node) => node switch
    {
        JsonObject o => string.Join("\n", o.Select(kv => RelayText(kv.Value))),
        JsonArray a => string.Join("\n", a.Select(RelayText)),
        _ => node?.ToString() ?? "",
    };

    [Fact]
    public async Task Concurrent_claims_have_exactly_one_winner()
    {
        var box = new RelayBox();
        var message = box.Post("claude", "antigravity", "Test concurrence", "concurrence");
        using var barrier = new Barrier(8);
        int winners = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => { barrier.SignalAndWait(); if (box.Claim(message.Id, 1, $"worker-{i}")) Interlocked.Increment(ref winners); })));
        Assert.Equal(1, winners);
        Assert.Equal("claimed", box.ClaimOf(message.Id, 1)?["phase"]?.ToString());
    }

    /// <summary>A claim cut while it was written stayed there empty, without an owner, and nothing took it back.</summary>
    [Fact]
    public void A_claim_that_cannot_be_written_whole_leaves_none()
    {
        var box = new RelayBox();
        var message = box.Post("claude", "codex", "Demande", "claim-cut");
        Assert.ThrowsAny<ArgumentException>(() => box.Claim(message.Id, 1, "native-codex", extra: new() { ["unwritable"] = double.NaN }));
        Assert.Null(box.ClaimOf(message.Id, 1));
        Assert.True(box.Claim(message.Id, 1, "native-codex"));
    }

    [Fact]
    public void Cancel_only_an_unread_request()
    {
        string first = Tool("send", new() { ["to"] = "codex", ["text"] = "Demande à annuler avant lecture", ["topic"] = "annulation" }, "claude")["id"]!.ToString();
        var cancelled = Tool("cancel", new() { ["id"] = first }, "claude");
        Assert.Equal("success", cancelled["status"]?.ToString());
        Assert.Equal("annulé", cancelled["state"]?.ToString());
        Assert.Equal("error", Tool("reply", new() { ["id"] = first, ["text"] = "Réponse tardive" }, "codex")["status"]?.ToString());
        string second = Tool("send", new() { ["to"] = "codex", ["text"] = "Demande lue avant annulation", ["topic"] = "annulation" }, "claude")["id"]!.ToString();
        Tool("read", new() { ["id"] = second }, "codex");
        Assert.Equal("error", Tool("cancel", new() { ["id"] = second }, "claude")["status"]?.ToString());
    }

    [Fact]
    public void Crash_recovery_dead_pids_host_takeover_and_vaults()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");  // host-only force release, with a single host
        var box = new RelayBox();
        const int dead = 99_999_999;
        Assert.False(RelayBox.PidAlive(dead));
        Assert.True(RelayBox.PidAlive(Environment.ProcessId));
        var message = box.Post("claude", "antigravity", "Test crash recovery", "recovery");
        Assert.True(box.Claim(message.Id, 1, "crashed-sidecar", pidOverride: dead));
        Assert.False(box.Claim(message.Id, 1, "live-sidecar"));
        Assert.True(box.RecoverDeadClaim(message.Id, 1));
        Assert.True(box.Claim(message.Id, 1, "live-sidecar"));
        box.SetClaim(message.Id, 1, "live-sidecar", "submitting", new JsonObject { ["pid"] = dead });
        Assert.Equal("uncertain", RelayBox.ClaimLabel(box.ClaimOf(message.Id, 1)!));

        string target = Path.Join(iso.Root, "shared.cs");
        Reservations.Reserve(box, "codex", [target], "édition avant crash", ttlMin: 60, ownerPid: dead);
        var reclaimed = Reservations.Reserve(box, "claude", [target], "reprise après crash", ttlMin: 60);
        Assert.Equal("claude", reclaimed["agent"]?.ToString());
        Reservations.Release(box, "claude", reclaimed["id"]!.ToString());
        string left = Reservations.Reserve(box, "codex", [target], "travail laissé", ttlMin: 60)["id"]!.ToString();
        Assert.Throws<RelayError>(() => Reservations.Release(box, "antigravity", left, force: true));
        Assert.Throws<RelayError>(() => Reservations.Release(box, "claude", force: true));
        Assert.Equal([left], Reservations.Release(box, "claude", left, force: true));
        Assert.DoesNotContain(Reservations.Active(box), r => r["id"]?.ToString() == left);

        string vault = Path.Join(iso.Root, "vault");
        Directory.CreateDirectory(vault);
        string secret = Path.Join(vault, "secret.txt");
        File.WriteAllText(secret, "top-secret");
        iso.Set("NEXUS_RELAY_VAULTS", vault);
        Assert.Throws<RelayError>(() => box.Post("claude", "codex", "Test coffre", "recovery", files: [secret]));
    }

    [Fact]
    public async Task Http_server_in_process_discover_list_call_reserve_release()
    {
        const string token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"; // gitleaks:allow (fake test token)
        iso.Set("NEXUS_MCP_TOKEN", token);
        int port = Native.FreePort();
        using var cts = new CancellationTokenSource();
        var server = McpServer.RunHttpAsync(port, new RelayRuntime(waker: (_, _, _) => AppTransport.Result("deferred", "isolated test adapter"), tidy: () => { }), cts.Token);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            HttpResponseMessage? health = null;
            for (int i = 0; i < 60 && health?.IsSuccessStatusCode != true; i++)
            {
                try { health = await http.GetAsync("/health", TestContext.Current.CancellationToken); } catch (HttpRequestException) { await Task.Delay(50, TestContext.Current.CancellationToken); }
            }
            Assert.True(health?.IsSuccessStatusCode);
            using var ping = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json");
            var unauthorized = await http.PostAsync("/mcp?agent=claude", ping, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);
            async Task<JsonObject> Rpc(string method, JsonObject? parameters = null)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters ?? new JsonObject() };
                using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
                var response = await http.PostAsync("/mcp?agent=claude", content);
                Assert.True(response.IsSuccessStatusCode);
                return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["result"]!.AsObject();
            }
            var discover = await Rpc("server/discover");
            Assert.Equal("2026-07-28", discover["supportedVersions"]?[0]?.ToString());
            Assert.Equal("complete", discover["resultType"]?.ToString());
            Assert.Equal(McpServer.BuildToolsList().Count, ((await Rpc("tools/list"))["tools"] as JsonArray)!.Count);
            Assert.Equal("claude", (await Rpc("tools/call", new() { ["name"] = "status", ["arguments"] = new JsonObject() }))["structuredContent"]?["me"]?.ToString());
            var reserved = JsonNode.Parse((await Rpc("tools/call", new() { ["name"] = "reserve", ["arguments"] = new JsonObject { ["paths"] = new JsonArray(Path.Join(iso.Root, "http_reserved.py")), ["reason"] = "test HTTP reserve" } }))["content"]![0]!["text"]!.ToString())!;
            Assert.Equal("success", reserved["status"]?.ToString());
            Assert.Single(((await Rpc("tools/call", new() { ["name"] = "reservations", ["arguments"] = new JsonObject() }))["structuredContent"]?["active"] as JsonArray)!);
            var released = JsonNode.Parse((await Rpc("tools/call", new() { ["name"] = "release", ["arguments"] = new JsonObject { ["id"] = reserved["id"]!.ToString() } }))["content"]![0]!["text"]!.ToString())!;
            Assert.Single((released["released"] as JsonArray)!);
        }
        finally
        {
            cts.Cancel();
            try { await server; } catch (OperationCanceledException) { /* Expected: the test cancelled the server. */ }
        }
    }

    [Fact]
    public void Claude_relay_session_is_woken_through_its_local_inbox_pipe()
    {
        iso.Set("NEXUS_RELAY_HOST", "all");
        string sessions = Path.Join(iso.Root, "claude-sessions"), project = Path.Join(iso.Root, "claude-projet");
        Directory.CreateDirectory(sessions); Directory.CreateDirectory(project);
        iso.Set("NEXUS_RELAY_CLAUDE_SESSIONS", sessions); iso.Set("NEXUS_RELAY_CLAUDE_PROJECT", project);
        var box = new RelayBox();
        var request = box.Post("codex", "claude", "Relis ce diff", "claude-wake");
        Assert.True(RelayRuntime.NeedsWake(request), "Under host all, a peer request to Claude wakes its relay session");
        Assert.False(RelayRuntime.NeedsWake(box.Post("codex", "claude", "Réponse", "claude-wake", replyTo: request.Id)), "A reply belongs to the asking Claude conversation (Stop hook)");
        Assert.Equal("deferred", ClaudeInbox.Wake([request])["status"]?.ToString());
        Assert.Equal("absent", ClaudeInbox.Diagnose()["state"]?.ToString());
        // The session's entry left behind by a process that ended (the app closed or stopped it).
        File.WriteAllText(Path.Join(sessions, "999998.json"), new JsonObject { ["pid"] = 999998, ["cwd"] = project, ["messagingSocketPath"] = @"\\.\pipe\cc-msg-" + new string('c', 32), ["updatedAt"] = 1797167837988 }.ToJsonString());
        var ended = ClaudeInbox.Diagnose();
        Assert.Equal("process ended", ended["state"]?.ToString());
        Assert.False(AppTransport.Truth(ended["open"]));
        Assert.Contains("send it a message", ended["hint"]?.ToString(), StringComparison.Ordinal);
        File.Delete(Path.Join(sessions, "999998.json"));

        string pipe = "cc-msg-" + Guid.NewGuid().ToString("N"), token = Guid.NewGuid().ToString("N");
        int pid = Environment.ProcessId;
        File.WriteAllText(Path.Join(sessions, $"{pid}.json"), new JsonObject { ["pid"] = pid, ["cwd"] = project, ["procStart"] = Native.ProcStart(), ["messagingSocketPath"] = @"\\.\pipe\" + pipe, ["hostSessionId"] = "local_test", ["updatedAt"] = 1 }.ToJsonString());
        File.WriteAllText(Path.Join(sessions, $"{pid}.{new string('a', 64)}.key"), new JsonObject { ["peerToken"] = token, ["procStartFt"] = Native.ProcStart() }.ToJsonString());
        File.WriteAllText(Path.Join(sessions, "999999.json"), new JsonObject { ["pid"] = 999999, ["cwd"] = Path.Join(iso.Root, "elsewhere"), ["messagingSocketPath"] = @"\\.\pipe\cc-msg-" + new string('b', 32) }.ToJsonString());
        Assert.Equal("local_test", ClaudeInbox.Find()?.HostSessionId);
        var open = ClaudeInbox.Diagnose();
        Assert.Equal("open", open["state"]?.ToString());
        Assert.False(AppTransport.Truth(open["remote_control"]));   // no bridgeSessionId
        Assert.Null(open["hint"]);   // an open session needs nothing, Remote Control or not (22/12/2026)
        File.WriteAllText(Path.Join(sessions, $"{pid}.json"), new JsonObject { ["pid"] = pid, ["cwd"] = project, ["procStart"] = Native.ProcStart(), ["messagingSocketPath"] = @"\\.\pipe\" + pipe, ["hostSessionId"] = "local_test", ["updatedAt"] = 1, ["bridgeSessionId"] = "session_test" }.ToJsonString());
        Assert.True(AppTransport.Truth(ClaudeInbox.Diagnose()["remote_control"]));
        Assert.Null(ClaudeInbox.Diagnose()["hint"]);

        using var server = new System.IO.Pipes.NamedPipeServerStream(pipe, System.IO.Pipes.PipeDirection.In);
        var lines = Task.Run(() => { server.WaitForConnection(); using var reader = new StreamReader(server, Encoding.UTF8); return new[] { reader.ReadLine(), reader.ReadLine() }; });
        var woken = ClaudeInbox.Wake([request]);
        Assert.Equal("started", woken["status"]?.ToString());
        Assert.Equal("claude-inbox", woken["via"]?.ToString());
        Assert.True(lines.Wait(5000, TestContext.Current.CancellationToken));
        Assert.Equal(token, JsonNode.Parse(lines.Result[0]!)!["token"]?.ToString());
        var frame = JsonNode.Parse(lines.Result[1]!)!;
        Assert.Equal("user", frame["type"]?.ToString());
        Assert.Matches("^<cross-session-message from-name=\"NexusRelay\">\n[\\s\\S]*" + request.Id + "[\\s\\S]*\n</cross-session-message>$", frame["message"]!["content"]!.ToString());
    }

    private static RelayMessage Aged(RelayBox box, RelayMessage message, double hours)
    {
        string path = Directory.EnumerateFiles(Path.Join(box.Root, "messages"), message.Id + ".*.json").Single();
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["created"] = Reservations.Iso(Reservations.Now() - hours * 3600);
        File.WriteAllText(path, json.ToJsonString());
        return box.Get(message.Id)!;
    }

    [Fact]
    public void A_stale_request_expires_instead_of_being_delivered_late()
    {
        // 14/11: a request due on 11/11 was handed by Antigravity's sidecar three days later, in a new conversation.
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = new RelayBox();
        var overdue = box.Post("claude", "antigravity", "Question périmée", "expiry-test", extra: new() { ["due"] = Reservations.Iso(Reservations.Now() - 60) });
        var old = Aged(box, box.Post("claude", "antigravity", "Question de trois jours", "expiry-old"), 72);
        var current = box.Post("claude", "antigravity", "Question actuelle", "expiry-current", extra: new() { ["due"] = Reservations.Iso(Reservations.Now() + 600) });
        Assert.NotNull(RelayExpiry.Reason(overdue, Reservations.Now()));
        Assert.NotNull(RelayExpiry.Reason(old, Reservations.Now()));
        Assert.Null(RelayExpiry.Reason(current, Reservations.Now()));
        Assert.Null(RelayExpiry.Reason(box.Post("claude", "antigravity", "Pour info", "expiry-info", info: true), Reservations.Now() + 86400));

        // The sidecar never hands a stale request over: the agentapi command does not even exist.
        var sidecar = new NativeSidecar(box, new NativeAgentApi([Path.Join(iso.Root, "missing-agentapi.exe")]));
        var results = sidecar.Step();
        foreach (var stale in new[] { overdue, old })
        {
            Assert.False(box.HasEvent(stale.Id, "livré") || box.HasEvent(stale.Id, "livraison ratée"), "A stale request must never reach Antigravity");
            Assert.True(box.HasEvent(stale.Id, RelayExpiry.Kind) && box.IsRead(stale));
            Assert.Equal(true, box.RingState(stale.Id)?["expired"]?.GetValue<bool>());
        }
        Assert.Single(results); Assert.True(box.HasEvent(current.Id, "livraison ratée"), "A current request is still delivered");
        iso.Set("NEXUS_RELAY_ABSENT_AGENTS", "antigravity");
        Assert.Empty(new NativeSidecar(box, new NativeAgentApi([Path.Join(iso.Root, "missing-agentapi.exe")])).Step());   // not installed: nothing handed to it
        iso.Set("NEXUS_RELAY_ABSENT_AGENTS", "none");
        Assert.DoesNotContain(new NativeSidecar(box, new NativeAgentApi([Path.Join(iso.Root, "missing-agentapi.exe")])).Step(), r => r["status"]?.ToString() == "delivered");

        // The sender sees it: track, status, wait_reply, and the recipient is told not to act on it.
        Assert.StartsWith("expirée le ", Tool("track", new() { ["id"] = overdue.Id }, "claude")["state"]!.ToString());
        Assert.Contains((Tool("status", new(), "claude")["incidents"] as JsonArray)!, i => i!["id"]!.ToString() == old.Id);
        Assert.Equal("expired", Tool("wait_reply", new() { ["id"] = overdue.Id, ["timeout_s"] = 5 }, "claude")["status"]?.ToString());
        Assert.NotNull(Tool("read", new() { ["id"] = old.Id }, "antigravity")["message"]?["expired"]);
        Assert.Equal("error", Tool("reply", new() { ["id"] = old.Id, ["text"] = "Réponse tardive" }, "antigravity")["status"]?.ToString());

        // The relay's own wakes stop too, and the sweep expires what nobody looks at any more.
        int calls = 0;
        using var runtime = new RelayRuntime(box, (_, _, _) => { calls++; return AppTransport.Result("started"); }, () => { });
        var codexOld = Aged(box, box.Post("claude", "codex", "Vieille demande à Codex", "expiry-codex"), 13);
        Assert.True(runtime.Ring(codexOld));
        Thread.Sleep(2100);
        Assert.Null(runtime.Step("codex"));
        Assert.Equal(0, calls);
        Assert.True(box.HasEvent(codexOld.Id, RelayExpiry.Kind));
        var forgotten = Aged(box, box.Post("codex", "claude", "Demande oubliée", "expiry-sweep"), 13);
        Assert.Equal(1, RelayExpiry.Sweep(box));
        Assert.True(box.HasEvent(forgotten.Id, RelayExpiry.Kind));
        Assert.Equal(0, RelayExpiry.Sweep(box));
    }

    /// <summary>Between its deadline and the periodic clean-up, a request was still offered, and once read could not expire.</summary>
    [Fact]
    public void A_request_past_its_deadline_is_never_taken_even_before_the_clean_up()
    {
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = new RelayBox();
        JsonObject Past() => new() { ["due"] = Reservations.Iso(Reservations.Now() - 1) };
        var listed = box.Post("claude", "codex", "Trop tard", "expiry-inbox", extra: Past());
        Assert.Empty((Tool("inbox", new(), "codex")["unread"] as JsonArray)!);
        Assert.True(box.HasEvent(listed.Id, RelayExpiry.Kind) && box.IsRead(listed));
        var read = box.Post("claude", "codex", "Trop tard aussi", "expiry-read", extra: Past());
        Assert.NotNull(Tool("read", new() { ["id"] = read.Id }, "codex")["message"]?["expired"]);
        Assert.StartsWith("expirée le ", Tool("track", new() { ["id"] = read.Id }, "claude")["state"]!.ToString());
        // Neither is an open request of its topic any more.
        Assert.Equal(0, Tool("summary", new() { ["topic"] = "expiry-read" }, "claude")["open_total"]!.GetValue<int>());
        // Taken by progress without being read first: refused with its reason.
        var begun = box.Post("claude", "codex", "Trop tard encore", "expiry-progress", extra: Past());
        Assert.StartsWith("demande expirée le ", Tool("progress", new() { ["id"] = begun.Id, ["note"] = "Je commence" }, "codex")["error"]?.ToString());
        Assert.True(box.HasEvent(begun.Id, RelayExpiry.Kind));
        // A delivery proved not to have arrived does not keep it alive.
        var lost = box.Post("claude", "codex", "Jamais arrivée", "expiry-lost", extra: Past());
        box.Claim(lost.Id, 1, "native-codex"); box.SetClaim(lost.Id, 1, "native-codex", "not_delivered", new());
        Assert.Equal(1, RelayExpiry.Sweep(box));
        // Perhaps delivered already: read, with a word on its deadline.
        var unsure = box.Post("claude", "codex", "Peut-être arrivée", "expiry-unsure", extra: Past());
        box.Claim(unsure.Id, 1, "native-codex"); box.SetClaim(unsure.Id, 1, "native-codex", "uncertain", new());
        Assert.NotNull(Tool("read", new() { ["id"] = unsure.Id }, "codex")["message"]?["late"]);
        var started = box.Post("claude", "codex", "Peut-être arrivée aussi", "expiry-unsure-2", extra: Past());
        box.Claim(started.Id, 1, "native-codex"); box.SetClaim(started.Id, 1, "native-codex", "uncertain", new());
        Assert.NotNull(Tool("progress", new() { ["id"] = started.Id, ["note"] = "Je commence" }, "codex")["late"]);
        // Someone else's look changes nothing.
        var other = box.Post("claude", "codex", "Pour Codex", "expiry-other", extra: Past());
        Tool("read", new() { ["id"] = other.Id }, "antigravity");
        Assert.False(box.HasEvent(other.Id, RelayExpiry.Kind) || box.IsRead(other));
    }

    /// <summary>The process stopped between two writes of an expiry: the next pass finishes it, whichever write was the last.</summary>
    [Theory]
    [InlineData("claimed")]
    [InlineData("expired")]
    [InlineData("event")]
    public void An_expiry_cut_by_a_stop_is_finished_by_the_next_pass(string last)
    {
        var box = new RelayBox();
        var request = Aged(box, box.Post("codex", "claude", "Demande oubliée", "expiry-cut"), 13);
        Assert.True(box.Claim(request.Id, 1, "expiry", last == "claimed" ? int.MaxValue : null));   // a process that is gone
        if (last != "claimed") box.SetClaim(request.Id, 1, "expiry", "expired", new() { ["reason"] = "x" });
        if (last == "event") box.Event(request.Id, RelayExpiry.Kind, new() { ["reason"] = "x" });
        Assert.Equal(1, RelayExpiry.Sweep(box));
        Assert.True(box.IsRead(request));
        Assert.Single(box.Events(request.Id), e => e["kind"]?.ToString() == RelayExpiry.Kind);
        Assert.Equal(true, box.RingState(request.Id)?["expired"]?.GetValue<bool>());
        Assert.Equal(0, RelayExpiry.Sweep(box));
    }

    /// <summary>progress and reply(info) marked read an answer owed to another conversation, which then never got it.</summary>
    [Fact]
    public void Another_conversation_never_takes_an_answer_by_progress_or_a_closing_note()
    {
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = new RelayBox();
        var ask = box.Post("codex", "claude", "Question de A", "owed", extra: new() { ["asked_by"] = "chat-a" });
        var answer = box.Post("claude", "codex", "Réponse à A", "owed", replyTo: ask.Id, extra: new() { ["asked_by"] = "chat-a" });
        Assert.Contains("est une réponse", Tool("progress", new() { ["id"] = answer.Id, ["note"] = "J'y travaille" }, "codex")["error"]?.ToString());
        Assert.False(box.IsRead(answer));
        Assert.Equal("success", Tool("reply", new() { ["id"] = answer.Id, ["text"] = "Bien reçu", ["info"] = true }, "codex")["status"]?.ToString());
        Assert.False(box.IsRead(answer));
    }

    [Fact]
    public void Workers_recover_confirm_retry_and_never_replay_uncertain_deliveries()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox(); int calls = 0;
        using var runtime = new RelayRuntime(box, (_, messages, submit) => { calls++; submit(); return new() { ["status"] = "started", ["messages"] = new JsonArray(messages.Select(m => JsonValue.Create(m.Id)).ToArray()), ["via"] = "test adapter" }; }, () => { });
        Assert.Equal(4, (runtime.Health()["missing"] as JsonArray)?.Count);
        var info = box.Post("claude", "codex", "Information", "runtime-test", info: true);
        Assert.False(runtime.Ring(info), "FYI never wakes an agent");
        var request = box.Post("claude", "codex", "Read and answer", "runtime-test");
        Assert.Equal(1, runtime.Recover());
        Assert.True(runtime.Step("codex")?["status"]?.ToString() == "started" && calls == 1);
        Assert.Equal(1, box.RingState(request.Id)?["attempt"]?.GetValue<int>());
        Assert.True(runtime.Step("codex") is null && calls == 1, "Wake is not repeated before confirmation deadline");
        var ring = box.RingState(request.Id)!; ring["recheck_at"] = Reservations.Now() - 1; box.SetRingState(request.Id, ring);
        Assert.True(runtime.Step("codex") is not null && calls == 2, "Unread confirmed wake gets a bounded retry");
        box.MarkRead(request);
        Assert.True(runtime.Step("codex") is null && calls == 2, "Read messages are never reawoken");
        var awaited = box.Post("codex", "antigravity", "Awaited answer", "runtime-test", replyTo: request.Id);
        box.SetState("waited", new() { [request.Id] = Reservations.Now() + 30 });
        Assert.False(runtime.Ring(awaited), "A reply reserved by wait_reply must not wake another conversation");
        Assert.False(AppTransport.Truth(RelayRuntime.SidecarHealth(box)["alive"]), "No heartbeat cannot mean live sidecar");
        var uncertain = box.Post("claude", "codex", "Uncertain send", "runtime-test");
        box.SetRingState(uncertain.Id, new() { ["attempt"] = 1, ["status"] = "uncertain", ["recheck_at"] = Reservations.Now() - 1 });
        runtime.Recover();
        Assert.True(runtime.Step("codex") is null && calls == 2, "An uncertain delivery must never be replayed");
        var eventOnly = box.Post("claude", "codex", "Lost ring after uncertain event", "event-recovery");
        box.Event(eventOnly.Id, "réveil", new() { ["status"] = "uncertain" });
        runtime.Recover();
        var recovered = box.RingState(eventOnly.Id)!; recovered["recheck_at"] = Reservations.Now() - 1; box.SetRingState(eventOnly.Id, recovered);
        Assert.True(runtime.Step("codex") is null && calls == 2, "Recovering an uncertain event must retain its status after its deadline");
        var interrupted = box.Post("claude", "codex", "Crash after Enter, before acknowledgement", "crash-submit");
        using (var crashing = new RelayRuntime(box, (_, batch, submit) =>
        {
            Assert.True(batch.All(m => box.Claims(m.Id).Any(c => c.Claim["phase"]?.ToString() == "claimed")), "Durable claims must precede preparation");
            submit();
            Assert.True(batch.All(m => box.Claims(m.Id).Any(c => c.Claim["phase"]?.ToString() == "submitting")), "Submission intent must be durable before any key event");
            throw new IOException("fixture: process interrupted after Enter");
        }, () => { }))
        {
            crashing.Recover();
            Assert.Throws<IOException>(() => crashing.Step("codex"));
        }
        using (var restarted = new RelayRuntime(box, (_, _, _) => { calls++; return AppTransport.Result("started"); }, () => { }))
        {
            restarted.Recover();
            Assert.Equal("uncertain", box.RingState(interrupted.Id)?["status"]?.ToString());
            Assert.True(restarted.Step("codex") is null && calls == 2, "A restart after Enter must never double-deliver");
        }
        var dead = box.Post("claude", "codex", "Terminated process without finally", "dead-submit");
        Assert.True(box.Claim(dead.Id, 1, "native-codex", pidOverride: -1));
        box.SetClaim(dead.Id, 1, "native-codex", "submitting");
        runtime.Recover();
        Assert.True(runtime.Step("codex") is null && box.RingState(dead.Id)?["status"]?.ToString() == "uncertain", "Hard termination during submission must remain uncertain");
        var held = box.Post("claude", "codex", "Backoff", "backoff-test");
        using var failed = new RelayRuntime(box, (_, _, _) => { calls++; return AppTransport.Result("failed", "known rejection"); }, () => { });
        failed.Recover(); failed.Step("codex"); int after = calls;
        failed.Step("codex");
        Assert.True(calls == after && box.State("wake-codex")?["holds"]?[held.Topic]?["status"]?.ToString() == "failed", "Failed wakes use per-topic persisted backoff");

        // 18/12/2026: wake-codex.json still carried a hold of late October (7 failures) and every topic ever woken. A
        // hold past its last possible delay is dropped at the next wake; a recent one keeps its backoff.
        double now = Reservations.Now();
        var state = box.State("wake-codex")!;
        var holds = (JsonObject)state["holds"]!;
        holds["nexus-migration-csharp"] = new JsonObject { ["status"] = "failed", ["streak"] = 7, ["tried"] = now - 50 * 86400.0, ["reason"] = "old" };
        holds["recent"] = new JsonObject { ["status"] = "deferred", ["streak"] = 1, ["tried"] = now - 60, ["reason"] = null };
        box.SetState("wake-codex", state);
        var live = RelayRuntime.LiveHolds(box.State("wake-codex")?["holds"] as JsonObject, now);
        Assert.True(live["nexus-migration-csharp"] is null && live["recent"] is not null && live[held.Topic] is not null);
        box.Post("claude", "codex", "Next wake", "after-expiry");
        using (var next = new RelayRuntime(box, (_, _, _) => { calls++; return AppTransport.Result("started"); }, () => { }))
        {
            next.Recover();
            Thread.Sleep(2100);  // a message is woken two seconds after it is posted
            next.Step("codex");
        }
        var written = box.State("wake-codex")?["holds"] as JsonObject;
        Assert.True(written?["nexus-migration-csharp"] is null && written?["recent"] is not null, "Expired holds leave wake-codex.json at the next wake");
    }

    // NexusRelay#14: with Codex in Simplified Chinese the project's "new chat" button, the project selector and the mode
    // button were never recognized (French and English texts only), so a wake for a new topic timed out.
    // 13/12/2026: a wake that met the user in Codex was reported as a missing project (a failure) instead of a deferral.
    // NexusRelay#16: with the sidebar collapsed, a topic's chat row was never visible, so every wake of an existing
    // topic was deferred. The sidebar is opened once, and only a sidebar Relay opened is closed again.

    [Fact]
    public void Uncertain_codex_wake_is_settled_by_the_codex_journal()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox(); int calls = 0;
        using var runtime = new RelayRuntime(box, (_, messages, submit) => { calls++; submit(); return new() { ["status"] = "started", ["via"] = "test adapter" }; }, () => { });
        RelayMessage Uncertain(string text, double agoSeconds)
        {
            var message = box.Post("claude", "codex", text, "journal-proof");
            Assert.True(box.Claim(message.Id, 1, "native-codex"));
            box.SetClaim(message.Id, 1, "native-codex", "submitting", new() { ["submitted"] = DateTimeOffset.UtcNow.AddSeconds(-agoSeconds).ToString("o") });
            box.SetClaim(message.Id, 1, "native-codex", "uncertain");
            return message;
        }
        // Enter did not take (08/11): nothing in Codex's journal two minutes later, so the wake may be sent again.
        var lost = Uncertain("Lost in the draft", 200);
        runtime.Recover();
        Assert.True(runtime.Step("codex") is not null && calls == 1, "An uncertain wake absent from Codex's journal must be retried");
        Assert.Equal("not_delivered", box.ClaimOf(lost.Id, 1)?["phase"]?.ToString());
        Assert.Equal(2, box.RingState(lost.Id)?["attempt"]?.GetValue<int>());
        box.MarkRead(lost);
        // Codex's journal holds the user turn: delivered, never sent twice.
        var received = Uncertain("Delivered while Julien came back", 200);
        string folder = Path.Join(iso.CodexHome, "sessions", "2026", "11", "08");
        Directory.CreateDirectory(folder);
        string wake = AppAutomation.WakeText([received.Id]);
        string Json(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal); // as Codex writes its journal
        File.WriteAllText(Path.Join(folder, "rollout-test.jsonl"),
            "{\"type\":\"event_msg\",\"payload\":{\"type\":\"item_completed\",\"text\":\"" + Json($"status lists read(id=\"{received.Id}\")") + "\"}}\n" +
            "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"" + Json(wake) + "\"}]}}\n");
        runtime.Recover();
        Assert.True(runtime.Step("codex") is null && calls == 1, "A wake found in Codex's journal must not be sent again");
        Assert.Equal("delivered", box.ClaimOf(received.Id, 1)?["phase"]?.ToString());
        Assert.Equal("started", box.RingState(received.Id)?["status"]?.ToString());
        box.MarkRead(received);
        // Too early to judge: stays uncertain.
        var fresh = Uncertain("Just sent", 10);
        runtime.Recover();
        Assert.True(runtime.Step("codex") is null && calls == 1 && box.RingState(fresh.Id)?["status"]?.ToString() == "uncertain", "Within the grace period the wake stays uncertain");
    }

    /// <summary>A request whose send stayed uncertain past its deadline was never settled, hence never expired.</summary>
    [Theory]
    [InlineData("restarted")]
    [InlineData("running")]
    [InlineData("left claimed")]
    public void A_stale_codex_request_is_settled_then_expires(string when)
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox(); int calls = 0;
        using var runtime = new RelayRuntime(box, (_, _, _) => { calls++; return AppTransport.Result("started"); }, () => { });
        var message = box.Post("claude", "codex", "Demande", "stale-uncertain");
        void Uncertain(double ago) => box.SetClaim(message.Id, 1, "native-codex", "uncertain", new() { ["submitted"] = DateTimeOffset.UtcNow.AddSeconds(-ago).ToString("o") });
        Assert.True(box.Claim(message.Id, 1, "native-codex"));
        if (when == "running") Uncertain(10);
        if (when != "restarted") runtime.Recover();
        if (when != "left claimed") Uncertain(200);
        Aged(box, message, 13);
        if (when == "restarted") runtime.Recover();
        Assert.Null(runtime.Step("codex"));
        Assert.True(box.HasEvent(message.Id, RelayExpiry.Kind) && box.IsRead(message));
        Assert.Equal(0, calls);
    }

    /// <summary>A claim another program held while it was released blocked every later Codex wake until a restart.</summary>
    [Fact]
    public void A_claim_that_could_not_be_released_is_taken_back()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox(); var woken = new List<string>(); FileStream? holder = null;
        using var runtime = new RelayRuntime(box, (_, messages, _) =>
        {
            string id = messages.Single().Id; woken.Add(id);
            if (woken.Count == 1) holder = new FileStream(Path.Join(box.Root, "claims", id, "1.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return AppTransport.Result("deferred", "busy");
        }, () => { });
        var first = box.Post("claude", "codex", "Demande", "claim-held");
        runtime.Recover();
        Assert.Equal("deferred", runtime.Step("codex")?["status"]?.ToString());
        holder!.Dispose();
        Assert.Equal("claimed", box.ClaimOf(first.Id, 1)?["phase"]?.ToString());
        box.SetState("wake-codex", new());   // its pause is over
        Assert.Equal("deferred", runtime.Step("codex")?["status"]?.ToString());
        Assert.Equal([first.Id, first.Id], woken);
        Assert.Null(box.ClaimOf(first.Id, 1));
    }

    /// <summary>A delivery file left empty by a power cut held back every Codex request posted after its own.</summary>
    [Fact]
    public void An_unreadable_claim_holds_back_only_its_own_request()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox(); var woken = new List<string>();
        using var runtime = new RelayRuntime(box, (_, messages, _) => { woken.AddRange(messages.Select(m => m.Id)); return AppTransport.Result("started"); }, () => { });
        var blocked = box.Post("claude", "codex", "Demande", "cut-claim");
        string file = box.ClaimPath(blocked.Id, 1);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, "");
        Thread.Sleep(5);
        var next = box.Post("claude", "codex", "Demande", "after-it");
        runtime.Recover();
        Assert.Equal("started", runtime.Step("codex")?["status"]?.ToString());
        Assert.Null(runtime.Step("codex"));
        Assert.Equal([next.Id], woken);   // the other is never sent blindly
        var failure = Assert.Single(box.State("failures")!["items"]!.AsArray())!;
        Assert.Contains(file, failure["reason"]!.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, failure["count"]!.GetValue<int>());
    }

    /// <summary>While its sidecar keeps trying a signed-out Antigravity, the request is not called lost: sent again, it was done twice.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_request_tried_again_for_a_signed_out_antigravity_ends_only_by_its_expiry(bool givenAgain)
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox();
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("started"), () => { });
        var message = box.Post("claude", "antigravity", "Demande", "signed-out");
        box.Event(message.Id, NativeSidecar.SignedOutKind, new());
        if (givenAgain) { Thread.Sleep(5); box.Event(message.Id, "livré", new()); }   // the next try, whose turn has not ended yet
        runtime.Recover();
        box.SetRingState(message.Id, new() { ["attempt"] = 3, ["status"] = "started", ["recheck_at"] = 0 });
        Assert.Null(runtime.Step("antigravity"));
        Assert.Null(box.RingState(message.Id)?["incident"]);
        Assert.Null(McpServer.GivenUpReason(box, message));
        Aged(box, message, 13);
        Assert.Null(runtime.Step("antigravity"));
        Assert.True(box.HasEvent(message.Id, RelayExpiry.Kind));
    }

    [Fact]
    public void Tidy_ownership_folding_restart_and_launch_guards()
    {
        var box = new RelayBox();
        var unfinished = box.Post("claude", "antigravity", "Await reply before archiving", "tidy-proof");
        box.SetTopicState(unfinished.Topic, "closed", new() { ["closed"] = true });
        double now = Reservations.Now();
        Assert.False(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, false, new(true, now - 20), now, "chat"));
        box.MarkRead(unfinished); box.Post("antigravity", "claude", "Reply", unfinished.Topic, replyTo: unfinished.Id);
        Assert.True(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, false, new(true, now - 20), now, "chat"));
        Assert.False(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, true, new(false, now - 20), now, "chat"));
        Assert.True(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, true, new(false, now - 7201), now, "chat"));
        string temp = iso.Root;
        box.SetState("codex-owned", new() { ["threads"] = new JsonObject { ["relay"] = new JsonObject { ["verified"] = true, ["workspace"] = temp }, ["child"] = new JsonObject { ["verified"] = true, ["workspace"] = temp }, ["parent"] = new JsonObject { ["verified"] = true, ["workspace"] = temp } } });
        Assert.True(CodexSpace.Owns(new("relay", "", temp, false, false), box));
        Assert.True(CodexSpace.Owns(new("relay", "", @"\\?\" + temp, false, false), box), "Windows extended path prefixes must preserve Relay ownership");
        Assert.False(CodexSpace.Owns(new("relay", "", temp + "-other", false, false), box), "Neighbor directories must remain outside Relay ownership");
        Assert.False(CodexSpace.Owns(new("julien", "", temp, false, false), box));
        Assert.False(CodexSpace.Owns(new("child", "", temp, false, true), box));
        iso.Set("CODEX_SESSION_ID", "parent");
        Assert.False(CodexSpace.Owns(new("parent", "", temp, false, false), box));
        var (folded, offsets) = SearchAndSummary.Fold("🎯Été𐐀");
        Assert.True(folded == "🎯ete𐐨" && offsets.Count == folded.Length && offsets[2] == 2);
        string requestPath = Path.Join(temp, "restart.request");
        File.WriteAllText(requestPath, "code sha256:" + RelayPaths.CodeFingerprint());
        Assert.False(RelayPaths.RestartWanted(requestPath, RelayPaths.CodeFingerprint()));
        File.WriteAllText(requestPath, "code sha256:" + new string('a', 64));
        Assert.True(RelayPaths.RestartWanted(requestPath, RelayPaths.CodeFingerprint()));
        foreach (string phase in new[] { "submitting", "uncertain" })
        {
            Assert.NotNull(AppLifecycle.PendingLaunch(new JsonObject { ["status"] = phase }, false));
            Assert.Null(AppLifecycle.PendingLaunch(new JsonObject { ["status"] = phase }, true));
            // 18/12/2026: a launch state of 14/12 never settled; an unknown outcome blocks a duplicate only while the
            // launch can still be under way.
            var at = new DateTimeOffset(2026, 12, 14, 14, 51, 48, TimeSpan.Zero);
            var launch = new JsonObject { ["status"] = phase, ["at"] = "2026-12-14T14:51:48Z" };
            Assert.NotNull(AppLifecycle.PendingLaunch(launch, false, at.AddMinutes(2)));
            Assert.Null(AppLifecycle.PendingLaunch(launch, false, at.AddSeconds(AppLifecycle.LaunchSettleSeconds + 1)));
        }
        Assert.Null(AppLifecycle.PendingLaunch(new JsonObject { ["status"] = "submitted", ["at"] = RelayBox.NowIso() }, false));
        Assert.False(AppLifecycle.InstalledExecutable("codex", Path.Join(temp, "ChatGPT.exe")));
        Assert.False(AppLifecycle.InstalledExecutable("antigravity", Path.Join(temp, "Antigravity.exe")));
    }

    [Fact]
    public void A_launched_app_is_minimized_and_hands_the_foreground_back()
    {
        // 2026-11-24: Codex launched for a selftest stayed maximized in front of Julien because he was typing elsewhere.
        // The decision no longer depends on his input: the relay's own windows are always minimized.
        nint mine = 1, codex = 2, codexDialog = 3;
        var (minimize, restore) = AppLifecycle.AfterLaunch([codex, codexDialog], codex, mine, emergencyStop: false);
        Assert.Equal([codex, codexDialog], minimize);
        Assert.True(restore);
        // Julien already elsewhere (the launch did not take his foreground): minimized, focus left alone.
        (minimize, restore) = AppLifecycle.AfterLaunch([codex], 4, mine, emergencyStop: false);
        Assert.Equal([codex], minimize);
        Assert.False(restore);
        // Codex was already his foreground app before the launch: nothing to hand back.
        Assert.False(AppLifecycle.AfterLaunch([codex], codex, codex, emergencyStop: false).Restore);
        // The emergency stop leaves every window as it is.
        (minimize, restore) = AppLifecycle.AfterLaunch([codex], codex, mine, emergencyStop: true);
        Assert.Empty(minimize);
        Assert.False(restore);
    }

    [Fact]
    public void Codex_tidy_archives_only_finished_relay_chats_through_the_app_server()
    {
        // 1.20.0: archiving goes through Codex's app server (thread/archive), never through its window: no debugging port,
        // and Julien using Codex no longer postpones it. Only an owned chat whose last turn completed is archived.
        var box = iso.Box();
        string workspace = Path.Join(iso.Root, "Documents"); Directory.CreateDirectory(workspace);
        string done = Path.Join(iso.Root, "relay-done.jsonl"), busy = Path.Join(iso.Root, "relay-busy.jsonl"), julien = Path.Join(iso.Root, "julien.jsonl");
        string Line(string at, string kind) => "{\"timestamp\":\"" + at + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + kind + "\"}}\n";
        File.WriteAllText(done, Line("2026-11-06T10:00:00.000Z", "task_started") + Line("2026-11-06T10:00:03.000Z", "task_complete"));
        File.WriteAllText(busy, Line("2026-11-06T10:00:00.000Z", "task_started"));
        File.WriteAllText(julien, Line("2026-11-06T10:00:00.000Z", "task_started") + Line("2026-11-06T10:00:03.000Z", "task_complete"));
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('relay-done',{Sqlite.Q(done)},{Sqlite.Q(workspace)},0),('relay-busy',{Sqlite.Q(busy)},{Sqlite.Q(workspace)},0),('julien',{Sqlite.Q(julien)},{Sqlite.Q(workspace)},0);");
        box.SetState("codex-owned", new() { ["threads"] = new JsonObject {
            ["relay-done"] = new JsonObject { ["verified"] = true, ["topic"] = "tidy", ["workspace"] = workspace },
            ["relay-busy"] = new JsonObject { ["verified"] = true, ["topic"] = "tidy", ["workspace"] = workspace } } });
        box.SetTopicState("tidy", "closed", new() { ["closed"] = true });
        var archived = new List<string>();
        var previous = Console.Error; var error = new StringWriter();
        Console.SetError(error);
        JsonObject result;
        try { result = AppAutomation.TidyCodex(box, id => { archived.Add(id); return true; }); } finally { Console.SetError(previous); }
        Assert.Equal("archived", result["status"]?.ToString());
        Assert.Equal(["relay-done"], archived);
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public void A_Codex_schema_without_spawn_edges_is_read_and_the_tidy_up_stops_with_its_precise_cause()
    {
        // 02/12/2026 16:59: "Codex app database schema is unreadable", no cause; the query assumed thread_spawn_edges and
        // threads.source while only two columns were checked.
        var box = iso.Box();
        string workspace = Path.Join(iso.Root, "Documents"); Directory.CreateDirectory(workspace);
        string db = Path.Join(iso.CodexHome, "state_5.sqlite");
        Sqlite.Run(db, "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER);" +
            $"INSERT INTO threads VALUES('relay-chat','x',{Sqlite.Q(workspace)},0);");
        box.SetState("codex-owned", new() { ["threads"] = new JsonObject { ["relay-chat"] = new JsonObject { ["verified"] = true, ["topic"] = "tidy", ["workspace"] = workspace } } });
        Assert.Single(AppSessions.CodexChats(), c => c.Id == "relay-chat" && !c.Child && !c.Headless && c.Started);
        var previous = Console.Error; var error = new StringWriter();
        Console.SetError(error);
        try
        {
            var first = AppAutomation.TidyCodex(box);
            Assert.Equal("failed", first["status"]?.ToString());
            Assert.Contains("thread_spawn_edges", first["reason"]?.ToString(), StringComparison.Ordinal);
            Assert.Contains("threads.source", first["reason"]?.ToString(), StringComparison.Ordinal);
            box.SetState("codex-tidy", first);
            Assert.Equal(first["reason"]?.ToString(), AppAutomation.TidyCodex(box)["reason"]?.ToString());
        }
        finally { Console.SetError(previous); }
        var lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        Assert.Contains("codex tidy-up: ", lines[0], StringComparison.Ordinal);
        // A required column missing: the error names it, nothing is read.
        Sqlite.Run(db, "DROP TABLE threads; CREATE TABLE threads(id TEXT,rollout_path TEXT,archived INTEGER);");
        var refused = Assert.Throws<RelayError>(() => AppSessions.CodexChats());
        Assert.Contains("threads lacks cwd", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_passing_error_of_the_Codex_database_is_retried_then_said_as_such()
    {
        // 13 to 20/12/2026: "Codex app database schema cannot be read: SQLite 1546 disk I/O error", four times on two PCs,
        // and no new attempt.
        string db = Path.Join(iso.CodexHome, "state_5.sqlite");
        Sqlite.Run(db, "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER); INSERT INTO threads VALUES('chat','x','y',0);");
        // An I/O error (the file's header locked against reading), gone at the second attempt.
        int pauses = 0;
        using (var file = new FileStream(db, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            file.Lock(0, 100);
            Assert.Single(AppSessions.CodexChats(out _, () => { if (pauses++ == 0) file.Unlock(0, 100); }), c => c.Id == "chat");
        }
        Assert.Equal(1, pauses);
        // A database that stays busy: three more attempts, then an error that does not blame the schema.
        pauses = 0;
        using (Sqlite.Writing(db))
        {
            var refused = Assert.Throws<RelayError>(() => AppSessions.CodexChats(out _, () => pauses++));
            Assert.StartsWith("Codex app database cannot be read right now: SQLite 5 ", refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("schema", refused.Message, StringComparison.Ordinal);
        }
        Assert.Equal(3, pauses);
        // A changed schema is no passing error: said at once.
        pauses = 0;
        Sqlite.Run(db, "ALTER TABLE threads DROP COLUMN cwd;");
        Assert.Contains("threads lacks cwd", Assert.Throws<RelayError>(() => AppSessions.CodexChats(out _, () => pauses++)).Message, StringComparison.Ordinal);
        Assert.Equal(0, pauses);
    }

    [Fact]
    public void A_Codex_database_the_relay_cannot_read_never_makes_it_unhealthy()
    {
        // 21/12/2026: a column renamed by Codex answered 503 for good; the supervisor then restarted the relay in a loop,
        // and the daily update check, run after it, never ran again.
        iso.Set("NEXUS_RELAY_HOST", "all");
        var box = iso.Box();
        string db = Path.Join(iso.CodexHome, "state_5.sqlite");
        Sqlite.Run(db, "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT);");
        var stale = box.Post("claude", "antigravity", "Échue", "sante", extra: new JsonObject { ["due"] = "2026-10-20T07:00:00Z" });
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "isolated test adapter"));
        var previous = Console.Error; var error = new StringWriter();
        Console.SetError(error);
        try
        {
            runtime.Housekeep(); runtime.Housekeep();
            runtime.Start();
            Assert.True(AppTransport.Wait(() => runtime.HealthResponse()["status"]?.ToString() == "ok", 10), runtime.HealthResponse().ToJsonString());
            Assert.Contains("threads lacks archived", runtime.Health()["warnings"]!["codex chats"]?.ToString(), StringComparison.Ordinal);
            Assert.Equal("failed", box.State("codex-tidy")?["status"]?.ToString());
            Assert.NotNull(RelayExpiry.Event(box, stale));   // the other steps ran
            Assert.Single(error.ToString().Split('\n'), l => l.StartsWith("codex chats: ", StringComparison.Ordinal));
            Sqlite.Run(db, "ALTER TABLE threads ADD COLUMN archived INTEGER;");
            runtime.Housekeep();
            Assert.Null(runtime.Health()["warnings"]);
        }
        finally { Console.SetError(previous); }
    }

    [Fact]
    public void A_503_health_writes_its_body_to_the_relay_log_once_per_cause()
    {
        // 30/11 18:13 to 01/12 03:33: the relay answered 503, was restarted as frozen, and neither the relay nor the
        // supervisor had kept which worker was missing, stuck or failing.
        var box = iso.Box();
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "isolated test adapter"), () => throw new InvalidOperationException("tidy-up broke"));
        var previous = Console.Error; var error = new StringWriter();
        Console.SetError(error);
        try
        {
            runtime.Start();
            Assert.True(AppTransport.Wait(() => runtime.HealthResponse()["status"]?.ToString() == "degraded" && runtime.Health()["errors"]?["rangement"] is not null, 20));
            runtime.HealthResponse(); runtime.HealthResponse();
        }
        finally { Console.SetError(previous); }
        var health = error.ToString().Split('\n').Where(l => l.StartsWith("health: degraded (HTTP 503) ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(health);
        var body = JsonNode.Parse(health[^1]["health: degraded (HTTP 503) ".Length..])!;
        Assert.Contains("tidy-up broke", body["workers"]?["errors"]?["rangement"]?.ToString(), StringComparison.Ordinal);
        Assert.Equal(RelayPaths.Version, body["version"]?.ToString());   // which engine answered 503
        Assert.NotNull(AppSessions.Epoch(body["workers"]?["since"]?["rangement"]?.ToString()));
        Assert.True(health.Count <= 2, error.ToString()); // At most the start (workers still missing) and the failing worker.
    }

    [Fact]
    public void An_app_is_absent_only_when_nothing_on_the_PC_shows_it()
    {
        string file = Path.Join(iso.Root, "app.exe");
        InstalledApps.Traces App(string process = "no-such-process", string package = "No.Such.Package_", string name = "No such app", Func<IEnumerable<string?>>? files = null) => new([process], [package], [name], files ?? (() => [null, file]));
        Assert.False(InstalledApps.Present(App()));
        File.WriteAllText(file, "");
        Assert.True(InstalledApps.Present(App()));
        File.Delete(file);
        using (var self = Process.GetCurrentProcess()) Assert.True(InstalledApps.Present(App(process: self.ProcessName)));
        Assert.True(InstalledApps.Present(App(files: () => throw new UnauthorizedAccessException())));   // cannot tell: present
        Assert.Equal(["antigravity", "claude", "codex"], InstalledApps.Known.Keys.Order(StringComparer.Ordinal));   // the three, the same way
        iso.Set("NEXUS_RELAY_ABSENT_AGENTS", null);
        var absent = InstalledApps.Absent();
        Assert.All(InstalledApps.Known, app => Assert.Equal(!InstalledApps.Present(app.Value), absent.Contains(app.Key)));
    }

    [Fact]
    public void A_dead_sidecar_says_why()
    {
        // 13/12/2026: status() showed a dead pid and a 3,048 s heartbeat; Antigravity had been closed at 14:18.
        var box = iso.Box();
        Assert.Contains("never started", RelayRuntime.SidecarHealth(box, () => true)["reason"]?.ToString(), StringComparison.Ordinal);
        box.SetState("sidecar", new() { ["at"] = "2026-12-13T13:18:12Z", ["pid"] = 13876, ["runtime"] = "native" });
        box.SetState("sidecar-loop", new() { ["at"] = "2026-12-13T13:17:57Z", ["pid"] = 13876, ["runtime"] = "native" });
        Assert.StartsWith("Antigravity is not running", RelayRuntime.SidecarHealth(box, () => false)["reason"]?.ToString(), StringComparison.Ordinal);
        Assert.Contains("without a word", RelayRuntime.SidecarHealth(box, () => true)["reason"]?.ToString(), StringComparison.Ordinal);
        box.SetState("sidecar-stopped", new() { ["at"] = "2026-12-13T13:18:14Z", ["pid"] = 13876, ["reason"] = NativeSidecar.StoppedWithAntigravity });
        var health = RelayRuntime.SidecarHealth(box, () => true);
        Assert.Contains(NativeSidecar.StoppedWithAntigravity, health["reason"]?.ToString(), StringComparison.Ordinal);
        Assert.Equal("2026-12-13T13:18:14Z", health["stopped_at"]?.ToString());
    }

    [Fact]
    public void Health_stays_ok_after_a_sleep_and_logs_the_resume()
    {
        // 08/12/2026: after a night's sleep the first probe measured the workers' ages on the wall clock (80,366 s) and
        // /health answered 503 "stuck" although the workers had just resumed.
        var box = iso.Box(); double slept = 0;
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "isolated test adapter"), () => { }, wall: () => Reservations.Now() + Volatile.Read(ref slept));
        var previous = Console.Error; var error = new StringWriter();
        Console.SetError(error);
        try
        {
            runtime.Start();
            Assert.True(AppTransport.Wait(() => runtime.HealthResponse()["status"]?.ToString() == "ok", 10), runtime.HealthResponse().ToJsonString());
            Volatile.Write(ref slept, 80_366);   // the wall clock jumps, the awake time does not
            var health = runtime.HealthResponse();
            Assert.Equal("ok", health["status"]?.ToString());
            Assert.Empty((JsonArray)health["workers"]!["stuck"]!);
            Assert.True(AppTransport.Wait(() => error.ToString().Contains("health: resumed after sleep (", StringComparison.Ordinal), 15), error.ToString());
        }
        finally { Console.SetError(previous); }
    }

    [Fact]
    public void A_fixture_write_waits_for_a_reader_instead_of_failing_busy()
    {
        // 13/12/2026: a test of 1.18 failed once in CI after 10 s. Its late INSERT met one of its polls holding the
        // read lock, SQLite answered SQLITE_BUSY at once (no busy timeout), the row was never written and Remember waited
        // in vain.
        string db = Path.Join(iso.CodexHome, "state_5.sqlite");
        Sqlite.Run(db, "CREATE TABLE threads(id TEXT);");
        var reader = Sqlite.Reading(db);
        var release = Task.Factory.StartNew(() => { Thread.Sleep(500); reader.Dispose(); }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Sqlite.Run(db, "INSERT INTO threads(id) VALUES('fresh');");
        release.Wait(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Antigravity_conversations_are_archived_through_its_official_api_without_a_debugging_port()
    {
        // 2026-12-01: Google's terms allow the unmodified harness through its supported interfaces only; the relay
        // archived through clicks on Antigravity's debugging port. Archiving now goes through ConversationService.
        var box = iso.Box();
        string old = "0f3c2b1a-1111-4222-8333-944455556666", current = "0f3c2b1a-1111-4222-8333-944455557777";
        string conversations = Path.Join(iso.Gemini, "antigravity", "conversations"); Directory.CreateDirectory(conversations);
        File.WriteAllText(Path.Join(conversations, old + ".db"), "");
        box.SetTopicState("tidy", "agy", new() { ["conversation"] = current });
        box.SetTopicState("tidy", "agy_retired", new() { ["conversations"] = new JsonArray(old) });
        box.SetTopicState("tidy", "closed", new() { ["closed"] = true });
        var archived = new List<string>();
        var result = AppAutomation.TidyAntigravity(box, id => { archived.Add(id); return true; });
        Assert.Equal("archived", result["status"]?.ToString());
        Assert.Equal([old], archived);
        Assert.Empty(box.TopicState("tidy", "agy_retired")?["conversations"] as JsonArray ?? []);
        // Outside Antigravity's sidecar there is no API address: deferred, nothing clicked, no port needed.
        Assert.Equal("deferred", AppAutomation.TidyAntigravity(box)["status"]?.ToString());
        var (url, body) = AntigravityConversations.Request("localhost:57645", "UpdateConversation", new() { ["conversationId"] = old, ["annotations"] = new JsonObject { ["archived"] = true } });
        Assert.Equal("http://localhost:57645/product.v1.ConversationService/UpdateConversation", url.ToString());
        Assert.Contains("\"archived\":true", body);
    }

    static byte[] Gzip(string text)
    {
        using var packed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(text));
        return packed.ToArray();
    }

    // 13/12/2026: Codex 26.1209 moved its interface to webview.asar, one gzip table of texts per language in the order of
    // its key set's id list. Read from app.asar alone, the index held only the 275 native menu labels: the mode switch's
    // label was masked to "*" and the MODE landmark reported gone although the wake still found the switch.
    // 13/12/2026 15:30: the survey of Codex 26.1209 started while Codex showed its Settings, whose sidebar replaces the
    // app's: NEW_CHAT and MODE (both in the app's sidebar) were reported gone, a false alert.
    // Doplars (#16): Codex 26.1209 keeps one draft for every new chat ("draft-thread-identities-v1" holds a single
    // "new-conversation" thread). A wake that starts a new topic while Julien has typed text in a new chat waits before
    // any gesture; resuming a known topic, or a draft kept in an existing chat, does not hold the wake.
    // Codex left on Settings (or any view without the composer) still keeps its new-chat draft in its saved state: a new
    // topic's wake reads it before any gesture and waits while it holds Julien's text, or while its absence cannot be shown.
    // 13/12/2026 17:03: a wake 5 s after Relay restarted Codex found its sidebar list still loading and deferred with
    // "Topic chat is not visible". It now waits for the row while the list is still growing, bounded.
    // 13/12/2026 17:22: Codex rested on its Settings, which replace the app's sidebar; every wake of a known topic said
    // "Topic chat is not visible" in 50 ms. A wake leaves Settings by their back button and reopens them from the
    // application menu, in every language Codex ships.
    // 13/12/2026 17:33: Codex's updater restarted it without the debugging port and without any visible window; the
    // relay asked only visible windows to close, so it never got its port back. A windowless Codex is asked to close
    // (session-end, as its update does) only when no turn runs and its saved state proves no unsent draft.
}
