using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>An answer is never lost, doubled, held back nor sent round in circles (26/12/2026).</summary>
public sealed partial class AnswersTests : IDisposable
{
    private readonly Isolation iso = new();
    public AnswersTests() => iso.Set("NEXUS_RELAY_HOST", "all");
    public void Dispose() => iso.Dispose();

    private static JsonObject Tool(string name, JsonObject args, string agent) => McpServer.CallToolPayload(name, args, agent);

    private static RelayMessage Aged(RelayBox box, RelayMessage message, double hours)
    {
        string path = Directory.EnumerateFiles(Path.Join(box.Root, "messages"), message.Id + ".*.json").Single();
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["created"] = Reservations.Iso(Reservations.Now() - hours * 3600);
        File.WriteAllText(path, json.ToJsonString());
        return box.Get(message.Id)!;
    }

    /// <summary>A Codex chat of the relay in its database, with a journal whose only turn started and ended then.</summary>
    private void Chats(RelayBox box, double endedAgo, params (string Id, string Topic)[] chats)
    {
        string workspace = CodexSpace.Configured()["path"]!.ToString(), rows = "";
        Directory.CreateDirectory(workspace); Directory.CreateDirectory(iso.CodexHome);
        var owned = new JsonObject();
        foreach (var (id, topic) in chats)
        {
            string At(double ago) => DateTimeOffset.UtcNow.AddSeconds(-ago).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            string Line(double ago, string kind) => "{\"timestamp\":\"" + At(ago) + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + kind + "\"}}\n";
            string journal = Path.Join(iso.Root, id + ".jsonl");
            File.WriteAllText(journal, Line(endedAgo + 5, "task_started") + Line(endedAgo, "task_complete"));
            rows += (rows.Length > 0 ? "," : "") + $"('{id}',{Sqlite.Q(journal)},{Sqlite.Q(workspace)},0)";
            owned[id] = new JsonObject { ["verified"] = true, ["topic"] = topic, ["workspace"] = workspace };
            box.SetTopicState(topic, "codex", new() { ["conversation"] = id });
        }
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES{rows};");
        box.SetState("codex-owned", new() { ["threads"] = owned });
    }

