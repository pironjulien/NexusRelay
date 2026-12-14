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
    public void Package_family_lookup_is_native_and_rejects_an_unregistered_family()
    {
        Assert.False(AppLifecycle.PackageFamilyInstalled("OpenAI.Codex_0000000000000"));
        Assert.False(AppLifecycle.PackageFamilyInstalled("not a family"));
    }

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
            Assert.Equal(20, ((await Rpc("tools/list"))["tools"] as JsonArray)!.Count);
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
        // The session's entry left behind by a process that ended (Remote Control off or cut by another account's sign-in).
        File.WriteAllText(Path.Join(sessions, "999998.json"), new JsonObject { ["pid"] = 999998, ["cwd"] = project, ["messagingSocketPath"] = @"\\.\pipe\cc-msg-" + new string('c', 32), ["updatedAt"] = 1797167837988 }.ToJsonString());
        var ended = ClaudeInbox.Diagnose();
        Assert.Equal("process ended", ended["state"]?.ToString());
        Assert.False(AppTransport.Truth(ended["open"]));
        Assert.Contains("another Claude account", ended["hint"]?.ToString(), StringComparison.Ordinal);
        File.Delete(Path.Join(sessions, "999998.json"));

        string pipe = "cc-msg-" + Guid.NewGuid().ToString("N"), token = Guid.NewGuid().ToString("N");
        int pid = Environment.ProcessId;
        File.WriteAllText(Path.Join(sessions, $"{pid}.json"), new JsonObject { ["pid"] = pid, ["cwd"] = project, ["procStart"] = "1", ["messagingSocketPath"] = @"\\.\pipe\" + pipe, ["hostSessionId"] = "local_test", ["updatedAt"] = 1 }.ToJsonString());
        File.WriteAllText(Path.Join(sessions, $"{pid}.{new string('a', 64)}.key"), new JsonObject { ["peerToken"] = token, ["procStartFt"] = "1" }.ToJsonString());
        File.WriteAllText(Path.Join(sessions, "999999.json"), new JsonObject { ["pid"] = 999999, ["cwd"] = Path.Join(iso.Root, "elsewhere"), ["messagingSocketPath"] = @"\\.\pipe\cc-msg-" + new string('b', 32) }.ToJsonString());
        Assert.Equal("local_test", ClaudeInbox.Find()?.HostSessionId);
        var open = ClaudeInbox.Diagnose();
        Assert.Equal("open", open["state"]?.ToString());
        Assert.False(AppTransport.Truth(open["remote_control"]));   // no bridgeSessionId: its process ends after the next turn
        Assert.Contains("Remote Control looks off", open["hint"]?.ToString(), StringComparison.Ordinal);
        File.WriteAllText(Path.Join(sessions, $"{pid}.json"), new JsonObject { ["pid"] = pid, ["cwd"] = project, ["procStart"] = "1", ["messagingSocketPath"] = @"\\.\pipe\" + pipe, ["hostSessionId"] = "local_test", ["updatedAt"] = 1, ["bridgeSessionId"] = "session_test" }.ToJsonString());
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

    [Fact]
    public void Workers_recover_confirm_retry_and_never_replay_uncertain_deliveries()
    {
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox(); int calls = 0;
        using var runtime = new RelayRuntime(box, (_, messages, submit) => { calls++; submit(); return new() { ["status"] = "started", ["messages"] = new JsonArray(messages.Select(m => JsonValue.Create(m.Id)).ToArray()), ["via"] = "test adapter" }; }, () => { });
        Assert.True(AppSessions.IsRelay(new("id", "", @"\\?\" + AppSessions.RelayDirectory, false, false)), "Windows extended path prefixes must preserve Relay ownership");
        Assert.False(AppSessions.IsRelay(new("id", "", AppSessions.RelayDirectory + "-other", false, false)), "Neighbor directories must remain outside Relay ownership");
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
    }

    [Fact]
    public void Uncertain_codex_wake_is_settled_by_the_codex_journal_and_a_leftover_draft_is_recognized()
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
        // Only Relay's exact wake text is its own leftover; anything else in the draft is Julien's.
        Assert.True(AppAutomation.IsRelayDraft(AppAutomation.WakeText(["a-1", "b-2"])));
        Assert.True(AppAutomation.IsRelayDraft("  " + wake + "\n"));
        Assert.False(AppAutomation.IsRelayDraft(wake + " et aussi regarde FMW"));
        Assert.False(AppAutomation.IsRelayDraft("Salut, read(id=\"x\")"));
        Assert.False(AppAutomation.IsRelayDraft(""));
    }

    // NexusRelay#14: with Codex in Simplified Chinese the project's "new chat" button, the project selector and the mode
    // button were never recognized (French and English texts only), so a wake for a new topic timed out.
    [Fact]
    public void Codex_labels_are_recognized_in_every_language_the_app_ships()
    {
        Assert.Contains("在 Nexus Relay 中开始新聊天", CodexLabels.For("newChatIn", "Nexus Relay"));
        Assert.Contains("Start new chat in Nexus Relay", CodexLabels.For("newChatIn", "Nexus Relay"));
        Assert.Contains("Démarrer un nouveau chat dans Nexus Relay", CodexLabels.For("newChatIn", "Nexus Relay"));
        Assert.Contains("{folder}で新しいチャットを開始".Replace("{folder}", "Nexus Relay"), CodexLabels.For("newChatIn", "Nexus Relay"));
        // The selector names its project whatever the language's punctuation: full-width colon, quotes, no-break space.
        Assert.Equal("Nexus Relay", CodexLabels.Name("changeProject", "Change project: Nexus Relay"));
        Assert.Equal("Nexus Relay", CodexLabels.Name("changeProject", "Changer de projet : Nexus Relay"));
        Assert.Equal("Nexus Relay", CodexLabels.Name("changeProject", "切换项目：Nexus Relay"));
        Assert.Equal("Nexus Relay", CodexLabels.Name("changeProject", "更改项目：Nexus Relay"));
        Assert.Equal("Nexus Relay", CodexLabels.Name("changeProject", "Pakeisti projektą: „Nexus Relay“"));
        Assert.Equal("a: b", CodexLabels.Name("changeProject", "Change project: a: b"));
        Assert.Null(CodexLabels.Name("changeProject", "Change project"));
        Assert.Null(CodexLabels.Name("changeProject", "Nexus Relay"));
        Assert.Null(CodexLabels.Name("changeProject", ""));
        Assert.Equal("Codex", CodexLabels.Name("switchMode", "切换模式，当前模式：Codex"));
        foreach (string key in new[] { "newChatIn", "changeProject", "switchMode" })
            Assert.All(CodexLabels.All(key), text => Assert.True(text.Split("{name}").Length == 2 && text.Replace("{name}", "").Trim().Length > 0, $"{key}: \"{text}\" must carry one name and some text"));
        foreach (var (key, french, chinese) in new[] { ("newChat", "Nouveau chat", "新聊天"), ("showSidebar", "Afficher la barre latérale", "显示侧边栏"), ("hideSidebar", "Masquer la barre latérale", "隐藏侧边栏"), ("archiveChat", "Archiver le chat", "归档聊天"), ("archive", "Archiver", "归档") })
        {
            Assert.Contains(french, CodexLabels.All(key));
            Assert.Contains(chinese, CodexLabels.All(key));
            Assert.DoesNotContain(CodexLabels.All(key), text => text.Contains('{'));
        }
        // Codex 26.1209 (read from its files): the project menu item that replaced the clear-project button, and the
        // sidebar toggle of a previewed collapsed sidebar, which no language translates.
        Assert.Contains("Ne pas travailler dans un projet", CodexLabels.All("clearProject"));
        Assert.Contains("Don't work in a project", CodexLabels.All("clearProject"));
        Assert.Contains("Pin sidebar", CodexLabels.All("pinSidebar"));
        foreach (var (key, texts) in CodexLabels.BuiltIn())
            Assert.All(texts!.AsArray(), text => Assert.True(CodexLabels.All(key).Contains(text!.ToString()) || key == "changeProject", $"{key}: the shipped table lacks the built-in \"{text}\""));
        // The table is a file beside the engine (never inside it: Defender quarantined the engines that embedded it).
        // Missing, unreadable or incomplete, the French and English texts still wake Codex.
        string folder = Path.Join(Path.GetTempPath(), "nexusrelay-labels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.True(File.Exists(Path.Join(AppContext.BaseDirectory, CodexLabels.FileName)), "CodexLabels.json must be shipped beside the engine");
            Assert.Null(typeof(CodexLabels).Assembly.GetManifestResourceStream("NexusRelay.CodexLabels.json"));
            string broken = Path.Join(folder, "broken.json"), partial = Path.Join(folder, "partial.json");
            File.WriteAllText(broken, "{ not json");
            File.WriteAllText(partial, """{"newChat":["New chat"]}""");
            foreach (string path in new[] { Path.Join(folder, "absent.json"), broken, partial })
            {
                var table = CodexLabels.Load(path);
                Assert.Contains("Start new chat in {name}", table["newChatIn"]!.AsArray().Select(text => text!.ToString()));
                Assert.Contains("Démarrer un nouveau chat dans {name}", table["newChatIn"]!.AsArray().Select(text => text!.ToString()));
                Assert.Contains("Changer de projet : {name}", table["changeProject"]!.AsArray().Select(text => text!.ToString()));
            }
            // Every built-in text is in the shipped table: the fallback never knows a label the full table lacks.
            foreach (var (key, texts) in CodexLabels.BuiltIn())
                Assert.All(texts!.AsArray(), text => Assert.Contains(text!.ToString(), CodexLabels.All(key)));
        }
        finally { Directory.Delete(folder, true); }
        // The page-side test is the same rule as Name: a prefix and a suffix around a non-empty name.
        Assert.Contains($"[{AppTransport.Quote("切换项目：")},\"\"]", CodexLabels.JsMatch("changeProject"));
    }

    // 13/12/2026: a wake that met the user in Codex was reported as a missing project (a failure) instead of a deferral.
    [Fact]
    public void A_user_in_Codex_defers_the_new_chat_step_instead_of_reporting_a_missing_project()
    {
        int presses = 0;
        bool Press() { presses++; return true; }
        Assert.Equal(("deferred", "Julien is using Codex or emergency stop active"), AppAutomation.NewChatStop(true, true, Press, "missing"));
        Assert.Equal(("deferred", "Julien is using Codex or emergency stop active"), AppAutomation.NewChatStop(true, false, Press, "missing"));
        Assert.Equal(0, presses);
        Assert.Equal(("failed", "missing"), AppAutomation.NewChatStop(false, false, Press, "missing"));
        Assert.Equal(0, presses);
        Assert.Null(AppAutomation.NewChatStop(false, true, Press, "missing"));
        Assert.Equal(1, presses);
        Assert.Equal("failed", AppAutomation.NewChatStop(false, true, () => false, "missing")?.Status);
    }

    // NexusRelay#16: with the sidebar collapsed, a topic's chat row was never visible, so every wake of an existing
    // topic was deferred. The sidebar is opened once, and only a sidebar Relay opened is closed again.
    [Fact]
    public void A_hidden_topic_row_opens_the_collapsed_sidebar_once()
    {
        bool opened = false; int probes = 0, clicks = 0;
        Assert.True(AppAutomation.RevealRow(() => ++probes >= 3, () => ++clicks == 1, ref opened));
        Assert.True(opened); Assert.Equal(1, clicks);
        opened = false; clicks = 0;
        Assert.True(AppAutomation.RevealRow(() => true, () => ++clicks == 1, ref opened));
        Assert.False(opened); Assert.Equal(0, clicks);
        Assert.False(AppAutomation.RevealRow(() => false, () => ++clicks == 0, ref opened, 0));
        Assert.False(opened); Assert.Equal(1, clicks);
        Assert.False(AppAutomation.RevealRow(() => false, () => true, ref opened, 0));
        Assert.True(opened);
    }

    [Fact]
    public void Tidy_project_matching_ownership_folding_restart_and_app_guards()
    {
        var box = new RelayBox();
        var unfinished = box.Post("claude", "antigravity", "Await reply before archiving", "tidy-proof");
        box.SetTopicState(unfinished.Topic, "closed", new() { ["closed"] = true });
        double now = Reservations.Now();
        Assert.False(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, false, new(true, now - 20), now));
        box.MarkRead(unfinished); box.Post("antigravity", "claude", "Reply", unfinished.Topic, replyTo: unfinished.Id);
        Assert.True(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, false, new(true, now - 20), now));
        Assert.False(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, true, new(false, now - 20), now));
        Assert.True(AppAutomation.AntigravityTidyReady(box, unfinished.Topic, true, new(false, now - 7201), now));
        string temp = iso.Root;
        var configured = new JsonObject { ["project_id"] = "official-id", ["path"] = Path.Join(temp, "Documents"), ["label"] = "Documents" };
        var evidence = new JsonObject { ["count"] = 1, ["id"] = "official-id", ["path"] = Path.Join(temp, "Documents"), ["label"] = "Documents" };
        Assert.True(AppAutomation.ProjectMatches(evidence, configured));
        evidence["id"] = "other-id"; Assert.False(AppAutomation.ProjectMatches(evidence, configured));
        evidence["id"] = "official-id"; evidence["path"] = temp; Assert.False(AppAutomation.ProjectMatches(evidence, configured));
        evidence["path"] = configured["path"]!.ToString(); evidence["count"] = 2; Assert.False(AppAutomation.ProjectMatches(evidence, configured));
        box.SetState("codex-owned", new() { ["threads"] = new JsonObject { ["relay"] = new JsonObject { ["verified"] = true, ["workspace"] = temp }, ["child"] = new JsonObject { ["verified"] = true, ["workspace"] = temp }, ["parent"] = new JsonObject { ["verified"] = true, ["workspace"] = temp } } });
        Assert.True(CodexSpace.Owns(new("relay", "", temp, false, false), box));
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
        }
        Assert.NotNull(AppLifecycle.RestartGuard("codex", true, false, true, true));
        Assert.NotNull(AppLifecycle.RestartGuard("antigravity", false, false, true, true));
        Assert.NotNull(AppLifecycle.RestartGuard("antigravity", false, true, false, true));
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
    public void Codex_tidy_waits_for_the_debug_port_without_an_error()
    {
        // 24/11: Codex closed while a relay chat waited for archiving threw "Codex debug port unavailable" every 14 s,
        // a full stack trace each time (427 since 06/11). No port is an ordinary state: deferred, nothing on stderr.
        var box = iso.Box();
        string workspace = Path.Join(iso.Root, "Documents"); Directory.CreateDirectory(workspace);
        string log = Path.Join(iso.Root, "relay-chat.jsonl"); File.WriteAllText(log, "");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('relay-chat',{Sqlite.Q(log)},{Sqlite.Q(workspace)},0);");
        box.SetState("codex-owned", new() { ["threads"] = new JsonObject { ["relay-chat"] = new JsonObject { ["verified"] = true, ["topic"] = "tidy", ["workspace"] = workspace } } });
        Assert.Single(AppSessions.CodexChats(), c => !c.Archived && CodexSpace.Owns(c, box));
        var previous = Console.Error; var error = new StringWriter();
        Console.SetError(error);
        JsonObject result;
        try { result = AppAutomation.TidyCodex(box); } finally { Console.SetError(previous); }
        Assert.Equal("deferred", result["status"]?.ToString());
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
    public void A_new_Codex_chat_is_remembered_once_Codex_writes_its_row()
    {
        // 2026-12-01: the wake's new chat was looked up before Codex wrote its row, never remembered, and the topic's next
        // message was refused ("Stored topic chat has no verified ownership").
        var box = iso.Box();
        string workspace = CodexSpace.Configured()["path"]!.ToString(), db = Path.Join(iso.CodexHome, "state_5.sqlite");
        Sqlite.Run(db, "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);");
        var late = Task.Run(() => { Thread.Sleep(1500); Sqlite.Run(db, $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('fresh','x',{Sqlite.Q(workspace)},0);"); }, TestContext.Current.CancellationToken);
        bool remembered = CodexSpace.Remember("selftest", "fresh", box);
        late.Wait(TestContext.Current.CancellationToken);   // a failed write shows its own error, not a bare false
        Assert.True(remembered);
        Assert.True(box.State("codex-owned")?["threads"]?["fresh"]?["verified"]?.GetValue<bool>());
    }

    [Fact]
    public void A_fixture_write_waits_for_a_reader_instead_of_failing_busy()
    {
        // 13/12/2026: the test above failed once in CI after 10 s. Its late INSERT met one of Remember's polls holding the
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

    [Fact]
    public void Codex_label_index_scans_a_16_mb_language_file_in_under_a_second()
    {
        // 24/11: a minified language file made the backtracking pattern exceed its 2 s timeout.
        var source = new StringBuilder("export default {\"archive\":\"Archiver\",\"mode\":`Changer de mode {mode}`,");
        string filler = "\"k\":`" + new string('x', 400) + "\\`" + "`,\"open\":\"unterminated \\\"" + new string('y', 200) + ",";
        // Plus one template literal of 4 MB: the old form kept a backtracking position for each of its characters.
        string template = "\"long\":`" + string.Concat(Enumerable.Repeat("ab\\ncd ${x} ", 4 * 1024 * 1024 / 12)) + "`,";
        while (source.Length < 16 * 1024 * 1024 - template.Length - 2 * filler.Length) source.Append(filler);
        source.Append(template).Append("\"last\":\"Dernier\"}");
        string asar = ContractTests.Asar(Path.Join(iso.Root, "app.asar"), [("webview/assets/fr-FR-big.js", Encoding.UTF8.GetBytes(source.ToString()))]);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var index = NativeCards.CodexIndex(asar, "fr-FR");
        timer.Stop();
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1), $"{timer.Elapsed.TotalMilliseconds:0} ms");
        Assert.Equal("Archiver", index["archive"]?.ToString());
        Assert.Equal("Changer de mode {mode}", index["mode"]?.ToString());
        Assert.Equal("Dernier", index["last"]?.ToString());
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
    [Fact]
    public void Codex_label_index_reads_the_language_tables_of_webview_asar()
    {
        string resources = Path.Join(iso.Root, "codex-resources"); Directory.CreateDirectory(resources);
        ContractTests.Asar(Path.Join(resources, "app.asar"), [("native-menu-locales/fr-FR.json", Encoding.UTF8.GetBytes("""{"codex.command.newThread": "Nouveau chat"}"""))]);
        ContractTests.Asar(Path.Join(resources, "webview.asar"),
        [
            ("webview/assets/locales/keys.aa11.json.codex-gzip", Gzip("""["sidebarElectron.productMode.trigger","threadHeader.moreActions"]""")),
            ("webview/assets/locales/keys.bb22.json.codex-gzip", Gzip("""["other.key"]""")),
            ("webview/assets/locales/fr-FR.keys.aa11.0123abcd.json.codex-gzip", Gzip("""["Changer de mode, mode actuel : {mode}","Actions du chat"]""")),
            ("webview/assets/locales/de-DE.keys.aa11.4567cdef.json.codex-gzip", Gzip("""["Modus wechseln","Chat-Aktionen"]""")),
        ]);
        var index = NativeCards.CodexIndexOf(resources, "fr-FR");
        Assert.Equal("Changer de mode, mode actuel : {mode}", index["sidebarElectron.productMode.trigger"]?.ToString());
        Assert.Equal("Actions du chat", index["threadHeader.moreActions"]?.ToString());
        Assert.Equal("Nouveau chat", index["menu:codex.command.newThread"]?.ToString());
        Assert.Equal(3, index.Count);
        // The mode switch's real label is then kept as its template, which the MODE landmark recognises.
        var known = new NativeCards.Known(index.Select(kv => kv.Value!.ToString()));
        var mode = known.Mask(new JsonObject { ["role"] = "button", ["popup"] = "menu", ["aria"] = "Changer de mode, mode actuel : Codex", ["text"] = "Codex", ["path"] = new JsonArray("vue de départ") });
        var marks = NativeCards.LandmarkStatus("codex", [mode], new JsonObject { ["app_view"] = true, ["chat_open"] = false });
        Assert.Equal("vue de départ", marks["MODE"]?["path"]?.ToString());
        // A table whose key list is missing is an error, never a silent empty index.
        ContractTests.Asar(Path.Join(resources, "webview.asar"), [("webview/assets/locales/fr-FR.keys.cc33.0123abcd.json.codex-gzip", Gzip("""["x"]"""))]);
        Assert.Throws<IOException>(() => NativeCards.CodexIndexOf(resources, "fr-FR"));
    }

    // 13/12/2026 15:30: the survey of Codex 26.1209 started while Codex showed its Settings, whose sidebar replaces the
    // app's: NEW_CHAT and MODE (both in the app's sidebar) were reported gone, a false alert.
    [Fact]
    public void Sidebar_landmarks_are_unverifiable_not_gone_when_the_survey_starts_without_the_app_sidebar()
    {
        var settings = new JsonObject { ["role"] = "textbox", ["aria"] = "*", ["path"] = new JsonArray("vue de départ") };
        var marks = NativeCards.LandmarkStatus("codex", [settings], new JsonObject { ["app_view"] = false, ["chat_open"] = false });
        Assert.Contains(RelayPaths.Tr("Settings", "Paramètres"), marks["NEW_CHAT"]?["unverified"]?.ToString());
        Assert.Contains(RelayPaths.Tr("Settings", "Paramètres"), marks["MODE"]?["unverified"]?.ToString());
        // From the app's own view, a missing sidebar landmark is still reported missing.
        var app = NativeCards.LandmarkStatus("codex", [settings], new JsonObject { ["app_view"] = true, ["chat_open"] = false });
        Assert.True(app.ContainsKey("NEW_CHAT") && app["NEW_CHAT"] is null);
        var before = new JsonObject { ["version"] = "1", ["landmarks"] = new JsonObject { ["NEW_CHAT"] = new JsonObject { ["path"] = "vue de départ" }, ["MODE"] = new JsonObject { ["path"] = "vue de départ" } } };
        var after = new JsonObject { ["version"] = "2", ["landmarks"] = marks };
        Assert.DoesNotContain(NativeCards.Diff(before, after)["landmarks"]!.AsArray(), line => line!.ToString().Contains("GONE", StringComparison.Ordinal) || line.ToString().Contains("DISPARU", StringComparison.Ordinal));
        // A card made by an earlier survey format for the installed version is surveyed again once.
        JsonObject Card(int? format) { var card = new JsonObject { ["version"] = "26.1209", ["elements"] = new JsonArray(new JsonObject()), ["live"] = new JsonObject { ["status"] = "complet", ["view_restored"] = true } }; if (format is int f) card["format"] = f; return card; }
        Assert.False(NativeCards.Fresh(Card(null), "26.1209"));
        Assert.True(NativeCards.Fresh(Card(NativeCards.CardFormat), "26.1209"));
    }

    // Doplars (#16): Codex 26.1209 keeps one draft for every new chat ("draft-thread-identities-v1" holds a single
    // "new-conversation" thread). A wake that starts a new topic while Julien has typed text in a new chat waits before
    // any gesture; resuming a known topic, or a draft kept in an existing chat, does not hold the wake.
    [Fact]
    public void Only_a_new_topic_waits_for_julien_unsent_new_chat_draft()
    {
        string wake = AppAutomation.WakeText(["20261213T150000000-000001"]);
        Assert.True(AppAutomation.KeepsUserDraft(false, null, "Brouillon de Julien dans un autre projet"));
        Assert.True(AppAutomation.KeepsUserDraft(false, null, wake + " et Julien a ajouté ceci"));
        Assert.False(AppAutomation.KeepsUserDraft(false, null, wake));            // Relay's own leftover
        Assert.False(AppAutomation.KeepsUserDraft(false, null, "  \n "));          // the empty draft of a fresh Codex
        Assert.False(AppAutomation.KeepsUserDraft(false, "conv-1", "brouillon"));  // kept by Codex under that chat
        Assert.False(AppAutomation.KeepsUserDraft(true, null, "brouillon"));       // a known topic opens another chat
        Assert.False(AppAutomation.KeepsUserDraft(false, null, "Ctrl+N", settingsShown: true)); // a Settings field, no draft
    }

    // Codex left on Settings (or any view without the composer) still keeps its new-chat draft in its saved state: a new
    // topic's wake reads it before any gesture and waits while it holds Julien's text, or while its absence cannot be shown.
    [Fact]
    public void A_new_topic_waits_for_a_hidden_new_chat_draft_saved_by_codex()
    {
        string file = Path.Join(iso.Root, ".codex-global-state.json");
        (bool, string?) Stored(string atoms) { File.WriteAllText(file, "{\"electron-persisted-atom-state\":" + atoms + "}"); return AppAutomation.StoredNewChatDraft(file); }
        static string Doc(string text) => "{\"prompt\":{\"document\":{\"type\":\"doc\",\"attrs\":{},\"content\":[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":" + System.Text.Json.JsonSerializer.Serialize(text) + "}]}]},\"plainTextMode\":false},\"pullRequestChecks\":[]}";
        const string id = "client-new-thread:47e80813-024b-4d43-a685-e756b53ad9ed";
        string identities = "\"draft-thread-identities-v1\":{\"new-conversation\":\"" + id + "\"}";
        // Julien's hidden draft: held, with a clear reason.
        var hidden = Stored("{" + identities + ",\"composer-prompt-drafts-v2\":{\"" + id + "\":" + Doc("Texte que Julien n'a pas envoyé") + "}}");
        Assert.Equal((true, "Texte que Julien n'a pas envoyé"), hidden);
        Assert.Contains("unsent new-chat draft", AppAutomation.NewTopicHold(hidden));
        // No draft for the new-chat thread (drafts of existing chats are theirs), an empty one, or Relay's leftover: go on.
        Assert.Null(AppAutomation.NewTopicHold(Stored("{" + identities + ",\"composer-prompt-drafts-v2\":{\"local:019a\":" + Doc("brouillon d'un chat existant") + "}}")));
        Assert.Null(AppAutomation.NewTopicHold(Stored("{" + identities + ",\"composer-prompt-drafts-v2\":{\"" + id + "\":" + Doc("   ") + "}}")));
        Assert.Null(AppAutomation.NewTopicHold(Stored("{" + identities + ",\"composer-prompt-drafts-v2\":{\"" + id + "\":" + Doc(AppAutomation.WakeText(["20261213T150000000-000001"])) + "}}")));
        Assert.Null(AppAutomation.NewTopicHold(Stored("{\"composer-prompt-drafts-v2\":{}}")));                    // no new-chat thread yet
        // Absence not provable: no file, unreadable JSON, unknown shapes.
        File.Delete(file);
        Assert.NotNull(AppAutomation.NewTopicHold(AppAutomation.StoredNewChatDraft(file)));
        File.WriteAllText(file, "{not json");
        Assert.NotNull(AppAutomation.NewTopicHold(AppAutomation.StoredNewChatDraft(file)));
        Assert.NotNull(AppAutomation.NewTopicHold(Stored("null")));
        Assert.NotNull(AppAutomation.NewTopicHold(Stored("{\"draft-thread-identities-v1\":[]}")));
        Assert.NotNull(AppAutomation.NewTopicHold(Stored("{" + identities + ",\"composer-prompt-drafts-v2\":{\"" + id + "\":{\"text\":\"x\"}}}")));
    }

    // 13/12/2026 17:03: a wake 5 s after Relay restarted Codex found its sidebar list still loading and deferred with
    // "Topic chat is not visible". It now waits for the row while the list is still growing, bounded.
    [Fact]
    public void After_a_launch_the_wake_waits_for_the_sidebar_list_to_load_not_a_fixed_delay()
    {
        (bool Found, double At) Run(Func<double, string?> list, Func<double, bool> row)
        {
            double t = 0;
            bool found = AppAutomation.WaitForLoadedList(() => row(t), () => list(t), () => t, ms => t += ms / 1000.0);
            return (found, t);
        }
        // Empty for 6 s, then projects, then rows; the topic row appears at 9 s: found, though later than any 4 s wait.
        var loading = Run(t => t < 6 ? "0|0" : t < 7.5 ? "3|0" : "3|5", t => t >= 9);
        Assert.True(loading.Found); Assert.InRange(loading.At, 9, 9.5);
        // A loaded list without the row: stops 2 s after the list stopped changing, not after the bound.
        var absent = Run(t => t < 1 ? "0|0" : "3|5", _ => false);
        Assert.False(absent.Found); Assert.InRange(absent.At, 3, 3.5);
        // A list that never shows anything: bounded at 30 s.
        var never = Run(_ => "0|0", _ => false);
        Assert.False(never.Found); Assert.InRange(never.At, 30, 30.5);
        // Already shown: no wait at all.
        Assert.Equal((true, 0.0), Run(_ => "3|5", _ => true));
    }

    // 13/12/2026 17:22: Codex rested on its Settings, which replace the app's sidebar; every wake of a known topic said
    // "Topic chat is not visible" in 50 ms. A wake leaves Settings by their back button and reopens them from the
    // application menu, in every language Codex ships.
    [Fact]
    public void Codex_settings_are_left_and_reopened_by_labels_known_in_every_language()
    {
        string table = Path.Join(Paths.Repo(), "native", CodexLabels.FileName);
        var loaded = CodexLabels.Load(table);
        Assert.Contains("Retour à l’application", loaded["settingsBack"]!.AsArray().Select(n => n!.ToString()));
        Assert.Contains("Back to app", loaded["settingsBack"]!.AsArray().Select(n => n!.ToString()));
        Assert.Contains("Paramètres", loaded["openSettings"]!.AsArray().Select(n => n!.ToString()));
        Assert.Contains("Settings…", loaded["openSettingsMenu"]!.AsArray().Select(n => n!.ToString()));
        Assert.True(loaded["settingsBack"]!.AsArray().Count > 50);
        // Never "Back to ChatGPT", which leaves Codex for ChatGPT.
        Assert.DoesNotContain("Retour à ChatGPT", loaded["settingsBack"]!.AsArray().Select(n => n!.ToString()));
        foreach (string key in new[] { "settingsBack", "openSettings", "openSettingsMenu", "clearProject", "pinSidebar" })
            Assert.True(CodexLabels.BuiltIn()[key] is JsonArray { Count: > 0 }, key);
    }

    // 13/12/2026 17:33: Codex's updater restarted it without the debugging port and without any visible window; the
    // relay asked only visible windows to close, so it never got its port back. A windowless Codex is asked to close
    // (session-end, as its update does) only when no turn runs and its saved state proves no unsent draft.
    [Fact]
    public void A_windowless_codex_is_asked_to_close_only_when_nothing_of_julien_can_be_lost()
    {
        var none = (true, (string?)null);
        Assert.Null(AppLifecycle.HiddenCloseGuard(2, false, none));
        Assert.Contains("working", AppLifecycle.HiddenCloseGuard(2, true, none));
        Assert.Contains("unsent new-chat draft", AppLifecycle.HiddenCloseGuard(2, false, (true, "texte")));
        Assert.Contains("cannot be read", AppLifecycle.HiddenCloseGuard(2, false, (false, null)));
        Assert.Contains("nothing forced", AppLifecycle.HiddenCloseGuard(0, false, none));
    }

    [Fact]
    public void A_label_scan_timeout_defers_the_map_and_keeps_health_ok()
    {
        // 24/11 09:42: the uncaught RegexMatchTimeoutException failed the tidy-up worker and /health answered 503.
        var box = iso.Box(); int surveys = 0;
        void Refresh() => NativeCards.RefreshDue(box, null, _ => Environment.ProcessPath, (_, _) => { surveys++; throw new System.Text.RegularExpressions.RegexMatchTimeoutException("x", "y", TimeSpan.FromSeconds(2)); });
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "isolated test adapter"), Refresh);
        runtime.Start();
        Assert.True(AppTransport.Wait(() => box.State("native-cards-check") is JsonObject state && state.Count == 1, 20));
        Assert.True(surveys >= 1);
        Assert.True(AppTransport.Wait(() => runtime.HealthResponse()["status"]?.ToString() == "ok", 10), runtime.HealthResponse().ToJsonString());
    }

    [Fact]
    public void Codex_quota_behind_the_router_is_the_pooled_one()
    {
        var now = DateTimeOffset.Parse("2026-11-02T20:30:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var summary = JsonNode.Parse("""{"primaryWindow":{"remainingPercent":50.0,"resetAt":"2026-11-02T23:36:42Z","windowMinutes":300},"secondaryWindow":{"remainingPercent":2.5,"resetAt":"2026-11-01T06:41:37Z","windowMinutes":10080}}""");
        var usage = CodexRouter.UsageFromSummary(summary, now)!;
        Assert.Equal(50.0, usage["windows"]!["primary"]!["used_pct"]!.GetValue<double>());
        Assert.True(usage["windows"]!["primary"]!["current"]!.GetValue<bool>());
        Assert.False(usage["windows"]!["secondary"]!["current"]!.GetValue<bool>()); // window already reset: not counted
        Assert.Null(CodexRouter.UsageFromSummary(JsonNode.Parse("""{"cost":{}}"""), now));
    }
}
