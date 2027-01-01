using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>
/// Codex is reached only through its official app server (1.20.0): JSON-RPC lines over standard input and output. These
/// tests drive the relay's client and its wake against an in-process stand-in for <c>codex app-server</c>.
/// </summary>
public sealed class CodexAppServerTests : IDisposable
{
    private readonly Isolation iso = new();
    private readonly FakeAppServer fake = new();
    public CodexAppServerTests() => AppAutomation.CodexServerFactory = () => fake.Connect();
    public void Dispose()
    {
        AppAutomation.StopIdleCodex(double.MaxValue);
        AppAutomation.CodexServerFactory = null;
        fake.Dispose();
        iso.Dispose();
    }

    /// <summary>A stand-in app server: answers the relay's requests, records them, and can ask or notify the client.</summary>
    internal sealed class FakeAppServer : IDisposable
    {
        public readonly ConcurrentQueue<JsonObject> Requests = new();
        public readonly ConcurrentDictionary<string, JsonObject> Answers = new();
        private StreamWriter? toClient;
        private int threads, turns;
        public Func<string, JsonObject, JsonObject?>? Handler;
        public CodexAppServer Connect()
        {
            var clientToServer = new Pipe(); var serverToClient = new Pipe();
            var writer = new StreamWriter(clientToServer.Writer.AsStream(), new UTF8Encoding(false)) { NewLine = "\n" };
            toClient = new StreamWriter(serverToClient.Writer.AsStream(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
            var reader = new StreamReader(clientToServer.Reader.AsStream(), Encoding.UTF8);
            var server = new CodexAppServer(writer, new StreamReader(serverToClient.Reader.AsStream(), Encoding.UTF8), engine: "fake");
            new Thread(() => Serve(reader)) { IsBackground = true }.Start();
            server.Initialize();
            return server;
        }
        private void Serve(StreamReader reader)
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var message = JsonNode.Parse(line)!.AsObject();
                if (message["method"] is null) { Answers[message["id"]!.ToString()] = message; continue; } // the client's answer to a request of ours
                Requests.Enqueue(message);
                if (message["id"] is not JsonNode id) continue;
                string method = message["method"]!.ToString();
                var parameters = message["params"] as JsonObject ?? new();
                JsonObject? result = Handler?.Invoke(method, parameters) ?? method switch
                {
                    "initialize" => new() { ["userAgent"] = "fake" },
                    "thread/start" => new() { ["thread"] = new JsonObject { ["id"] = $"thread-{Interlocked.Increment(ref threads)}", ["cwd"] = parameters["cwd"]?.DeepClone() } },
                    "thread/resume" => new() { ["thread"] = new JsonObject { ["id"] = parameters["threadId"]?.DeepClone() } },
                    "turn/start" => new() { ["turn"] = new JsonObject { ["id"] = $"turn-{Interlocked.Increment(ref turns)}", ["status"] = "inProgress" } },
                    "thread/archive" => new(),
                    "thread/name/set" => new(),
                    _ => null,
                };
                if (result?["__silent"] is not null) continue;
                if (result?["__error"] is JsonNode refusal) { Send(new JsonObject { ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = -32000, ["message"] = refusal.ToString() } }); continue; }
                Send(result is null
                    ? new JsonObject { ["id"] = id.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "unknown " + method } }
                    : new JsonObject { ["id"] = id.DeepClone(), ["result"] = result });
            }
        }
        public void Send(JsonObject message) { lock (this) toClient!.WriteLine(message.ToJsonString()); }
        public List<JsonObject> Calls(string method) => Requests.Where(r => r["method"]?.ToString() == method).ToList();
        public void Dispose() { try { toClient?.Dispose(); } catch (IOException) { } }
    }

    [Fact]
    public void Requests_get_their_result_errors_and_questions_are_answered_without_anyone()
    {
        using var server = fake.Connect();
        var notified = new ConcurrentQueue<string>();
        server.Notified += (method, _) => notified.Enqueue(method);
        Assert.Equal("thread-1", server.Request("thread/start", new() { ["cwd"] = iso.Root })["thread"]?["id"]?.ToString());
        var refused = Assert.Throws<RelayError>(() => server.Request("model/list", new()));
        Assert.Contains("unknown model/list", refused.Message);
        // Nobody answers a relay wake: an approval is declined, a question gets no answer, an unknown request an error.
        fake.Send(new JsonObject { ["id"] = "ask-1", ["method"] = "item/commandExecution/requestApproval", ["params"] = new JsonObject { ["command"] = "rm" } });
        fake.Send(new JsonObject { ["id"] = "ask-2", ["method"] = "item/tool/requestUserInput", ["params"] = new JsonObject() });
        fake.Send(new JsonObject { ["id"] = "ask-3", ["method"] = "attestation/generate", ["params"] = new JsonObject() });
        fake.Send(new JsonObject { ["method"] = "turn/started", ["params"] = new JsonObject { ["threadId"] = "thread-1" } });
        Assert.True(AppTransport.Wait(() => fake.Answers.Count == 3 && notified.Contains("turn/started"), 5));
        Assert.Equal("decline", fake.Answers["ask-1"]["result"]?["decision"]?.ToString());
        Assert.Empty(fake.Answers["ask-2"]["result"]!["answers"]!.AsObject());
        Assert.NotNull(fake.Answers["ask-3"]["error"]);
        Assert.Equal("nexus_relay", fake.Calls("initialize")[0]["params"]?["clientInfo"]?["name"]?.ToString());
    }

    [Fact]
    public void A_thread_let_go_is_used_again_only_once_the_engine_closed_it()
    {
        // 30/12/2026, the installed engine: an entry queued between the answer to thread/unsubscribe and thread/closed was never
        // answered, and that thread's queue was dead until the server restarted.
        fake.Handler = (method, _) => method == "thread/unsubscribe" ? new() { ["status"] = "unsubscribed" } : method == "thread/queue/list" ? new() { ["data"] = new JsonArray() } : null;
        using var server = fake.Connect();
        var next = Task.Run(() => { server.Unsubscribe("t-1"); server.Request("thread/queue/list", new() { ["threadId"] = "t-1" }); }, TestContext.Current.CancellationToken);
        void Closed(string thread) => fake.Send(new JsonObject { ["method"] = "thread/closed", ["params"] = new JsonObject { ["threadId"] = thread } });
        Assert.True(AppTransport.Wait(() => fake.Calls("thread/unsubscribe").Count == 1, 5));
        Closed("t-2"); Thread.Sleep(300);
        Assert.Empty(fake.Calls("thread/queue/list"));   // another thread closed
        Closed("t-1");
        Assert.True(next.Wait(5000, TestContext.Current.CancellationToken));
        Assert.Single(fake.Calls("thread/queue/list"));

        // Not held any more: nothing to wait for.
        fake.Handler = (method, _) => method == "thread/unsubscribe" ? new() { ["status"] = "notLoaded" } : null;
        var clock = System.Diagnostics.Stopwatch.StartNew(); server.Unsubscribe("t-1");
        Assert.True(clock.ElapsedMilliseconds < 3000);
    }

    [Fact]
    public void A_stopped_server_fails_its_pending_request_instead_of_hanging()
    {
        fake.Handler = (method, _) => method == "turn/start" ? new JsonObject { ["__silent"] = true } : null;
        var server = fake.Connect();
        var pending = Task.Run(() => Assert.Throws<RelayError>(() => server.Request("turn/start", new() { ["threadId"] = "t" }, TimeSpan.FromSeconds(30))), TestContext.Current.CancellationToken);
        Thread.Sleep(200);
        fake.Dispose();
        Assert.True(pending.Wait(5000, TestContext.Current.CancellationToken), "A request must end when the server stops");
        Assert.Contains("stopped", pending.Result.Message);
        Assert.False(server.Alive);
        server.Dispose();
    }

    [Fact]
    public void A_wake_starts_a_thread_in_the_relay_space_then_resumes_it_once_its_turn_ended()
    {
        var box = iso.Box();
        string workspace = CodexSpace.Configured()["path"]!.ToString();
        var first = box.Post("claude", "codex", "First", "app-server");
        bool submitted = false;
        var started = AppAutomation.WakeCodex(box, [first], () => submitted = true);
        Assert.Equal("started", started["status"]?.ToString());
        Assert.Equal("app-server", started["via"]?.ToString());
        Assert.Equal("thread-1", started["conversation"]?.ToString());
        Assert.True(submitted);
        Assert.Equal(workspace, fake.Calls("thread/start")[0]["params"]?["cwd"]?.ToString());
        var turn = fake.Calls("turn/start")[0]["params"]!;
        Assert.Equal("thread-1", turn["threadId"]?.ToString());
        Assert.Equal(AppAutomation.WakeText([first.Id]), turn["input"]?[0]?["text"]?.ToString());
        // The relay created the thread: that is its proof of ownership, recorded at once.
        Assert.Equal("relay-app-server-thread", box.State("codex-owned")?["threads"]?["thread-1"]?["origin"]?.ToString());
        Assert.Equal("thread-1", box.TopicState("app-server", "codex")?["conversation"]?.ToString());

        // Its turn still runs in the relay's server: the next message waits, nothing doubled.
        var second = box.Post("claude", "codex", "Second", "app-server");
        Assert.Equal("deferred", AppAutomation.WakeCodex(box, [second])["status"]?.ToString());
        Assert.Single(fake.Calls("turn/start"));

        // Codex writes the thread's row and journal; the turn completes: the topic's chat is resumed.
        string journal = Path.Join(iso.Root, "rollout-thread-1.jsonl");
        File.WriteAllText(journal, "{\"timestamp\":\"2026-12-16T10:00:00.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n{\"timestamp\":\"2026-12-16T10:00:03.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\"}}\n");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('thread-1',{Sqlite.Q(journal)},{Sqlite.Q(@"\\?\" + workspace)},0);");
        fake.Send(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "thread-1", ["turn"] = new JsonObject { ["id"] = "turn-1", ["status"] = "completed" } } });
        Assert.True(AppTransport.Wait(() => !AppAutomation.CodexTurnRunning("thread-1"), 5));
        var resumed = AppAutomation.WakeCodex(box, [second]);
        Assert.Equal("started", resumed["status"]?.ToString());
        Assert.Equal("thread-1", resumed["conversation"]?.ToString());
        Assert.Equal("thread-1", fake.Calls("thread/resume")[0]["params"]?["threadId"]?.ToString());
        Assert.Single(fake.Calls("thread/start"));
        Assert.Equal(2, fake.Calls("turn/start").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // Codex's journal says the end a little later
    public void A_follow_up_goes_as_soon_as_the_turn_it_waited_for_has_ended(bool journalReady)
    {
        var box = iso.Box();
        iso.Set("NEXUS_RELAY_HOST", "all");
        string workspace = CodexSpace.Configured()["path"]!.ToString(), journal = Path.Join(iso.Root, "follow-up.jsonl");
        Assert.Equal("started", AppAutomation.WakeCodex(box, [box.Post("claude", "codex", "First", "follow-up")])["status"]?.ToString());
        void Journal(bool ended) => File.WriteAllText(journal, "{\"timestamp\":\"" + Reservations.Iso(Reservations.Now()) + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n" + (ended ? "{\"timestamp\":\"" + Reservations.Iso(Reservations.Now()) + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\"}}\n" : ""));
        Journal(ended: false);
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('thread-1',{Sqlite.Q(journal)},{Sqlite.Q(@"\\?\" + workspace)},0);");
        using var runtime = new RelayRuntime(box);
        Assert.True(runtime.Ring(box.Post("claude", "codex", "Follow-up", "follow-up")));
        JsonObject? wake = null;
        Assert.True(AppTransport.Wait(() => (wake = runtime.Step("codex")) is not null, 10));
        Assert.Equal(("deferred", "Topic chat is still working"), (wake!["status"]?.ToString(), wake["reason"]?.ToString()));
        // As after many tries; another topic's hold, of another cause, is not this turn's business.
        var state = (JsonObject)box.State("wake-codex")!.DeepClone();
        foreach (var (_, hold) in state["holds"]!.AsObject()) hold!["streak"] = 9;
        state["holds"]!["elsewhere"] = new JsonObject { ["status"] = "failed", ["streak"] = 9, ["tried"] = Reservations.Now(), ["reason"] = "broken" };
        box.SetState("wake-codex", state);
        Assert.Null(runtime.Step("codex"));   // the turn still runs: the growing wait holds

        void Ended(string thread, string turn) => fake.Send(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = thread, ["turn"] = new JsonObject { ["id"] = turn, ["status"] = "completed" } } });
        Ended("sub-agent", "turn-x"); Thread.Sleep(200);
        Assert.Null(runtime.Step("codex"));
        Journal(ended: journalReady);
        Ended("thread-1", "turn-1");
        Assert.True(AppTransport.Wait(() => AppAutomation.CodexTurnEndedSince("thread-1", 0), 5));
        Thread.Sleep(50);   // a step running at that very moment would try once more at the next one
        Assert.True(AppTransport.Wait(() => (wake = runtime.Step("codex")) is not null, 3), "the follow-up did not go at the end of the turn");
        Assert.Equal(journalReady ? "started" : "deferred", wake!["status"]?.ToString());
        Assert.Equal(9, wake["holds"]!["elsewhere"]!["streak"]!.GetValue<int>());
        if (journalReady) return;
        Assert.Equal(1, wake["streak"]!.GetValue<int>());   // 20 s, not five minutes
        Assert.Null(runtime.Step("codex"));                 // and not at every step
    }

    [Fact]
    public void A_refused_turn_is_uncertain_only_once_submitted_and_the_idle_server_stops()
    {
        var box = iso.Box();
        fake.Handler = (method, _) => method == "thread/start" ? new JsonObject { ["__error"] = "refused" } : null;
        var message = box.Post("claude", "codex", "Refused", "app-server-refused");
        var failed = AppAutomation.WakeCodex(box, [message]);
        Assert.Equal("failed", failed["status"]?.ToString());
        Assert.Contains("thread/start", failed["reason"]?.ToString());
        Assert.Empty(fake.Calls("turn/start"));
        // No turn running: the server stops after its idle delay, not before, and never under a wake that is using it.
        Assert.False(AppAutomation.StopIdleCodex(Reservations.Now()));
        Assert.True(AppTransport.Locks["codex"].Wait(0, TestContext.Current.CancellationToken));
        try { Assert.False(AppAutomation.StopIdleCodex(double.MaxValue)); }
        finally { AppTransport.Locks["codex"].Release(); }
        Assert.True(AppAutomation.StopIdleCodex(Reservations.Now() + AppAutomation.CodexIdleSeconds + 1));
        Assert.False(AppAutomation.CodexLink()["running"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // the turn ends before the relay has noted it
    public void A_failed_turn_closes_its_request_with_codex_own_reason_and_is_not_repeated(bool atOnce)
    {
        // 21/12/2026: a turn refused for want of an account was reported as started, repeated twice, then lost as
        // "Unread after three wakes": Codex's reason appeared nowhere.
        void Fail() => fake.Send(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "thread-1", ["turn"] = new JsonObject { ["id"] = "turn-1", ["status"] = "failed", ["error"] = new JsonObject { ["message"] = "Not signed in" } } } });
        if (atOnce) fake.Handler = (method, _) => { if (method == "turn/start") Fail(); return null; };
        var box = iso.Box();
        iso.Set("NEXUS_RELAY_HOST", "all");
        using var runtime = new RelayRuntime(box);
        var message = box.Post("claude", "codex", "Question", "app-server-failed");
        Assert.True(runtime.Ring(message));
        JsonObject? wake = null;
        Assert.True(AppTransport.Wait(() => (wake = runtime.Step("codex")) is not null, 10));
        Assert.Equal("started", wake!["status"]?.ToString());
        if (!atOnce) Fail();
        Assert.True(AppTransport.Wait(() => { runtime.Step("codex"); return McpServer.HaltedReason(box, message) is not null; }, 10));
        Assert.Contains("Not signed in", McpServer.StateOf(box, message));
        Assert.Contains("Not signed in", McpServer.GivenUpReason(box, message));
        Assert.Null(box.TopicState("app-server-failed", "codex")?["conversation"]);   // the next request opens another chat
        box.SetRingState(message.Id, With(box.RingState(message.Id)!, "recheck_at", 0));
        Assert.Null(runtime.Step("codex"));
        Assert.Single(fake.Calls("turn/start"));
    }

    [Fact]
    public void A_failed_turn_leaves_an_answer_to_be_brought_again_in_the_same_chat_then_says_why()
    {
        var box = iso.Box();
        iso.Set("NEXUS_RELAY_HOST", "all");
        using var runtime = new RelayRuntime(box);
        var ask = box.Post("codex", "claude", "Question", "app-server-answer");
        var answer = box.Post("claude", "codex", "Réponse", "app-server-answer", replyTo: ask.Id);
        Assert.True(runtime.Ring(answer));
        for (int turn = 1; turn <= 3; turn++)
        {
            Assert.True(AppTransport.Wait(() => runtime.Step("codex") is not null, 10));
            fake.Send(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "thread-1", ["turn"] = new JsonObject { ["id"] = $"turn-{turn}", ["status"] = "failed", ["error"] = new JsonObject { ["message"] = "Not signed in" } } } });
            Assert.True(AppTransport.Wait(() => { runtime.Step("codex"); return box.RingState(answer.Id)?["failure"] is not null; }, 10));
            Assert.Null(McpServer.HaltedReason(box, answer));
            Assert.NotNull(box.TopicState("app-server-answer", "codex")?["conversation"]);
            box.SetRingState(answer.Id, With(box.RingState(answer.Id)!, "recheck_at", 0));
        }
        Assert.Null(runtime.Step("codex"));
        Assert.Equal(3, fake.Calls("turn/start").Count);
        Assert.False(box.IsRead(answer));
        Assert.Contains("Not signed in", box.RingState(answer.Id)?["incident"]?.ToString());
    }

    [Fact]
    public void A_failed_turn_that_brought_a_request_and_an_answer_keeps_the_chat_for_the_answer()
    {
        var box = iso.Box();
        iso.Set("NEXUS_RELAY_HOST", "all");
        using var runtime = new RelayRuntime(box);
        var ask = box.Post("codex", "claude", "Question", "app-server-both");
        var answer = box.Post("claude", "codex", "Réponse", "app-server-both", replyTo: ask.Id);
        var request = box.Post("claude", "codex", "Demande", "app-server-both");
        Assert.True(runtime.Ring(answer)); Assert.True(runtime.Ring(request));
        Thread.Sleep(2100);
        Assert.Equal("started", runtime.Step("codex")?["status"]?.ToString());
        fake.Send(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "thread-1", ["turn"] = new JsonObject { ["id"] = "turn-1", ["status"] = "failed" } } });
        Assert.True(AppTransport.Wait(() => { runtime.Step("codex"); return McpServer.HaltedReason(box, request) is not null; }, 10));
        Assert.Null(McpServer.HaltedReason(box, answer));
        Assert.Equal("thread-1", box.TopicState("app-server-both", "codex")?["conversation"]?.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_turn_cut_while_bringing_an_answer_does_not_block_its_topic(bool read)
    {
        var box = iso.Box();
        iso.Set("NEXUS_RELAY_HOST", "all");
        const string topic = "app-server-cut";
        string workspace = CodexSpace.Configured()["path"]!.ToString(), journal = Path.Join(iso.Root, "cut.jsonl");
        Directory.CreateDirectory(iso.CodexHome);
        void Turn(double ago) => File.WriteAllText(journal, "{\"timestamp\":\"" + Reservations.Iso(Reservations.Now() - ago) + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n");
        Turn(60);
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('chat-cut',{Sqlite.Q(journal)},{Sqlite.Q(workspace)},0);");
        box.SetState("codex-owned", new() { ["threads"] = new JsonObject { ["chat-cut"] = new JsonObject { ["verified"] = true, ["topic"] = topic, ["workspace"] = workspace } } });
        box.SetTopicState(topic, "codex", new() { ["conversation"] = "chat-cut" });
        var ask = box.Post("codex", "claude", "Question", topic);
        var answer = box.Post("claude", "codex", "Réponse", topic, replyTo: ask.Id);
        box.Event(answer.Id, "réveil", new() { ["status"] = "started", ["conversation"] = "chat-cut", ["tried_at"] = Reservations.Now() - 61 });
        if (read) box.MarkRead(answer);
        var request = box.Post("claude", "codex", "Demande", topic);
        using var runtime = new RelayRuntime(box);
        runtime.Housekeep();
        Assert.Equal("chat-cut", box.TopicState(topic, "codex")?["conversation"]?.ToString());   // it may still be working
        Turn(1500);
        runtime.Housekeep();
        Assert.Null(McpServer.HaltedReason(box, answer));
        Assert.True(runtime.Ring(request));
        Thread.Sleep(2100);
        Assert.Equal("started", runtime.Step("codex")?["status"]?.ToString());
        Assert.Equal("thread-1", box.TopicState(topic, "codex")?["conversation"]?.ToString());
    }

    [Fact]
    public void A_turn_that_stops_talking_is_interrupted_and_frees_its_topic()
    {
        var box = iso.Box();
        iso.Set("NEXUS_RELAY_HOST", "all");
        var message = box.Post("claude", "codex", "Question", "app-server-silent");
        fake.Handler = (method, _) => method == "turn/interrupt" ? new JsonObject() : null;
        Assert.Equal("started", AppAutomation.WakeCodex(box, [message])["status"]?.ToString());
        double now = RelayClock.Awake();   // a night's sleep does not count
        Assert.Equal(0, AppAutomation.InterruptSilentTurns(now + AppAutomation.SilentTurnSeconds - 60));
        // A command that prints nothing is waited for longer.
        void Item(string method) => fake.Send(new JsonObject { ["method"] = method, ["params"] = new JsonObject { ["threadId"] = "thread-1", ["item"] = new JsonObject { ["id"] = "item-1", ["type"] = "commandExecution" } } });
        Item("item/started");
        Assert.True(AppTransport.Wait(() => AppAutomation.InterruptSilentTurns(now + AppAutomation.SilentTurnSeconds - 1) == 0, 1));
        Thread.Sleep(300);
        Assert.Equal(0, AppAutomation.InterruptSilentTurns(now + AppAutomation.SilentTurnSeconds + 60));
        Item("item/completed");
        Thread.Sleep(300);
        Assert.True(AppAutomation.CodexTurnRunning("thread-1"));
        Assert.Equal(1, AppAutomation.InterruptSilentTurns(now + AppAutomation.SilentTurnSeconds + 60));
        Assert.Equal("turn-1", fake.Calls("turn/interrupt").Single()["params"]?["turnId"]?.ToString());
        Assert.False(AppAutomation.CodexTurnRunning("thread-1"));
        Assert.Contains("silent", AppAutomation.TakeFailedCodexTurns().Single().Reason);
        Assert.True(AppAutomation.StopIdleCodex(Reservations.Now() + AppAutomation.CodexIdleSeconds + 1));
    }
    private static JsonObject With(JsonObject source, string key, JsonNode value) { var copy = (JsonObject)source.DeepClone(); copy[key] = value; return copy; }

    [Fact]
    public void Only_the_codex_engine_of_the_store_package_is_trusted()
    {
        string apps = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        Assert.True(CodexAppServer.Trusted(Path.Join(apps, @"OpenAI.Codex_26.1212.4238.0_x64__2p2nqsd0c76g0\app\resources\codex.exe")));
        Assert.False(CodexAppServer.Trusted(Path.Join(apps, @"Evil.Codex_1.0.0.0_x64__x\app\resources\codex.exe")));
        Assert.False(CodexAppServer.Trusted(Path.Join(apps, @"OpenAI.Codex_26.1212.4238.0_x64__2p2nqsd0c76g0\app\resources\..\..\..\Evil\codex.exe")));
        Assert.False(CodexAppServer.Trusted(Path.Join(iso.Root, @"app\resources\codex.exe")));
        Assert.True(CodexAppServer.PackageVersion("OpenAI.Codex_26.1212.4238.0_x64__2p2nqsd0c76g0") > CodexAppServer.PackageVersion("OpenAI.Codex_26.1209.100.0_x64__2p2nqsd0c76g0"));
        Assert.Null(CodexAppServer.FindEngine()); // the tests never reach the real engine
    }
}