    [Fact]
    public void Codex_reading_an_answer_does_not_make_its_topic_forget_its_chat()
    {
        var box = iso.Box();
        Chats(box, 30, ("chat-answer", "answered"), ("chat-request", "asked"));
        var ask = box.Post("codex", "antigravity", "Question", "answered");
        var answer = box.Post("antigravity", "codex", "Réponse", "answered", replyTo: ask.Id);
        var request = box.Post("claude", "codex", "Demande sans réponse", "asked");
        foreach (var (message, chat) in new[] { (answer, "chat-answer"), (request, "chat-request") })
        {
            box.Event(message.Id, "réveil", new() { ["status"] = "started", ["conversation"] = chat, ["tried_at"] = Reservations.Now() - 40 });
            box.MarkRead(message);
        }
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("started"), () => { });
        runtime.Housekeep();
        Assert.Equal("chat-answer", box.TopicState("answered", "codex")?["conversation"]?.ToString());
        Assert.Null(McpServer.HaltedReason(box, answer));
        // A request read and left without a reply is still closed with its reason.
        Assert.NotNull(McpServer.HaltedReason(box, request));
        Assert.Null(box.TopicState("asked", "codex")?["conversation"]);
    }

    [Theory]
    [InlineData("waiting", false)]    // Codex asked Antigravity, then ended its turn to wait
    [InlineData("answered", false)]   // the answer is there and is about to start it again
    [InlineData("done", true)]        // answer read, and still no reply: closed
    [InlineData("forgotten", true)]   // asked, read, and nothing for 13 hours
    [InlineData("failed", true)]      // the turn failed: closed with Codex's reason, whatever it waits for
    public void A_codex_that_waits_for_another_agent_is_not_said_to_have_failed(string what, bool halted)
    {
        var box = iso.Box();
        Chats(box, 30, ("chat", "delegue"));
        var request = box.Post("claude", "codex", "Demande", "delegue");
        box.Event(request.Id, "réveil", new() { ["status"] = "started", ["conversation"] = "chat", ["tried_at"] = Reservations.Now() - 40 }); box.MarkRead(request);
        var asked = box.Post("codex", "antigravity", "Sous-question", "delegue", extra: new() { ["asked_by"] = "chat" }); box.MarkRead(asked);
        if (what == "forgotten")   // the age of a sent message is read from its file's name
        {
            string file = Directory.EnumerateFiles(Path.Join(box.Root, "messages"), asked.Id + ".*.json").Single(), old = DateTime.UtcNow.AddHours(-13).ToString("yyyyMMddTHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + asked.Id[18..];
            File.WriteAllText(file.Replace(asked.Id, old, StringComparison.Ordinal), File.ReadAllText(file).Replace(asked.Id, old, StringComparison.Ordinal)); File.Delete(file);
        }
        if (what is "answered" or "done")
        {
            var answer = box.Post("antigravity", "codex", "Réponse", "delegue", replyTo: asked.Id, extra: new() { ["asked_by"] = "chat" });
            if (what == "done") box.MarkRead(answer);
        }
        string journal = Path.Join(iso.Root, "chat.jsonl");
        if (what == "failed") File.WriteAllText(journal, File.ReadAllText(journal).Replace("\"task_complete\"", "\"task_complete\",\"error\":{\"message\":\"quota\"}", StringComparison.Ordinal));
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "isolated"), () => { });
        runtime.Housekeep();
        Assert.Equal(halted, McpServer.HaltedReason(box, request) is not null);
        Assert.Equal(halted ? null : "chat", box.TopicState("delegue", "codex")?["conversation"]?.ToString());
    }

    [Fact]
    public void A_codex_database_under_another_name_is_said_and_stops_nothing()
    {
        var box = iso.Box(); Directory.CreateDirectory(iso.CodexHome);
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "isolated"), () => { });
        runtime.Housekeep();
        Assert.Null(runtime.Health()["warnings"]);   // Codex never opened: nothing to say
        File.WriteAllText(Path.Join(iso.CodexHome, "state_6.sqlite"), "");
        runtime.Housekeep();
        Assert.Contains("state_6.sqlite", runtime.Health()["warnings"]!["codex database"]!.ToString(), StringComparison.Ordinal);
        File.WriteAllText(Path.Join(iso.CodexHome, "state_5.sqlite"), "");
        try { runtime.Housekeep(); } finally { File.Delete(Path.Join(iso.CodexHome, "state_5.sqlite")); }
        Assert.Null(runtime.Health()["warnings"]?["codex database"]);
    }

    [Fact]
    public void An_answer_never_expires()
    {
        var box = iso.Box();
        var ask = Aged(box, box.Post("antigravity", "codex", "Question", "long-answer"), 80);
        box.MarkRead(ask);
        var answer = Aged(box, box.Post("codex", "antigravity", "Réponse", "long-answer", replyTo: ask.Id), 72);
        Assert.Null(RelayExpiry.Reason(answer, Reservations.Now()));
        Assert.Equal(0, RelayExpiry.Sweep(box));
        Assert.False(box.IsRead(answer));
        var api = new Api(iso, refuses: false);
        Assert.Equal("delivered", new NativeSidecar(box, api.Client).Step().Single()["status"]?.ToString());
        Assert.Contains(answer.Id, api.Calls().Single()[^1]);
    }

    [Fact]
    public void Replying_to_an_answer_is_refused_and_a_closing_note_wakes_nobody()
    {
        var box = iso.Box();
        string ask = Tool("send", new() { ["to"] = "codex", ["text"] = "Question", ["topic"] = "ping-pong" }, "antigravity")["id"]!.ToString();
        string answer = Tool("reply", new() { ["id"] = ask, ["text"] = "Réponse" }, "codex")["id"]!.ToString();
        var again = Tool("reply", new() { ["id"] = answer, ["text"] = "Bien reçu" }, "antigravity");
        Assert.Equal("error", again["status"]?.ToString());
        Assert.Contains("déjà une réponse", again["error"]!.ToString());
        Assert.Empty(box.Replies(answer));
        var thanks = Tool("reply", new() { ["id"] = answer, ["text"] = "Merci", ["info"] = true }, "antigravity");
        Assert.Equal("pour info : personne n'est réveillé", thanks["wake"]!.ToString());
        // Work sent as information was never read and its sender did not expect it: a send says so.
        Assert.EndsWith("Envoie sans info", Tool("send", new() { ["to"] = "codex", ["text"] = "Mission", ["topic"] = "ping-pong", ["info"] = true }, "antigravity")["wake"]!.ToString());
        string note = thanks["id"]!.ToString();
        Assert.False(RelayRuntime.CanWake(box.Get(note)!));
        Assert.Equal("error", Tool("reply", new() { ["id"] = note, ["text"] = "De rien" }, "codex")["status"]?.ToString());
        // The wake that brings an answer does not ask for the reply the relay refuses.
        Assert.Contains($"on ne répond pas : {answer}", AppAutomation.WakeText([box.Get(ask)!, box.Get(answer)!]));
        Assert.Equal(AppAutomation.WakeText([ask]), AppAutomation.WakeText([box.Get(ask)!]));
    }

    [Fact]
    public void An_answer_is_not_brought_twice_while_waited_for_and_wakes_its_agent_once_the_wait_ends_without_it()
    {
        var box = iso.Box();
        var ask = box.Post("codex", "claude", "Question", "waited-codex");
        var agyAsk = box.Post("antigravity", "claude", "Question", "waited-agy");
        box.SetState("waited", new() { [ask.Id] = Reservations.Now() + 60, [agyAsk.Id] = Reservations.Now() + 60 });
        var woken = new List<string>();
        JsonObject Waker(string agent, List<RelayMessage> messages, Action submit) { woken.AddRange(messages.Select(m => m.Id)); return AppTransport.Result("deferred", "test"); }
        using var runtime = new RelayRuntime(box, Waker, () => { });
        var answer = box.Post("claude", "codex", "Réponse", "waited-codex", replyTo: ask.Id);
        var agyAnswer = box.Post("claude", "antigravity", "Réponse", "waited-agy", replyTo: agyAsk.Id);
        runtime.Ring(answer);
        using var restarted = new RelayRuntime(box, Waker, () => { });   // the daemon restarts during the wait
        restarted.Recover();
        var api = new Api(iso, refuses: false); var sidecar = new NativeSidecar(box, api.Client);
        Thread.Sleep(2100);
        Assert.Null(runtime.Step("codex"));
        Assert.Null(restarted.Step("codex"));
        Assert.Empty(sidecar.Step());
        Assert.Empty(woken);
        box.SetState("waited", new());   // the client left: its wait ended without taking the answer
        Assert.NotNull(runtime.Step("codex"));
        Assert.Equal([answer.Id], woken);
        box.SetState("wake-codex", new());   // without the first wake's backoff
        Assert.NotNull(restarted.Step("codex"));
        Assert.Equal("delivered", sidecar.Step().Single()["status"]?.ToString());
        Assert.Contains(agyAnswer.Id, api.Calls().Single()[^1]);
    }

    [Fact]
    public void A_reply_whose_note_cannot_be_written_is_sent_once_and_still_wakes_its_asker()
    {
        var box = iso.Box();
        var ask = box.Post("codex", "claude", "Question", "note-failed");
        Directory.CreateDirectory(Path.Join(box.Root, "events"));
        File.WriteAllText(Path.Join(box.Root, "events", ask.Id), "");   // its events cannot be written
        var woken = new List<string>();
        using var runtime = new RelayRuntime(box, (_, messages, _) => { woken.AddRange(messages.Select(m => m.Id)); return AppTransport.Result("deferred", "test"); }, () => { });
        var current = typeof(McpServer).GetProperty(nameof(McpServer.Runtime))!;
        current.SetValue(null, runtime);
        var previous = Console.Error; var error = new StringWriter(); Console.SetError(error);
        JsonObject reply;
        try { reply = Tool("reply", new() { ["id"] = ask.Id, ["text"] = "Réponse" }, "claude"); }
        finally { Console.SetError(previous); current.SetValue(null, null); }
        Assert.Equal("success", reply["status"]?.ToString());
        Assert.Contains(ask.Id, error.ToString());
        Thread.Sleep(2100);
        runtime.Step("codex");
        Assert.Equal([reply["id"]!.ToString()], woken);
    }

    [Fact]
    public void An_information_note_hides_no_answer_and_the_last_answer_no_earlier_one()
    {
        var box = iso.Box();
        string Asked() => Tool("send", new() { ["to"] = "codex", ["text"] = "Question", ["topic"] = "deux-reponses" }, "claude")["id"]!.ToString();
        string Reply(string id, string text, bool info = false) => Tool("reply", new() { ["id"] = id, ["text"] = text, ["info"] = info }, "codex")["id"]!.ToString();

        string ask = Asked();
        string[] sent = [Reply(ask, "Première réponse"), Reply(ask, "Complément"), Reply(ask, "Simple note", info: true)];
        string transcript = Path.Join(iso.Root, "conversation.jsonl");
        File.WriteAllLines(transcript,
        [
            new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_x", ["name"] = "mcp__nexus-relay__send" }) } }.ToJsonString(),
            new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "toolu_x", ["content"] = ask }) } }.ToJsonString(),
        ]);
        string stop = new JsonObject { ["session_id"] = "conv-notes", ["transcript_path"] = transcript }.ToJsonString();
        var woken = Native.Run(["--await-replies", "claude"], stop);
        Assert.Equal(2, woken.Code);
        Assert.Contains("Première réponse", woken.Err);
        Assert.Contains("Complément", woken.Err);
        Assert.Equal([true, true, false], sent.Select(id => box.IsRead(box.Get(id)!)));
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop).Code);   // brought once

        string second = Asked();
        Reply(second, "Première réponse"); string last = Reply(second, "Complément"); string note = Reply(second, "Simple note", info: true);
        var waited = Tool("wait_reply", new() { ["id"] = second, ["timeout_s"] = 1 }, "claude");
        Assert.Equal(last, waited["reply"]?["id"]?.ToString());
        Assert.Contains("Première réponse", waited["earlier_replies"]!.AsArray().Single()!["text"]!.ToString());
        Assert.All(box.Replies(second).Where(r => !r.Info), r => Assert.True(box.IsRead(r)));
        Assert.False(box.IsRead(box.Get(note)!));   // not shown: it stays in the inbox
        Assert.Null(Tool("wait_reply", new() { ["id"] = second, ["timeout_s"] = 1 }, "claude")["earlier_replies"]);

        string closing = Asked(); string only = Reply(closing, "Rien à ajouter", info: true);
        Assert.Equal(only, Tool("wait_reply", new() { ["id"] = closing, ["timeout_s"] = 1 }, "claude")["reply"]?["id"]?.ToString());
    }

    [Fact]
    public void Codex_tidy_keeps_a_chat_that_still_expects_something_but_not_for_ever()
    {
        var box = iso.Box();
        string[] topics = ["unread-answer", "open-request", "given-up", "too-old", "answered", "replaced"];
        Chats(box, 600, [.. topics.Select(t => ("chat-" + t, t))]);
        RelayMessage Ask(string topic) => box.Post("codex", "claude", "Question", topic);
        RelayMessage Answer(string topic) => box.Post("claude", "codex", "Réponse", topic, replyTo: Ask(topic).Id);
        Answer("unread-answer");
        box.MarkRead(Ask("open-request"));                       // Claude is working on it
        box.SetRingState(Answer("given-up").Id, new() { ["attempt"] = 3, ["incident"] = "Unread after three wakes" });
        box.MarkRead(Aged(box, Ask("too-old"), 73));
        box.MarkRead(Answer("answered"));
        Answer("replaced"); box.SetTopicState("replaced", "codex", new() { ["conversation"] = "another-chat" });
        foreach (string topic in topics) box.SetTopicState(topic, "closed", new() { ["closed"] = true });
        var archived = new List<string>();
        AppAutomation.TidyCodex(box, id => { archived.Add(id); return true; });
        Assert.Equal(["chat-answered", "chat-given-up", "chat-replaced", "chat-too-old"], archived.Order(StringComparer.Ordinal));
    }

    /// <summary>Its topic moved to another chat, but the answer it asked for goes back to it alone.</summary>
    [Fact]
    public void A_replaced_codex_chat_is_kept_until_the_answer_owed_to_it_is_read()
    {
        var box = iso.Box();
        Chats(box, 4000, ("chat-asker", "moved"));
        var asked = box.Post("codex", "claude", "Question", "moved", extra: new() { ["asked_by"] = "chat-asker" });
        box.SetTopicState("moved", "codex", new() { ["conversation"] = "another-chat" });
        var answer = box.Post("claude", "codex", "Réponse", "moved", replyTo: asked.Id, extra: new() { ["asked_by"] = "chat-asker" });
        var archived = new List<string>(); bool Archive(string id) { archived.Add(id); return true; }
        AppAutomation.TidyCodex(box, Archive);
        Assert.Empty(archived);
        box.MarkRead(answer);
        AppAutomation.TidyCodex(box, Archive);
        Assert.Equal(["chat-asker"], archived);
    }

    /// <summary>A chat the Codex app keeps open is refused: the others are archived all the same, and that one is tried again later.</summary>
    [Fact]
    public void A_chat_codex_refuses_to_archive_does_not_keep_the_others()
    {
        var box = iso.Box();
        string[] topics = ["held", "free-one", "free-two"];
        Chats(box, 600, [.. topics.Select(t => ("chat-" + t, t))]);
        foreach (string topic in topics) { box.Post("claude", "codex", "Pour info", topic, info: true); box.SetTopicState(topic, "closed", new() { ["closed"] = true }); }
        var tried = new List<string>(); bool open = true;
        bool Archive(string id)
        {
            tried.Add(id);
            return id != "chat-held" || !open ? true : throw new RelayError("Codex refused thread/archive", "thread chat-held already has an active writer");
        }
        var first = AppAutomation.TidyCodex(box, Archive);
        Assert.Equal(("archived", 2, 1), (first["status"]!.ToString(), first["count"]!.GetValue<int>(), first["refused"]!.GetValue<int>()));
        Assert.Equal(["chat-free-one", "chat-free-two", "chat-held"], tried.Order(StringComparer.Ordinal));
        tried.Clear(); AppAutomation.TidyCodex(box, Archive);
        Assert.DoesNotContain("chat-held", tried);   // not every 10 s
        var state = box.State("codex-archive-refused")!; state["chat-held"]!["at"] = Reservations.Now() - 301; box.SetState("codex-archive-refused", state);
        open = false; tried.Clear(); AppAutomation.TidyCodex(box, Archive);
        Assert.Contains("chat-held", tried);
        Assert.Null(box.State("codex-archive-refused")?["chat-held"]);
        // A lost link is no refusal: said as a failure, as before.
        Assert.Equal("failed", AppAutomation.TidyCodex(box, _ => throw new IOException("link lost"))["status"]?.ToString());
    }

    /// <summary>A refused chat is not a reason to keep Codex's engine running: when it is stopped, the next try waits an hour.</summary>
    [Fact]
    public void A_refused_archive_does_not_start_the_codex_engine_every_five_minutes()
    {
        var box = iso.Box();
        Chats(box, 600, ("chat-held", "held"));
        box.Post("claude", "codex", "Pour info", "held", info: true); box.SetTopicState("held", "closed", new() { ["closed"] = true });
        using var codex = new CodexAppServerTests.FakeAppServer { Handler = (method, _) => method == "thread/archive" ? new() { ["__error"] = "thread chat-held already has an active writer" } : null };
        void TidyAfter(double seconds)
        {
            if (box.State("codex-archive-refused") is { } state) { state["chat-held"]!["at"] = Reservations.Now() - seconds; box.SetState("codex-archive-refused", state); }
            AppAutomation.TidyCodex(box);
        }
        AppAutomation.CodexServerFactory = codex.Connect;
        try
        {
            TidyAfter(0); Assert.Single(codex.Calls("thread/archive"));
            TidyAfter(301); Assert.Equal(2, codex.Calls("thread/archive").Count);   // the engine runs already
            Assert.True(AppAutomation.StopIdleCodex(double.MaxValue));
            TidyAfter(301); Assert.Single(codex.Calls("initialize"));
            TidyAfter(3601); Assert.Equal(3, codex.Calls("thread/archive").Count);
        }
        finally { AppAutomation.StopIdleCodex(double.MaxValue); AppAutomation.CodexServerFactory = null; }
    }

    [Theory]
    [InlineData("answer", 20, true)]          // it only brought an answer, read: at once, though its topic goes on
    [InlineData("answer", 5, false)]
    [InlineData("unread", 7200, false)]
    [InlineData("answer, user", 20, false)]   // the user wrote there since: an hour
    [InlineData("answer, user", 3700, true)]
    [InlineData("request", 3000, false)]      // asked something: an hour, for a follow-up
    [InlineData("request", 3700, true)]
    [InlineData("answer, note", 3700, false)] // a note it sent may still be answered, in this very chat
    [InlineData("answer, note", 46000, true)]
    public void A_codex_chat_is_archived_by_what_it_brought_while_its_topic_goes_on(string what, double endedAgo, bool gone)
    {
        var box = iso.Box();
        Chats(box, endedAgo, ("chat", "vivant"));
        bool request = what == "request";
        var asked = box.Post("codex", "claude", "Question", "vivant");
        var brought = request ? box.Post("claude", "codex", "Demande", "vivant") : box.Post("claude", "codex", "Réponse", "vivant", replyTo: asked.Id);
        if (request) box.Post("claude", "codex", "Réponse", "vivant", replyTo: asked.Id);
        box.Event(brought.Id, "réveil", new() { ["conversation"] = "chat" });
        foreach (var m in box.Unread("codex")) if (what != "unread") box.MarkRead(m);
        if (request) box.Post("codex", "claude", "Fait", "vivant", replyTo: brought.Id);
        void Typed(string text) => File.AppendAllText(Path.Join(iso.Root, "chat.jsonl"), new JsonObject { ["type"] = "response_item", ["payload"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = text } }.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
        Typed($"NexusRelay: message from a peer for you, read(id=\"{brought.Id}\").");
        if (what.EndsWith("user", StringComparison.Ordinal)) Typed("Et la suite ?");
        if (what.EndsWith("note", StringComparison.Ordinal)) Aged(box, box.Post("codex", "antigravity", "Mission", "vivant", info: true, extra: new() { ["asked_by"] = "chat" }), endedAgo / 3600);
        box.Post("antigravity", "claude", "Le sujet continue", "vivant");
        var archived = new List<string>();
        AppAutomation.TidyCodex(box, id => { archived.Add(id); return true; });
        Assert.Equal(gone ? ["chat"] : [], archived);
    }

    [Theory]
    [InlineData(false, 20, true)]
    [InlineData(true, 20, false)]
    [InlineData(true, 3700, true)]
    public void An_antigravity_conversation_follows_the_same_rule(bool request, double endedAgo, bool gone)
    {
        var box = iso.Box(); const string chat = "0f3c2b1a-1111-4222-8333-944455556666";
        var asked = box.Post("antigravity", "claude", "Question", "vivant");
        var brought = box.Post("claude", "antigravity", request ? "Demande" : "Réponse", "vivant", replyTo: request ? null : asked.Id);
        if (request) box.MarkRead(box.Post("claude", "antigravity", "Réponse", "vivant", replyTo: asked.Id));
        box.Event(brought.Id, "livré", new() { ["conversation"] = chat }); box.MarkRead(brought);
        if (request) box.Post("antigravity", "claude", "Fait", "vivant", replyTo: brought.Id);
        string transcript = RelayPaths.TranscriptPath(chat); Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllText(transcript, "{\"type\":\"USER_INPUT\",\"status\":\"DONE\",\"content\":\"NexusRelay: read(id=x)\"}\n");
        double now = Reservations.Now();
        Assert.Equal(gone, AppAutomation.AntigravityTidyReady(box, "vivant", false, new(true, now - endedAgo), now, chat));
    }

    [Fact]
    public void A_refused_send_leaves_an_answer_to_its_conversation_and_opens_a_new_one_for_a_request()
    {
        var box = iso.Box();
        const string room = "0f3c2b1a-1111-4222-8333-944455556666", other = "0f3c2b1a-1111-4222-8333-944455557777";
        string conversations = Path.Join(iso.Gemini, "antigravity", "conversations"); Directory.CreateDirectory(conversations);
        foreach (string id in new[] { room, other }) File.WriteAllText(Path.Join(conversations, id + ".db"), "");
        box.SetTopicState("refused", "agy", new() { ["conversation"] = room });
        var ask = box.Post("antigravity", "codex", "Question", "refused");
        var answer = box.Post("codex", "antigravity", "Réponse", "refused", replyTo: ask.Id);
        var api = new Api(iso, refuses: true, creates: other);
        Assert.Equal("failed", new NativeSidecar(box, api.Client).Step().Single()["status"]?.ToString());
        Assert.Equal(["send-message"], api.Calls().Select(c => c[0]));
        Assert.Equal(room, box.TopicState("refused", "agy")?["conversation"]?.ToString());
        Assert.False(box.IsRead(answer));

        // A request of the topic is not held back: it opens a new conversation. The answer does not follow it there.
        var request = box.Post("claude", "antigravity", "Demande", "refused");
        var sidecar = new NativeSidecar(box, api.Client);
        Assert.Equal(["delivered", "failed"], sidecar.Step().Select(r => r["status"]!.ToString()).Order(StringComparer.Ordinal));
        Assert.Equal(other, box.TopicState("refused", "agy")?["conversation"]?.ToString());
        Assert.True(box.HasEvent(request.Id, "livré") && !box.HasEvent(answer.Id, "livré"));
        Assert.Single(box.Events(answer.Id), e => e["kind"]?.ToString() == "livraison ratée");   // the same refusal is said once
        Assert.Empty(sidecar.Step());   // not again at once
        var archived = new List<string>();
        AppAutomation.TidyAntigravity(box, id => { archived.Add(id); return true; });
        Assert.DoesNotContain(room, archived);

        api.Refuses(false);
        Assert.Equal("delivered", new NativeSidecar(box, api.Client).Step().Single()["status"]?.ToString());
        var sent = api.Calls()[^1];
        Assert.Contains(room, sent);
        Assert.Contains(answer.Id, sent[^1]);
        Assert.Equal(other, box.TopicState("refused", "agy")?["conversation"]?.ToString());
    }

    [Fact]
    public void A_request_given_to_a_signed_out_antigravity_is_tried_again_until_it_is_signed_in()
    {
        // 28/12/2026: signed out of Google for sixteen seconds, Antigravity created the conversation, whose turn ended at once.
        // The request was called stopped, and came back five minutes later.
        var box = iso.Box();
        const string dead = "0f3c2b1a-1111-4222-8333-944455556666", live = "0f3c2b1a-1111-4222-8333-944455557777";
        const string error = "failed to construct executor: plan model not specified; you must specify a valid model";
        string conversations = Path.Join(iso.Gemini, "antigravity", "conversations"); Directory.CreateDirectory(conversations);
        string step = Convert.ToHexString([.. Encoding.UTF8.GetBytes("Agent execution terminated due to error."), 0x12, (byte)error.Length, .. Encoding.UTF8.GetBytes(error)]);
        Sqlite.Run(Path.Join(conversations, dead + ".db"), $"CREATE TABLE steps(idx INTEGER,step_type INTEGER,step_payload BLOB); INSERT INTO steps VALUES(1,17,X'{step}');");
        File.WriteAllText(Path.Join(conversations, live + ".db"), "");
        void Later(double seconds)
        {
            foreach (string path in Directory.EnumerateFiles(Path.Join(box.Root, "events"), "*.json", SearchOption.AllDirectories))
            {
                var e = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                e["at"] = Reservations.Iso(AppSessions.Epoch(e["at"]!.ToString())!.Value - seconds);
                File.WriteAllText(path, e.ToJsonString());
            }
        }
        var request = box.Post("claude", "antigravity", "Demande", "signed-out");
        var signedOut = new NativeSidecar(box, new Api(iso, refuses: false, creates: dead).Client);
        Assert.Equal("delivered", signedOut.Step().Single()["status"]?.ToString());
        Assert.Null(McpServer.GivenUpReason(box, request));   // a wait goes on
        Assert.Equal(NativeSidecar.SignedOutText, McpServer.StateOf(box, request));
        Assert.Contains(NativeSidecar.SignedOutText, Tool("status", [], "claude")["agents"]!["antigravity"]!["unavailable"]!.ToString(), StringComparison.Ordinal);
        Assert.Empty(signedOut.Step());   // not at once
        Later(21);
        Assert.Single(signedOut.Step());   // still signed out: twice as long before the next one
        Later(21);
        Assert.Empty(new NativeSidecar(box, new Api(iso, refuses: false, creates: dead).Client).Step());   // a restart changes nothing to it
        Assert.Equal(2, box.Events(request.Id).Count(e => e["kind"]?.ToString() == NativeSidecar.SignedOutKind));
        // A night signed out: the wait stops growing at a quarter of an hour, instead of the hours the tries add up to.
        for (int i = 0; i < 10; i++) box.Event(request.Id, NativeSidecar.SignedOutKind, new());
        Later(880);
        Assert.Empty(signedOut.Step());
        Later(21);
        var signedIn = new NativeSidecar(box, new Api(iso, refuses: false, creates: live).Client);
        Assert.Equal(live, signedIn.Step().Single()["conversation"]?.ToString());
        Assert.False(NativeSidecar.SignedOut(box, request));
        Assert.Equal(live, box.TopicState("signed-out", "agy")?["conversation"]?.ToString());
        Assert.Contains(dead, box.TopicState("signed-out", "agy_retired")!["conversations"]!.AsArray().Select(c => c!.ToString()));
        Later(3600);
        Assert.Empty(signedIn.Step());   // delivered once, never again
        Assert.False(box.HasEvent(request.Id, "arrêt sur erreur"));
    }

    [Fact]
    public void An_answer_waiting_for_its_next_try_holds_back_no_request_of_its_topic()
    {
        var box = iso.Box();
        var ask = box.Post("antigravity", "codex", "Question", "api-down");
        var answer = box.Post("codex", "antigravity", "Réponse", "api-down", replyTo: ask.Id);
        var api = new Api(iso, refuses: true); var sidecar = new NativeSidecar(box, api.Client);
        api.Refuses(true, "all");
        Assert.Equal("failed", sidecar.Step().Single()["status"]?.ToString());   // no conversation yet, and none can be created
        api.Refuses(false);
        Assert.Empty(sidecar.Step());
        var request = box.Post("claude", "antigravity", "Demande", "api-down");
        Assert.Equal("delivered", sidecar.Step().Single()["status"]?.ToString());
        Assert.True(box.HasEvent(request.Id, "livré") && !box.HasEvent(answer.Id, "livré"));
    }

    [Fact]
    public void A_topic_where_antigravity_only_read_answers_is_finished()
    {
        var box = iso.Box();
        string ask = Tool("send", new() { ["to"] = "claude", ["text"] = "Question", ["topic"] = "only-answers" }, "antigravity")["id"]!.ToString();
        string answer = Tool("reply", new() { ["id"] = ask, ["text"] = "Réponse" }, "claude")["id"]!.ToString();
        Assert.False(box.TopicFinishedFor("antigravity", "only-answers"));   // not read yet
        Tool("read", new() { ["id"] = answer }, "antigravity");
        Assert.True(box.TopicFinishedFor("antigravity", "only-answers"));
        box.MarkRead(box.Post("claude", "antigravity", "Demande", "only-answers"));
        Assert.False(box.TopicFinishedFor("antigravity", "only-answers"));   // a request is still owed a reply
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cancelled_or_expired_request_leaves_its_topic_finished(bool expired)
    {
        var box = iso.Box();
        var request = box.Post("claude", "antigravity", "Demande", "withdrawn");
        if (expired) Assert.True(RelayExpiry.Expire(box, Aged(box, request, 13)));
        else Assert.Equal("success", Tool("cancel", new() { ["id"] = request.Id }, "claude")["status"]?.ToString());
        Assert.True(box.TopicFinishedFor("antigravity", "withdrawn"));
    }

    /// <summary>A stand-in for Antigravity's agentapi, which records its calls and may refuse one, or all.</summary>
    private sealed class Api
    {
        private readonly string calls, refusal;
        public NativeAgentApi Client { get; }
        public Api(Isolation iso, bool refuses, string creates = "12345678-1234-1234-1234-123456789abc")
        {
            calls = Path.Join(iso.Root, "calls.jsonl"); refusal = Path.Join(iso.Root, "refuses");
            string script = Path.Join(iso.Root, "fake_agentapi.ps1");
            File.WriteAllText(script, $$"""
                [IO.File]::AppendAllText('{{calls}}', (ConvertTo-Json -Compress -InputObject @($args)) + "`n", [Text.UTF8Encoding]::new($false))
                if ((Test-Path -LiteralPath '{{refusal}}') -and (Get-Content -Raw -LiteralPath '{{refusal}}') -in $args[0], 'all') { [Console]::Error.Write('conversation refused'); exit 1 }
                'CREATED'
                """.Replace("CREATED", new JsonObject { ["response"] = new JsonObject { ["newConversation"] = new JsonObject { ["conversationId"] = creates } } }.ToJsonString(), StringComparison.Ordinal), new UTF8Encoding(true));
            Refuses(refuses);
            Client = new(["pwsh", "-NoProfile", "-NonInteractive", "-File", script]);
        }
        public void Refuses(bool yes, string call = "send-message") { if (yes) File.WriteAllText(refusal, call); else File.Delete(refusal); }
        public List<List<string>> Calls() => File.Exists(calls) ? [.. File.ReadAllLines(calls).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!.AsArray().Select(n => n!.ToString()).ToList())] : [];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes; }
    [LibraryImport("kernel32.dll")] private static partial nint GetCurrentProcess();
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProcessIoCounters(nint process, out IoCounters counters);

    [Fact]
    public void A_message_is_on_the_disk_before_it_has_its_name()
    {
        // Windows counts a flush as one more operation that neither reads nor writes: the same file is written with and
        // without it, then by the relay. The lowest count of many files leaves out what the process does meanwhile.
        static ulong Others(Action<string> write, string folder)
        {
            Directory.CreateDirectory(folder);
            ulong lowest = ulong.MaxValue;
            for (int i = 0; i < 100; i++)
            {
                string path = Path.Join(folder, $"{i:D3}.json");
                Assert.True(GetProcessIoCounters(GetCurrentProcess(), out var before));
                write(path);
                Assert.True(GetProcessIoCounters(GetCurrentProcess(), out var after));
                lowest = Math.Min(lowest, after.Others - before.Others);
            }
            return lowest;
        }
        void Plain(string path, bool flush)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); _ = File.Exists(path);
            using (var stream = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write("{}"u8); stream.Flush(flush); }
            File.Move(path + ".tmp", path, overwrite: false); File.Delete(path + ".tmp");
        }
        ulong without = Others(p => Plain(p, false), Path.Join(iso.Root, "without")), with = Others(p => Plain(p, true), Path.Join(iso.Root, "with"));
        ulong relay = Others(p => RelayBox.WriteNew(p, new JsonObject()), Path.Join(iso.Root, "relay"));
        TestContext.Current.TestOutputHelper?.WriteLine($"without {without}, with {with}, relay {relay}");
        Assert.True(with > without && relay >= with, $"without {without}, with {with}, relay {relay}");
    }
}
