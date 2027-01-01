using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>
/// An answer goes back to the conversation that asked, once, or stays unread and visible: never to another one.
/// Stand-ins only: an in-process Codex app server with a queue, Antigravity's API and agentapi, Claude's hooks.
/// </summary>
public sealed class AnswerReturnTests : IDisposable
{
    private const string A = "0f3c2b1a-1111-4222-8333-00000000000a", B = "0f3c2b1a-1111-4222-8333-00000000000b";
    private readonly Isolation iso = new();
    private readonly CodexAppServerTests.FakeAppServer codex = new();
    private readonly RelayBox box;
    private readonly string folder;
    /// <summary>Codex's own durable queue: conversation → entries.</summary>
    private readonly ConcurrentDictionary<string, List<(string Id, string Text)>> queue = new();
    private string? refusal;   // what the engine says to thread/queue/*
    private bool cut;   // the engine stops just after it queued something, before it says so
    private int entries;

    public AnswerReturnTests()
    {
        iso.Set("NEXUS_RELAY_CLAUDE_SESSIONS", Path.Join(iso.Root, "claude", "sessions")); iso.Set("NEXUS_RELAY_CLAUDE_PROJECT", Path.Join(iso.Root, "claude-projet"));
        iso.Set("NEXUS_RELAY_HOST", "all"); iso.Set("NEXUS_RELAY_LANG", "en"); iso.Set("CLAUDE_PROJECT_DIR", null);
        iso.Set("ANTIGRAVITY_LS_ADDRESS", null); iso.Set("ANTIGRAVITY_CSRF_TOKEN", null); iso.Set("NEXUS_RELAY_ANTIGRAVITY_RETURN", "1");
        box = new RelayBox(); folder = Directory.CreateDirectory(Path.Join(iso.Root, "projet")).FullName;
        codex.Handler = (method, p) =>
        {
            if (!method.StartsWith("thread/queue/", StringComparison.Ordinal)) return method == "thread/unsubscribe" ? new() : null;
            if (refusal is not null) return new() { ["__error"] = refusal };
            var waiting = queue.GetOrAdd(p["threadId"]!.ToString(), _ => []);
            string text = p["input"]?[0]?["text"]?.ToString() ?? "", id = p["queuedSubmissionId"]?.ToString() ?? "";
            JsonObject answer = new();
            lock (waiting)
                switch (method)
                {
                    case "thread/queue/add": waiting.Add(($"entry-{++entries}", text)); answer["queuedSubmission"] = Entry(waiting[^1]); break;
                    case "thread/queue/list": answer["data"] = new JsonArray(waiting.Select(e => (JsonNode)Entry(e)).ToArray()); break;
                    case "thread/queue/delete": answer["deleted"] = waiting.RemoveAll(e => e.Id == id) > 0; break;
                    case "thread/queue/update":
                        int at = waiting.FindIndex(e => e.Id == id);
                        if (at < 0) return new() { ["__error"] = "queued submission not found: " + id };
                        waiting[at] = (id, text); answer["queuedSubmission"] = Entry(waiting[at]); break;
                    default: return new() { ["__error"] = "unknown " + method };
                }
            if (!cut || method != "thread/queue/add") return answer;
            cut = false; codex.Dispose(); return new() { ["__silent"] = true };
        };
        AppAutomation.CodexServerFactory = () => codex.Connect();
    }
    private static JsonObject Entry((string Id, string Text) e) => new() { ["id"] = e.Id, ["clientUserMessageId"] = "c", ["input"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = e.Text }) };
    public void Dispose()
    {
        // Whatever the case: the relay never resumes the user's conversation, starts a turn there nor starts its queue.
        var driven = codex.Requests.Where(r => r["method"]!.ToString() is "thread/resume" or "thread/queue/start" or "turn/start" && r["params"]?["threadId"]?.ToString().StartsWith("t-", StringComparison.Ordinal) == true).ToList();
        AppAutomation.StopIdleCodex(double.MaxValue); AppAutomation.CodexServerFactory = null;
        codex.Dispose(); iso.Dispose();
        Assert.Empty(driven);
    }

    // --- Stand-in conversations

    private static string At(double ago) => DateTimeOffset.UtcNow.AddSeconds(-ago).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
    private string JournalOf(string id) => Path.Join(iso.Root, $"rollout-{id}.jsonl");
    private void Turn(string id, string kind, double ago = 1, string? reason = null)
    {
        var payload = new JsonObject { ["type"] = kind }; if (reason is not null) payload["reason"] = reason;
        File.AppendAllText(JournalOf(id), new JsonObject { ["timestamp"] = At(ago), ["type"] = "event_msg", ["payload"] = payload }.ToJsonString() + "\n");
    }
    /// <summary>A Codex conversation of the user, its last turn over unless told otherwise.</summary>
    private string Codex(string id, bool ended = true, bool archived = false)
    {
        Directory.CreateDirectory(iso.CodexHome); File.Delete(JournalOf(id)); Turn(id, "task_started", 5); if (ended) Turn(id, "task_complete", 4);
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE IF NOT EXISTS threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE IF NOT EXISTS thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"DELETE FROM threads WHERE id={Sqlite.Q(id)}; INSERT INTO threads(id,rollout_path,cwd,archived) VALUES({Sqlite.Q(id)},{Sqlite.Q(JournalOf(id))},{Sqlite.Q(folder)},{(archived ? 1 : 0)});");
        return id;
    }
    /// <summary>The program that holds the conversation starts its next queued message, as the Codex app does.</summary>
    private string? Starts(string id)
    {
        var waiting = queue.GetValueOrDefault(id); if (waiting is null || waiting.Count == 0) return null;
        string text = waiting[0].Text; waiting.RemoveAt(0);
        Turn(id, "task_started", 0);
        File.AppendAllText(JournalOf(id), new JsonObject { ["timestamp"] = At(0), ["type"] = "response_item", ["payload"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = text }) } }.ToJsonString().Replace("\\u0022", "\\\"", StringComparison.Ordinal) + "\n");
        return text;
    }
    private int calls;
    private JsonObject From(string agent, string conversation)
    {
        if (agent == "codex") return new() { ["threadId"] = conversation, ["sessionId"] = conversation };
        if (agent == "antigravity") return new() { [ProjectFolder.AntigravityConversation] = conversation };
        string id = $"toolu_{++calls}"; ToolCaller.Remember(box, id, conversation);
        return new() { [ToolCaller.MetaKey] = id };
    }
    private static JsonObject Tool(string name, JsonObject args, string me, JsonObject? meta = null) => McpServer.CallToolPayload(name, args, me, meta);
    private JsonObject Sent(string me, string conversation, string to = "claude", string topic = "projet") => Tool("send", new() { ["to"] = to, ["text"] = "Question of " + conversation, ["topic"] = topic }, me, From(me, conversation));
    private RelayMessage Ask(string me, string conversation, string to = "claude", string topic = "projet") => box.Get(Sent(me, conversation, to, topic)["id"]!.ToString())!;
    private RelayMessage Reply(RelayMessage ask, string text = "Answer") => box.Get(Tool("reply", new() { ["id"] = ask.Id, ["text"] = text }, ask.To)["id"]!.ToString())!;
    private void Aged(RelayMessage message, double seconds)
    {
        string path = Directory.EnumerateFiles(Path.Join(box.Root, "messages"), message.Id + ".*.json").Single();
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject(); json["created"] = Reservations.Iso(Reservations.Now() - seconds); File.WriteAllText(path, json.ToJsonString());
    }
    /// <summary>One look of the daemon at Codex's messages, just restarted.</summary>
    private JsonObject? Round() { using var runtime = new RelayRuntime(box, tidy: () => { }); runtime.Recover(); return runtime.Step("codex"); }
    private void Later() => box.SetState("wake-codex", new());   // the backoff is over
    private List<string> Added(string thread) => codex.Calls("thread/queue/add").Where(c => c["params"]!["threadId"]!.ToString() == thread).Select(c => c["params"]!["input"]![0]!["text"]!.ToString()).ToList();
    private static string? Tracked(RelayMessage ask) => Tool("track", new() { ["id"] = ask.Id }, ask.Sender)["answer"]?.ToString();
    private static string Names(RelayMessage answer) => $"read(id=\"{answer.Id}\")";

    // --- Whose answer

    [Theory]
    [InlineData("claude", "codex")]
    [InlineData("codex", "claude")]
    [InlineData("antigravity", "claude")]
    public void Two_conversations_of_one_agent_each_get_their_own_answer_only(string me, string peer)
    {
        string a = me == "codex" ? Codex("t-a") : A, b = me == "codex" ? Codex("t-b") : B;
        var askA = Ask(me, a, peer); var askB = Ask(me, b, peer); var askB2 = Ask(me, b, peer, "autre");
        var answerA = Reply(askA, "For A"); var answerB = Reply(askB, "For B"); var answerB2 = Reply(askB2, "Again for B");
        // The other conversation, or one that is not identified, may look without taking.
        JsonObject? late = null;
        foreach (var other in new[] { null, From(me, b) })
        {
            var read = Tool("read", new() { ["id"] = answerA.Id }, me, other);
            Assert.Contains("For A", read["message"]!["text"]!.ToString()); Assert.Contains("belongs to the conversation that asked", read["note"]!.ToString());
            Assert.Contains("For A", Tool("wait_reply", new() { ["id"] = askA.Id, ["timeout_s"] = 1 }, me, other)["reply"]!["text"]!.ToString());
            Assert.False(box.IsRead(answerA)); Assert.Equal(other is null, read["late_replies"] is null); late = read;
        }
        // B's first call, whatever it was, brought what B asked in every topic, and nothing of A's.
        Assert.Equal(new[] { answerB.Id, answerB2.Id }.Order(), late!["late_replies"]!.AsArray().Select(m => m!["id"]!.ToString()).Order());
        var inbox = Tool("inbox", new(), me, From(me, b));
        Assert.Empty(inbox["unread"]!.AsArray()); Assert.Contains(answerA.Id, inbox["hidden"]!.ToString()); Assert.Null(inbox["late_replies"]);
        Assert.Contains(answerA.Id, Tool("inbox", new(), me)["hidden"]!.ToString());
        var mine = Tool("inbox", new(), me, From(me, a));
        Assert.Equal(answerA.Id, mine["unread"]!.AsArray().Single()!["id"]!.ToString()); Assert.True(box.IsRead(answerA));
        Assert.Null(Tool("reservations", new(), me, From(me, a))["late_replies"]);   // once
    }

    [Fact]
    public void Another_conversation_waiting_for_an_answer_does_not_hold_it_back()
    {
        Codex("t-a"); var ask = Ask("codex", "t-a");
        Task Waiting(string who) => Task.Run(() => Tool("wait_reply", new() { ["id"] = ask.Id, ["timeout_s"] = 3 }, "codex", From("codex", who)));
        var other = Waiting("t-b"); Thread.Sleep(500);
        Assert.Null(box.State("waited")?[ask.Id]);
        var owner = Waiting("t-a");
        Wait.Until(() => box.State("waited")?[ask.Id] is not null, what: "the owner's wait");
        Task.WaitAll(other, owner);
        Assert.True(box.Marked(RelayBox.AbandonedWaits, ask.Id));
    }

    [Fact]
    public void A_codex_sub_agent_asks_for_the_conversation_it_works_for()
    {
        var meta = new JsonObject { ["threadId"] = "t-child", ["sessionId"] = "t-a" };
        var ask = box.Get(Tool("send", new() { ["to"] = "claude", ["text"] = "Question", ["topic"] = "projet" }, "codex", meta)["id"]!.ToString())!;
        Assert.Equal("t-a", ask.AskedBy);
        var answer = Reply(ask);
        Assert.Equal(answer.Id, Tool("wait_reply", new() { ["id"] = ask.Id, ["timeout_s"] = 1 }, "codex", meta)["reply"]!["id"]!.ToString());
        Assert.True(box.IsRead(answer));
    }

    [Theory]
    [InlineData("reserve")]
    [InlineData("reservations")]
    [InlineData("inbox")]
    public void A_codex_sub_agent_does_not_swallow_the_answer_of_its_conversation(string tool)
    {
        Codex("t-a"); var answer = Reply(Ask("codex", "t-a")); Assert.Equal("handed", Round()!["status"]?.ToString());
        JsonObject args = tool == "reserve" ? new() { ["paths"] = new JsonArray(Path.Join(folder, "a.cs")), ["reason"] = "work" } : new();
        var given = Tool(tool, args, "codex", new() { ["threadId"] = "t-child", ["sessionId"] = "t-a" });
        Assert.Equal("success", given["status"]!.ToString()); Assert.Null(given["late_replies"]); Assert.False(box.IsRead(answer));
        Round(); Assert.Single(queue["t-a"]);
        Assert.Equal(answer.Id, Tool("reservations", new(), "codex", From("codex", "t-a"))["late_replies"]!.AsArray().Single()!["id"]!.ToString());
    }

    [Fact]
    public void An_unknown_asker_keeps_the_room_and_is_told_so()
    {
        var sent = Tool("send", new() { ["to"] = "claude", ["text"] = "Question", ["topic"] = "projet" }, "codex");
        Assert.Contains("call wait_reply to get it here", sent["answer"]!.ToString());
        Assert.False(Tool("status", new(), "claude")["agents"]!["codex"]!["conversation_ids"]!["arrives"]!.GetValue<bool>());
        var answer = Reply(box.Get(sent["id"]!.ToString())!); Assert.Null(answer.OwedTo);
        Assert.Equal("started", Round()!["status"]?.ToString()); Assert.Single(codex.Calls("thread/start"));
        Assert.Null(Sent("codex", "t-a")["answer"]);
        Assert.True(Tool("status", new(), "claude")["agents"]!["codex"]!["conversation_ids"]!["arrives"]!.GetValue<bool>());
    }

    [Fact]
    public void An_answer_read_late_says_what_was_asked_and_how_old_it_is()
    {
        var ask = Ask("codex", "t-a"); var answer = Reply(ask);
        var fresh = Tool("read", new() { ["id"] = answer.Id }, "codex", From("codex", "t-b"))["message"]!;
        Assert.Contains("Question of t-a", fresh["request"]!["text"]!.ToString()); Assert.Null(fresh["age"]);
        Aged(answer, 20 * 3600);
        Assert.Contains("20 hours ago", Tool("read", new() { ["id"] = answer.Id }, "codex", From("codex", "t-a"))["message"]!["age"]!.ToString());
        Assert.True(box.IsRead(answer));
    }

    // --- Codex, the user's own conversation

    [Fact]
    public void An_idle_codex_conversation_gets_its_answer_once_in_its_queue_and_no_other_does()
    {
        Codex("t-a"); Codex("t-b");
        var askA = Ask("codex", "t-a"); var askB = Ask("codex", "t-b"); var a = Reply(askA); var b = Reply(askB);
        Assert.Equal("handed", Round()!["status"]?.ToString()); Assert.Equal("handed", Round()!["status"]?.ToString()); Assert.Null(Round());
        string text = Added("t-a").Single(); Assert.Contains(Names(a), text); Assert.DoesNotContain(b.Id, text); Assert.Contains(Names(b), Added("t-b").Single());
        Assert.StartsWith("NexusRelay, automatic message, not typed by the user: Claude answered your request " + askA.Id, text);
        Assert.DoesNotContain(CodexSpace.WakePrefixes, p => text.StartsWith(p, StringComparison.Ordinal));
        Assert.Contains("once it is open in Codex", Tracked(askA));
        Starts("t-a"); Assert.Contains("handed over", Tracked(askA));
        Tool("read", new() { ["id"] = a.Id }, "codex", From("codex", "t-a")); Assert.Null(Tracked(askA));
        Assert.Null(Round()); Assert.Empty(codex.Calls("thread/queue/delete")); Assert.Empty(codex.Calls("thread/start"));
        Assert.Null(box.State("failures"));
    }

    [Fact]
    public void A_busy_codex_conversation_is_waited_for_and_an_answer_taken_meanwhile_is_never_queued()
    {
        Codex("t-a", ended: false);
        var first = Ask("codex", "t-a"); var answer = Reply(first);
        Assert.Null(Round()); Assert.Contains("once its turn is over", Tracked(first));
        Assert.Equal(answer.Id, Tool("wait_reply", new() { ["id"] = first.Id, ["timeout_s"] = 1 }, "codex", From("codex", "t-a"))["reply"]!["id"]!.ToString());
        var second = Ask("codex", "t-a"); var late = Reply(second);
        Assert.Null(Round());
        Assert.Equal(late.Id, Tool("reservations", new(), "codex", From("codex", "t-a"))["late_replies"]![0]!["id"]!.ToString());
        Turn("t-a", "task_complete"); Assert.Null(Round()); Assert.Empty(Added("t-a"));
        // A turn cut without an end does not hold its answers for ever.
        File.Delete(JournalOf("t-a")); Turn("t-a", "task_started", 1500); Reply(Ask("codex", "t-a"));
        Assert.Equal("handed", Round()!["status"]?.ToString());
    }

    [Fact]
    public void An_answer_read_while_its_entry_still_waits_is_withdrawn_with_the_last_one_of_the_entry()
    {
        Codex("t-a"); var one = Reply(Ask("codex", "t-a")); var two = Reply(Ask("codex", "t-a"));
        using var runtime = new RelayRuntime(box, tidy: () => { }); runtime.Recover();
        Assert.Equal("handed", runtime.Step("codex")!["status"]?.ToString()); Assert.Single(Added("t-a"));
        Tool("read", new() { ["id"] = one.Id }, "codex", From("codex", "t-b")); runtime.Step("codex"); Assert.Single(queue["t-a"]);   // only looked at
        box.MarkRead(one); runtime.Step("codex"); Assert.Single(queue["t-a"]);
        box.MarkRead(two);   // while the relay is stopped
        Round(); Assert.Empty(queue["t-a"]); int asked = codex.Calls("thread/queue/delete").Count;
        Round(); Assert.Equal(asked, codex.Calls("thread/queue/delete").Count);
    }

    [Fact]
    public void Two_peers_cost_one_turn_and_a_later_answer_joins_the_entry_that_still_waits()
    {
        Codex("t-a"); var claude = Ask("codex", "t-a"); var agy = Ask("codex", "t-a", "antigravity"); var third = Ask("codex", "t-a", "antigravity", "autre");
        var first = Reply(claude); Assert.Null(Round()); Assert.Contains("other answers", Tracked(claude));
        var second = Reply(agy); Assert.Null(Round());
        Aged(first, 601);   // ten minutes at most
        Assert.Equal("handed", Round()!["status"]?.ToString());
        string text = Added("t-a").Single(); Assert.Contains(Names(first), text); Assert.Contains(Names(second), text); Assert.Contains("Antigravity answered", text);
        // The conversation is still closed when the last one comes: the same entry, completed.
        var last = Reply(third); Assert.Equal("handed", Round()!["status"]?.ToString());
        Assert.Single(Added("t-a")); Assert.Single(codex.Calls("thread/queue/update"));
        Assert.All([first, second, last], m => Assert.Contains(Names(m), queue["t-a"].Single().Text));
        // Once started, a new one gets its own.
        Starts("t-a"); Turn("t-a", "task_complete", 0); foreach (var m in new[] { first, second }) box.MarkRead(m);
        var after = Reply(Ask("codex", "t-a")); Assert.Equal("handed", Round()!["status"]?.ToString());
        Assert.Contains(Names(after), Added("t-a")[1]); Assert.DoesNotContain(last.Id, Added("t-a")[1]);
    }

    [Fact]
    public void A_conversation_closed_for_hours_keeps_one_entry_without_a_second_ring_nor_an_incident()
    {
        Codex("t-a"); var ask = Ask("codex", "t-a"); var answer = Reply(ask);
        Assert.Equal("handed", Round()!["status"]?.ToString());
        for (int hours = 1; hours <= 30; hours += 7)
        {
            Aged(ask, hours * 3600); Aged(answer, hours * 3600); Later();
            var ring = box.RingState(answer.Id)!; ring["recheck_at"] = 0; box.SetRingState(answer.Id, ring);
            Assert.Null(Round()); using var runtime = new RelayRuntime(box); runtime.Housekeep();
        }
        Assert.Single(queue["t-a"]); Assert.Single(Added("t-a")); Assert.False(box.IsRead(answer));
        Assert.Empty(Tool("status", new(), "claude")["incidents"]!.AsArray());
        Assert.Equal(answer.Id, Tool("status", new(), "claude")["agents"]!["codex"]!["answers"]![0]!["id"]!.ToString());
        // The user deletes the entry: it is not put back, and the answer is given at that conversation's next relay call.
        queue["t-a"].Clear(); Later(); Assert.Null(Round()); Assert.Empty(queue["t-a"]);
        Assert.Equal(answer.Id, Tool("reservations", new(), "codex", From("codex", "t-a"))["late_replies"]![0]!["id"]!.ToString());
    }

    [Fact]
    public void An_interrupted_codex_conversation_says_that_it_waits_for_the_user()
    {
        Codex("t-a", ended: false); Turn("t-a", "turn_aborted", 1, "interrupted");
        var ask = Ask("codex", "t-a"); Reply(ask);
        Assert.Equal("handed", Round()!["status"]?.ToString());
        Assert.Contains("the user stopped that conversation's turn", Tracked(ask));
    }

    [Fact]
    public void An_archived_deleted_or_refusing_codex_conversation_leaves_its_answer_unread_and_said()
    {
        Codex("t-a", archived: true); var archived = Ask("codex", "t-a"); var kept = Reply(archived);
        Assert.Equal("deferred", Round()!["status"]?.ToString()); Assert.Contains("is archived", Tracked(archived));
        Codex("t-a"); Later(); Assert.Equal("handed", Round()!["status"]?.ToString()); Assert.Contains(Names(kept), Added("t-a").Single());

        refusal = "failed to read thread: invalid thread-store request: no rollout found for thread id t-gone";
        var gone = Ask("codex", "t-gone"); var free = Reply(gone);
        Assert.Contains(free.Id, Tool("inbox", new(), "codex", From("codex", "t-b"))["hidden"]!.ToString());
        Assert.Equal("deferred", Round()!["status"]?.ToString()); Later(); Assert.Null(Round());
        Assert.Contains("is gone", Tracked(gone));
        Assert.Equal(free.Id, Tool("inbox", new(), "codex", From("codex", "t-b"))["unread"]!.AsArray().Single()!["id"]!.ToString());

        refusal = "Invalid request: unknown variant `thread/queue/add`, expected one of `initialize`";
        Codex("t-c"); var old = Ask("codex", "t-c"); var waits = Reply(old);
        Assert.Equal("deferred", Round()!["status"]?.ToString()); Assert.Null(Round());
        Assert.Contains("no message queue", Tracked(old)); Assert.Contains("only wait_reply", Sent("codex", "t-d")["answer"]!.ToString());
        Assert.False(box.IsRead(waits)); Assert.Empty(codex.Calls("thread/start")); Assert.Null(box.State("failures"));
        refusal = null; Later(); foreach (var m in box.Unread("claude")) Tool("cancel", new() { ["id"] = m.Id }, "codex");
        Assert.Equal("handed", Round()!["status"]?.ToString()); Assert.Null(Sent("codex", "t-d")["answer"]);
    }

    /// <summary>The relay stopped at that point of the first attempt.</summary>
    private void Stopped(RelayMessage answer, string phase, double ago)
    {
        Assert.True(box.Claim(answer.Id, 1, "native-codex", pidOverride: 999_999_996));
        if (phase == "submitting") box.SetClaim(answer.Id, 1, "native-codex", phase, new() { ["submitted"] = Reservations.Iso(Reservations.Now() - ago) });
    }

    [Theory]
    [InlineData("before")]
    [InlineData("queued")]
    [InlineData("started")]
    [InlineData("lost")]
    public void A_relay_stopped_around_the_queue_neither_loses_nor_doubles_an_answer(string when)
    {
        Codex("t-a"); var answer = Reply(Ask("codex", "t-a"));
        Stopped(answer, when == "before" ? "claimed" : "submitting", when == "lost" ? 30 : 5);
        if (when is "queued" or "started") queue["t-a"] = [("entry-x", AnswerReturn.Text([answer]))];
        if (when == "started")
        {
            Starts("t-a"); Turn("t-a", "task_complete", 0);
        }
        if (when == "before") { Assert.Equal("handed", Round()!["status"]?.ToString()); Assert.Single(Added("t-a")); return; }
        if (when != "lost") { Round(); Assert.Equal("handed", box.RingState(answer.Id)?["status"]?.ToString()); Assert.Empty(Added("t-a")); return; }

        // A list that fails proves nothing; absent for less than two minutes neither.
        void Ago(double seconds) { box.SetClaim(answer.Id, 1, "native-codex", "uncertain", new() { ["submitted"] = Reservations.Iso(Reservations.Now() - seconds) }); var ring = box.RingState(answer.Id) ?? new(); ring["recheck_at"] = 0; box.SetRingState(answer.Id, ring); }
        Assert.Null(Round()); Assert.Empty(Added("t-a"));
        refusal = "database is locked"; Ago(300); Assert.Null(Round()); Assert.Empty(Added("t-a")); Assert.Contains("uncertain", AnswerReturn.State(box, answer));
        refusal = null; Ago(300); Wait.Until(() => Round()?["status"]?.ToString() == "handed", what: "the second attempt"); Assert.Single(Added("t-a"));
        // The second attempt lost the same way is the last one.
        queue["t-a"].Clear(); box.SetClaim(answer.Id, 2, "native-codex", "uncertain", new() { ["submitted"] = Reservations.Iso(Reservations.Now() - 300) });
        box.SetRingState(answer.Id, new() { ["attempt"] = 2, ["status"] = "uncertain", ["recheck_at"] = 0 }); Later();
        Assert.Null(Round()); Assert.Null(Round()); Assert.Single(Added("t-a")); Assert.False(box.IsRead(answer));
        Assert.Contains("after two attempts", AnswerReturn.State(box, answer));
    }

    [Fact]
    public void An_engine_that_stops_before_it_answers_leaves_one_entry_only()
    {
        Codex("t-a"); var answer = Reply(Ask("codex", "t-a")); cut = true;
        Assert.Equal("uncertain", Round()!["status"]?.ToString()); Later(); Assert.Null(Round()); Assert.Contains("not replayed", AnswerReturn.State(box, answer));
        var ring = box.RingState(answer.Id)!; ring["recheck_at"] = 0; box.SetRingState(answer.Id, ring);
        Assert.Null(Round()); Assert.Equal(("handed", "entry-1"), (box.RingState(answer.Id)?["status"]?.ToString(), box.RingState(answer.Id)?["entry"]?.ToString()));
        Assert.Single(queue["t-a"]); Assert.Single(Added("t-a"));
    }

    [Fact]
    public void The_ninth_return_in_an_hour_waits_then_goes()
    {
        Codex("t-a"); RelayMessage ask = null!, answer = null!;
        for (int i = 0; i < 9; i++)
        {
            answer = Reply(ask = Ask("codex", "t-a"));
            if (i == 8) break;
            Assert.Equal("handed", Round()!["status"]?.ToString()); Starts("t-a"); box.MarkRead(answer); Turn("t-a", "task_complete", 0);
        }
        Assert.Null(Round()); Assert.Contains("paused after 8", Tracked(ask)); Assert.False(box.IsRead(answer)); Assert.Equal(8, Added("t-a").Count);
        Codex("t-b"); Reply(Ask("codex", "t-b")); Assert.Equal("t-b", Round()!["conversation"]?.ToString());   // the others go on
        box.SetState("returns-codex", new() { ["t-a"] = new JsonArray(Enumerable.Range(0, 8).Select(i => (JsonNode)(Reservations.Now() - 3601 - i)).ToArray()) });
        Assert.Equal("handed", Round()!["status"]?.ToString()); Assert.Contains(Names(answer), Added("t-a")[^1]);
    }

    [Fact]
    public void The_relays_own_codex_thread_gets_its_answer_in_a_turn_whatever_the_topic_and_never_another_thread()
    {
        Codex("own"); CodexSpace.RememberStarted("projet", "own", folder, box);
        var ask = Ask("codex", "own", topic: "ailleurs"); var answer = Reply(ask);
        var woken = Round()!;
        Assert.Equal(("started", "own"), (woken["status"]?.ToString(), woken["conversation"]?.ToString()));
        Assert.Contains(Names(answer), codex.Calls("turn/start").Single()["params"]!["input"]![0]!["text"]!.ToString());
        Assert.Equal("own", codex.Calls("thread/resume").Single()["params"]!["threadId"]!.ToString());
        AppAutomation.StopIdleCodex(double.MaxValue); codex.Send(new() { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "own", ["turn"] = new JsonObject { ["id"] = "turn-1", ["status"] = "completed" } } });
        Wait.Until(() => !AppAutomation.CodexTurnRunning("own"), what: "the end of the turn"); box.MarkRead(answer);
        Codex("own", archived: true); var last = Reply(Ask("codex", "own"));
        Assert.Equal("deferred", Round()!["status"]?.ToString()); Assert.Empty(codex.Calls("thread/start")); Assert.False(box.IsRead(last));
    }

    // --- Antigravity

    private NativeSidecar Sidecar(ProjectFolderTests.Antigravity app) => new(box, app.Api);
    private static JsonObject State(string run, bool archived = false) => ProjectFolderTests.Antigravity.Conversation(run, archived);

    [Fact]
    public void Two_antigravity_conversations_each_get_their_own_answer_once_and_none_is_opened()
    {
        using var app = new ProjectFolderTests.Antigravity(iso);
        var a = Reply(Ask("antigravity", A)); var b = Reply(Ask("antigravity", B));
        Assert.Equal(new[] { A, B }, Sidecar(app).Step().Select(r => r["conversation"]!.ToString()).Order(StringComparer.Ordinal));
        Assert.Empty(Sidecar(app).Step());   // restarted
        Assert.Equal(2, app.Runs.Length); Assert.All(app.Runs, r => Assert.StartsWith("send-message", r));
        Assert.Contains(app.Runs, r => r.Contains(Names(a), StringComparison.Ordinal) && !r.Contains(b.Id, StringComparison.Ordinal) && r.Contains("not typed by the user", StringComparison.Ordinal));
        Assert.Empty(app.Created); Assert.Empty(box.TopicStates("projet", "agy*"));
        Assert.Contains("handed over", AnswerReturn.State(box, a));
        // The daemon neither starts Antigravity for an answer nor hands it over again.
        using var runtime = new RelayRuntime(box, (_, _, _) => throw new InvalidOperationException("woken"), () => { }); runtime.Recover(); Assert.Null(runtime.Step("antigravity"));
    }

    [Theory]
    [InlineData("running")]
    [InlineData("cancelling")]
    [InlineData("archived")]
    [InlineData("not found")]
    [InlineData("no such page")]
    [InlineData("error")]
    [InlineData("down")]
    [InlineData("unnamed state")]
    public void An_antigravity_conversation_that_cannot_take_its_answer_leaves_it_unread(string what)
    {
        using var app = new ProjectFolderTests.Antigravity(iso);
        // Its transcript is there and is never opened: held here without sharing, any reading of it would fail.
        string transcript = RelayPaths.TranscriptPath(A); Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        using var held = new FileStream(transcript, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        app.Look = _ => what switch
        {
            "running" => (200, State("RUN_STATE_RUNNING")), "cancelling" => (200, State("RUN_STATE_CANCELLING")), "archived" => (200, State("RUN_STATE_IDLE", true)),
            "not found" => (404, new() { ["code"] = "not_found" }), "no such page" => (404, new()), "error" => (500, new()), _ => (200, new()),
        };
        if (what == "down") iso.Set("ANTIGRAVITY_LS_ADDRESS", $"127.0.0.1:{Native.FreePort()}");
        var ask = Ask("antigravity", A); var answer = Reply(ask); var sidecar = Sidecar(app);
        sidecar.Step(); sidecar.Step();   // not asked again at once
        Assert.True(app.Looked.Count <= 1); Assert.Empty(app.Runs); Assert.Empty(app.Created); Assert.False(box.IsRead(answer));
        Assert.Equal(what == "not found", Asker.Gone(box, answer)); Assert.NotNull(Tracked(ask));
        if (what == "not found") { Sidecar(app).Step(); Assert.Single(app.Looked); }   // said once for all
        if (what == "unnamed state") Assert.Contains("a state the relay does not know (none)", box.Events(answer.Id).Single()["reason"]!.ToString());
        if (what is "running" or "cancelling") Assert.Empty(box.Events(answer.Id));
        if (what == "archived") Assert.Contains("is archived", box.Events(answer.Id).Single()["reason"]!.ToString());
        Assert.Equal(what == "not found" ? 1 : 0, Tool("inbox", new(), "antigravity", From("antigravity", B))["unread"]!.AsArray().Count);
    }

    [Fact]
    public void A_refused_antigravity_send_is_tried_again_in_the_same_conversation_and_an_uncertain_one_never()
    {
        using var app = new ProjectFolderTests.Antigravity(iso) { Refuses = "send-message" };
        var answer = Reply(Ask("antigravity", A)); var sidecar = Sidecar(app);
        Assert.Equal("failed", sidecar.Step().Single()["status"]?.ToString()); Assert.Empty(sidecar.Step());
        app.Refuses = null; Assert.Equal(A, Sidecar(app).Step().Single()["conversation"]?.ToString()); Assert.Empty(app.Created);

        var unsure = Reply(Ask("antigravity", B));
        string script = Path.Join(iso.Root, "unsure.ps1"); File.WriteAllText(script, "'no JSON'");
        Assert.Equal("uncertain", new NativeSidecar(box, new(["pwsh", "-NoProfile", "-NonInteractive", "-File", script])).Step().Single()["status"]?.ToString());
        int runs = app.Runs.Length; Assert.Empty(Sidecar(app).Step()); Assert.Equal(runs, app.Runs.Length);
        Assert.Contains("not replayed", AnswerReturn.State(box, unsure));
        Assert.Equal(unsure.Id, Tool("reservations", new(), "antigravity", From("antigravity", B))["late_replies"]!.AsArray().Single()!["id"]!.ToString());
    }

    [Fact]
    public void A_turn_the_user_stopped_in_antigravity_is_not_started_again_by_an_answer()
    {
        using var app = new ProjectFolderTests.Antigravity(iso);
        void Ends(string reason, string? root = null) => Assert.Equal(0, Native.Run(["--edit-guard", "antigravity", "--finish-session"], new JsonObject { ["conversationId"] = A, ["rootConversationId"] = root ?? A, ["terminationReason"] = reason }.ToJsonString()).Code);
        var ask = Ask("antigravity", A); Ends("USER_CANCELED"); var answer = Reply(ask);
        Assert.Empty(Sidecar(app).Step()); Assert.Empty(app.Looked); Assert.Contains("the user stopped", Tracked(ask));
        Ends("NO_TOOL_CALL", root: B); Assert.True(AnswerReturn.Stopped(box, A));   // a sub-agent's end
        Ends("NO_TOOL_CALL"); Assert.Equal(A, Sidecar(app).Step().Single()["conversation"]?.ToString());
        Ask("antigravity", A); Ends("USER_CANCELED"); Assert.True(AnswerReturn.Stopped(box, A));
        Tool("reservations", new(), "antigravity", From("antigravity", A)); Assert.False(AnswerReturn.Stopped(box, A));   // it works again
        box.MarkRead(answer);
    }

    [Fact]
    public void With_the_antigravity_return_off_a_known_asker_wakes_no_room()
    {
        iso.Set("NEXUS_RELAY_ANTIGRAVITY_RETURN", null); using var app = new ProjectFolderTests.Antigravity(iso);
        box.SetTopicState("projet", "agy", new() { ["conversation"] = B });
        var sent = Sent("antigravity", A); Assert.Contains("only wait_reply", sent["answer"]!.ToString());
        var ask = box.Get(sent["id"]!.ToString())!; var answer = Reply(ask);
        Assert.Empty(Sidecar(app).Step()); Assert.Empty(app.Looked); Assert.Empty(app.Runs); Assert.Empty(app.Created);
        Assert.Contains("antigravity_return", Tracked(ask)); Assert.False(box.IsRead(answer));
        // The relay's own conversation needs no setting; the setting is read from settings.json.
        var own = Reply(Ask("antigravity", B)); Assert.Equal(B, Sidecar(app).Step().Single()["conversation"]?.ToString()); Assert.True(box.HasEvent(own.Id, "livré"));
        string settings = Directory.CreateDirectory(Path.Join(iso.Home, ".nexus", "nexus-relay")).FullName; File.WriteAllText(Path.Join(settings, "settings.json"), "{\"antigravity_return\": true}");
        Assert.Equal(A, Sidecar(app).Step().Single()["conversation"]?.ToString());
    }

    [Fact]
    public void Two_answers_to_one_antigravity_conversation_are_one_message_and_its_ninth_waits()
    {
        using var app = new ProjectFolderTests.Antigravity(iso);
        var one = Ask("antigravity", A); var two = Ask("antigravity", A, "codex"); var first = Reply(one);
        Assert.Empty(Sidecar(app).Step()); var second = Reply(two); Assert.Single(Sidecar(app).Step());
        Assert.Contains(first.Id, app.Runs.Single()); Assert.Contains(second.Id, app.Runs.Single());
        for (int i = 1; i < 8; i++) AnswerReturn.Count(box, "antigravity", A, Reservations.Now());
        var ninth = Ask("antigravity", A); Reply(ninth); Assert.Empty(Sidecar(app).Step()); Assert.Contains("paused after 8", AnswerReturn.NotYet(box, "antigravity", A, Reservations.Now()));
        box.SetState("returns-antigravity", new()); Assert.Single(Sidecar(app).Step());
    }

    // --- Claude

    private static string Stop(string session, string transcript) => new JsonObject { ["session_id"] = session, ["transcript_path"] = transcript }.ToJsonString();
    private string Transcript(string name, params RelayMessage[] sent)
    {
        string path = Path.Join(iso.Root, name + ".jsonl");
        JsonObject Row(JsonObject part) => new() { ["message"] = new JsonObject { ["content"] = new JsonArray(part) } };
        File.WriteAllLines(path, sent.SelectMany((m, i) => new[] { Row(new() { ["type"] = "tool_use", ["id"] = "u" + i, ["name"] = "mcp__nexus-relay__send" }).ToJsonString(), Row(new() { ["type"] = "tool_result", ["tool_use_id"] = "u" + i, ["content"] = m.Id }).ToJsonString() }).Append("{}"));
        return path;
    }

    [Fact]
    public void Claudes_hooks_bring_and_announce_a_conversations_own_answers_only()
    {
        var askA = Ask("claude", "conv-a", "codex"); var askB = Ask("claude", "conv-b", "codex"); var a = Reply(askA, "For A"); Reply(askB, "For B");
        string Notice(string session) => Native.Run(["--notice"], new JsonObject { ["session_id"] = session, ["hook_event_name"] = "SessionStart" }.ToJsonString()).Out;
        Assert.Contains("1 unread message(s)", Notice("conv-a")); Assert.Equal("", Notice("conv-c"));
        // A fork's transcript shows the request of the conversation it was copied from.
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], Stop("conv-c", Transcript("fork", askA))).Code);
        var woken = Native.Run(["--await-replies", "claude"], Stop("conv-a", Transcript("a", askA)));
        Assert.Equal(2, woken.Code); Assert.Contains("For A", woken.Err); Assert.DoesNotContain("For B", woken.Err); Assert.True(box.IsRead(a));
        // A request of the day before whose answer nobody read.
        Aged(askB, 30 * 3600); Assert.Contains("For B", Native.Run(["--await-replies", "claude"], Stop("conv-b", Transcript("b"))) is { Code: 2 } late ? late.Err : "");
    }

    [Fact]
    public void Between_two_waits_of_a_claude_sub_agent_its_parent_is_not_woken()
    {
        string transcript = Transcript("parent");   // the sub-agent has its own
        var ask = Ask("claude", "conv-a", "codex");
        var hook = Task.Run(() => Native.Run(["--await-replies", "claude"], Stop("conv-a", transcript)));
        var answer = Reply(ask, "For the sub-agent");
        Assert.False(hook.Wait(14_000, TestContext.Current.CancellationToken));
        Tool("wait_reply", new() { ["id"] = ask.Id, ["timeout_s"] = 1 }, "claude", From("claude", "conv-a")); Assert.True(box.IsRead(answer));
        Assert.True(hook.Wait(20_000, TestContext.Current.CancellationToken)); Assert.Equal((0, ""), (hook.Result.Code, hook.Result.Err));
        // Nobody took it within a minute: the conversation gets it.
        var left = Ask("claude", "conv-a", "codex"); Aged(Reply(left, "Left over"), 61);
        var woken = Native.Run(["--await-replies", "claude"], Stop("conv-a", transcript)); Assert.Equal(2, woken.Code); Assert.Contains("Left over", woken.Err);
    }

    /// <summary>The Stop hook reads the transcript again for ten seconds, in case it is late: not when it already holds the reply
    /// Claude Code says it ended on, unless a sub-agent still works.</summary>
    [Theory]
    [InlineData("Done.", "", false)]
    [InlineData("Done.", "subagent", true)]
    [InlineData("Another reply, not written yet.", "", true)]
    [InlineData(null, "", true)]
    public void A_finished_turn_is_read_once(string? said, string working, bool waits)
    {
        Ask("claude", "conv-b", "codex");   // another conversation's, a moment ago
        string transcript = Transcript("parent");
        File.AppendAllText(transcript, """{"parentUuid":"x","type":"assistant","message":{"content":[{"type":"text","text":"Done."}]}}""" + "\n");
        var stop = new JsonObject { ["session_id"] = "conv-a", ["transcript_path"] = transcript, ["background_tasks"] = new JsonArray() };
        if (said is not null) stop["last_assistant_message"] = said;
        if (working.Length > 0) stop["background_tasks"]!.AsArray().Add((JsonNode)new JsonObject { ["type"] = working, ["status"] = "running" });
        var hook = Task.Run(() => Native.Run(["--await-replies", "claude"], stop.ToJsonString()));
        Assert.Equal(waits, !hook.Wait(5000, TestContext.Current.CancellationToken));
        if (!waits) { Assert.Equal((0, ""), (hook.Result.Code, hook.Result.Err)); return; }
        var ask = Ask("claude", "conv-a", "codex"); Aged(Reply(ask, "Sent meanwhile"), 61);   // what the sub-agent, or a late transcript, brings
        Assert.True(hook.Wait(20_000, TestContext.Current.CancellationToken)); Assert.Equal(2, hook.Result.Code); Assert.Contains("Sent meanwhile", hook.Result.Err);
    }

    [Fact]
    public void A_claude_sub_agent_does_not_swallow_what_another_one_asked()
    {
        JsonObject SubAgent(string name)   // noted by the hook itself, with the input Claude Code gives it in a sub-agent
        {
            string call = $"toolu_{++calls}";
            Assert.Equal(0, Native.Run(["--edit-guard", "claude"], new JsonObject { ["session_id"] = "conv-a", ["agent_id"] = name, ["hook_event_name"] = "PreToolUse", ["tool_name"] = "mcp__nexus-relay__send", ["tool_use_id"] = call }.ToJsonString()).Code);
            return new() { [ToolCaller.MetaKey] = call };
        }
        var ask = box.Get(Tool("send", new() { ["to"] = "codex", ["text"] = "Question", ["topic"] = "projet" }, "claude", SubAgent("one"))["id"]!.ToString())!;
        Assert.Equal("conv-a", ask.AskedBy); var answer = Reply(ask, "For the conversation"); Aged(answer, 61);
        foreach (string tool in new[] { "reservations", "inbox" }) Assert.Null(Tool(tool, new(), "claude", SubAgent("two"))["late_replies"]);
        Assert.False(box.IsRead(answer));
        var woken = Native.Run(["--await-replies", "claude"], Stop("conv-a", Transcript("parent"))); Assert.Equal(2, woken.Code); Assert.Contains("For the conversation", woken.Err);
        Assert.Null(Tool("reservations", new(), "claude", From("claude", "conv-a"))["late_replies"]);   // once
    }

    [Fact]
    public void An_answer_that_comes_once_claude_is_closed_stays_unread_until_it_is_back()
    {
        // The hook outlives the Claude that started it; its output then reaches nobody.
        using var claude = System.Diagnostics.Process.Start(Native.Start("pwsh", ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep 300"]))!;
        var env = new Dictionary<string, string?> { ["CLAUDE_PID"] = claude.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        try
        {
            var ask = Ask("claude", "conv-a", "codex"); string stop = Stop("conv-a", Transcript("a", ask));
            var hook = Task.Run(() => Native.Run(["--await-replies", "claude"], stop, env: env));
            Assert.False(hook.Wait(4000, TestContext.Current.CancellationToken));   // Claude is open: it waits
            claude.Kill(true); claude.WaitForExit();
            Assert.True(hook.Wait(20_000, TestContext.Current.CancellationToken), "the hook still waits for a closed Claude"); Assert.Equal((0, ""), (hook.Result.Code, hook.Result.Err));
            var answer = Reply(ask, "Too late for that hook");
            Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop, env: env).Code); Assert.False(box.IsRead(answer));
            Assert.Contains("1 unread message(s)", Native.Run(["--notice"], new JsonObject { ["session_id"] = "conv-a", ["hook_event_name"] = "UserPromptSubmit" }.ToJsonString()).Out);
            env["CLAUDE_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var woken = Native.Run(["--await-replies", "claude"], stop, env: env); Assert.Equal(2, woken.Code); Assert.Contains("Too late for that hook", woken.Err); Assert.True(box.IsRead(answer));
        }
        finally { if (!claude.HasExited) claude.Kill(true); }
    }

    [Fact]
    public void An_answer_to_a_deleted_claude_conversation_is_free_to_take()
    {
        string projects = Path.Join(iso.Root, "claude", "projects"), project = Directory.CreateDirectory(Path.Join(projects, "p")).FullName; Directory.CreateDirectory(Path.Join(iso.Root, "claude", "sessions"));
        var answer = Reply(Ask("claude", "conv-a", "codex")); Aged(answer, 700);
        File.WriteAllText(Path.Join(project, "conv-a.jsonl"), ""); Assert.Empty(Tool("inbox", new(), "claude", From("claude", "conv-b"))["unread"]!.AsArray());
        File.Delete(Path.Join(project, "conv-a.jsonl")); Assert.Single(Tool("inbox", new(), "claude", From("claude", "conv-b"))["unread"]!.AsArray());
    }

    // --- The installed Codex engine, on demand

    /// <summary>An empty CODEX_HOME, no account, a local stand-in for the model, the relay's own daemon over HTTP; only with
    /// NEXUS_RELAY_TEST_CODEX_ENGINE=1. Fails when Codex no longer says which conversation calls, or changes its queue.</summary>
    [Fact]
    public async Task The_installed_codex_engine_names_its_conversations_and_keeps_its_queue()
    {
        if (Environment.GetEnvironmentVariable("NEXUS_RELAY_TEST_CODEX_ENGINE") != "1") Assert.Skip("Set NEXUS_RELAY_TEST_CODEX_ENGINE=1 to run the installed Codex engine in an empty home");
        iso.Set("NEXUS_RELAY_CODEX_ENGINE", null); iso.Set("OPENAI_API_KEY", null);
        string engine = CodexAppServer.FindEngine() ?? throw new InvalidOperationException("Codex is not installed");
        var token = TestContext.Current.CancellationToken; int port = Native.FreePort();
        using var model = new System.Net.HttpListener(); model.Prefixes.Add($"http://127.0.0.1:{port}/"); model.Start();
        JsonObject Call(string name, string space, JsonObject args) => new() { ["type"] = "function_call", ["call_id"] = "call-" + Guid.NewGuid().ToString("N"), ["name"] = name, ["namespace"] = space, ["arguments"] = args.ToJsonString() };
        var serving = Task.Run(async () =>
        {
            while (model.IsListening)
            {
                System.Net.HttpListenerContext context;
                try { context = await model.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                using var reader = new StreamReader(context.Request.InputStream);
                var last = (JsonNode.Parse(await reader.ReadToEndAsync(token))?["input"] as JsonArray)?.LastOrDefault();
                string said = last?["type"]?.ToString() == "message" ? last.ToJsonString() : "";
                JsonObject item = said.Contains("SPAWN", StringComparison.Ordinal) ? Call("spawn_agent", "multi_agent_v1", new() { ["message"] = "ASK child" })
                    : said.Contains("ASK", StringComparison.Ordinal) ? Call("send", "mcp__nexus_relay", new() { ["to"] = "claude", ["topic"] = "contrat", ["text"] = said.Contains("child", StringComparison.Ordinal) ? "from the sub-agent" : "from the conversation" })
                    : new() { ["type"] = "message", ["role"] = "assistant", ["id"] = "m", ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = "done" }) };
                var events = new JsonObject[]
                {
                    new() { ["type"] = "response.created", ["response"] = new JsonObject { ["id"] = "r" } }, new() { ["type"] = "response.output_item.done", ["output_index"] = 0, ["item"] = item },
                    new() { ["type"] = "response.completed", ["response"] = new JsonObject { ["id"] = "r", ["usage"] = new JsonObject { ["input_tokens"] = 1, ["output_tokens"] = 1, ["total_tokens"] = 2 } } },
                };
                context.Response.ContentType = "text/event-stream";
                byte[] payload = System.Text.Encoding.UTF8.GetBytes(string.Concat(events.Select(e => $"event: {e["type"]}\ndata: {e.ToJsonString()}\n\n")));
                try { await context.Response.OutputStream.WriteAsync(payload, token); context.Response.Close(); } catch (System.Net.HttpListenerException) { /* The client left. */ }
            }
        }, token);
        using var daemon = new Daemon(env: new Dictionary<string, string?> { ["NEXUS_RELAY_HOST"] = "all" });
        Directory.CreateDirectory(iso.CodexHome); iso.Set("RELAY_FIXTURE_TOKEN", Daemon.Token);
        File.WriteAllText(Path.Join(iso.CodexHome, "config.toml"), $"""
            model = "fixture"
            model_provider = "local"
            approval_policy = "never"
            [model_providers.local]
            name = "local"
            base_url = "http://127.0.0.1:{port}/v1"
            wire_api = "responses"
            requires_openai_auth = false
            supports_websockets = false
            [mcp_servers.nexus_relay]
            url = "http://127.0.0.1:{daemon.Port}/mcp?agent=codex"
            bearer_token_env_var = "RELAY_FIXTURE_TOKEN"
            default_tools_approval_mode = "approve"
            required = true
            [projects.'{folder}']
            trust_level = "trusted"
            """);
        RelayMessage Asked(string text) { Wait.Until(() => box.SentBy("codex").Any(m => m.Text == text), 40, text); return box.SentBy("codex").First(m => m.Text == text); }
        using (var server = CodexAppServer.Start(engine))
        {
            var ended = new ConcurrentQueue<string>(); server.Notified += (method, p) => { if (method == "turn/completed") ended.Enqueue(p["threadId"]!.ToString()); };
            void Says(string thread, string text) { int before = ended.Count(t => t == thread); server.Request("turn/start", new() { ["threadId"] = thread, ["input"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) }); Wait.Until(() => ended.Count(t => t == thread) > before, 40, "the end of the turn: " + text); }
            // An ordinary wake, on the connection that asked for the experimental methods.
            string thread = server.Request("thread/start", new() { ["cwd"] = folder })["thread"]!["id"]!.ToString();
            Says(thread, "ASK"); Assert.Equal(thread, Asked("from the conversation").AskedBy);
            Says(thread, "SPAWN"); Assert.Equal(thread, Asked("from the sub-agent").AskedBy);
            string fork = server.Request("thread/fork", new() { ["threadId"] = thread })["thread"]!["id"]!.ToString(); Assert.NotEqual(thread, fork);

            server.Unsubscribe(thread);
            JsonArray Text(string text) => [new JsonObject { ["type"] = "text", ["text"] = text }];
            JsonArray List() => server.Request("thread/queue/list", new() { ["threadId"] = thread, ["limit"] = 100, ["cursor"] = null })["data"]!.AsArray();
            string entry = server.Request("thread/queue/add", new() { ["threadId"] = thread, ["input"] = Text("one"), ["clientUserMessageId"] = "nexus-relay-x" })["queuedSubmission"]!["id"]!.ToString();
            server.Request("thread/queue/update", new() { ["threadId"] = thread, ["queuedSubmissionId"] = entry, ["input"] = Text("one and two") });
            Assert.Equal((entry, "one and two"), (List().Single()!["id"]!.ToString(), List().Single()!["input"]![0]!["text"]!.ToString()));
            Assert.True(server.Request("thread/queue/delete", new() { ["threadId"] = thread, ["queuedSubmissionId"] = entry })["deleted"]!.GetValue<bool>()); Assert.Empty(List());
            string Refused(string method, JsonObject p) => Assert.Throws<RelayError>(() => server.Request(method, p)).Refused!;
            Assert.Contains("not found", Refused("thread/queue/update", new() { ["threadId"] = thread, ["queuedSubmissionId"] = entry, ["input"] = Text("late") }));
            Assert.Contains("no rollout found", Refused("thread/queue/add", new() { ["threadId"] = "01900000-0000-7000-8000-000000000000", ["input"] = Text("x"), ["clientUserMessageId"] = "x" }));
            server.Request("thread/archive", new() { ["threadId"] = fork }); Assert.Contains("is archived", Refused("thread/queue/add", new() { ["threadId"] = fork, ["input"] = Text("x"), ["clientUserMessageId"] = "x" }));
            Assert.False(AppSessions.CodexChats().Single(c => c.Id == thread).Child);

            // The relay's own code on this engine, the conversation held by another: queued, found, started by its holder, proved by its journal.
            var ask = Asked("from the conversation"); foreach (var open in box.Unread("claude").Where(m => m.Id != ask.Id)) box.MarkRead(open);
            var answer = Reply(ask); AppAutomation.CodexServerFactory = null;
            server.Request("thread/resume", new() { ["threadId"] = thread, ["excludeTurns"] = true }); int turns = ended.Count(t => t == thread);
            var handed = AppAutomation.WakeCodex(box, [answer]); Assert.True(handed["status"]?.ToString() == "handed", handed.ToJsonString());
            Wait.Until(() => ended.Count(t => t == thread) > turns, 40, "the queued turn");
            Assert.Null(AppAutomation.FindQueued(thread, answer.Id));
            Assert.True(AppSessions.CodexReceived(answer.Id, 0, AppSessions.CodexJournal(AppSessions.CodexChats().Single(c => c.Id == thread).Path)));
        }
        model.Stop(); await serving;
    }
}
