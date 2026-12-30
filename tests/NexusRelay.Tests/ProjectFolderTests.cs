using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>
/// The agent called wakes in the asker's folder. Stand-ins only: an in-process Codex app server, a local server for
/// Antigravity's Conversation API, a script for its agentapi, a pipe for Claude. No real app, thread or account.
/// </summary>
public sealed class ProjectFolderTests : IDisposable
{
    private const string Session = "local_01234567-89ab-cdef-0123-456789abcdef";
    private readonly Isolation iso = new();
    private readonly CodexAppServerTests.FakeAppServer codex = new();
    private readonly RelayBox box;
    private readonly string one, two;
    private bool engineTrusts = true;

    public ProjectFolderTests()
    {
        one = Folder("Un"); two = Folder("Deux");
        iso.Set("NEXUS_RELAY_CLAUDE_SESSIONS", Path.Join(iso.Root, "claude-sessions")); iso.Set("NEXUS_RELAY_CLAUDE_PROJECT", Path.Join(iso.Root, "claude-projet"));
        iso.Set("NEXUS_RELAY_HOST", "all"); iso.Set("NEXUS_RELAY_LANG", "en"); iso.Set("CLAUDE_PROJECT_DIR", null);
        iso.Set("ANTIGRAVITY_LS_ADDRESS", null); iso.Set("ANTIGRAVITY_CSRF_TOKEN", null);
        box = new RelayBox();
        codex.Handler = (method, p) => method switch
        {
            "config/read" => new() { ["config"] = new JsonObject { ["projects"] = engineTrusts ? new JsonObject { [one] = Trusted(), [two] = Trusted() } : new JsonObject() } },
            "thread/unsubscribe" => Released(p["threadId"]!.ToString()),
            _ => null,
        };
        AppAutomation.CodexServerFactory = () => codex.Connect();
    }
    public void Dispose()
    {
        AppAutomation.StopIdleCodex(double.MaxValue); AppAutomation.CodexServerFactory = null;
        codex.Dispose(); iso.Dispose();
    }

    /// <summary>The engine says the thread is closed around its answer.</summary>
    private JsonObject Released(string thread)
    {
        codex.Send(new JsonObject { ["method"] = "thread/closed", ["params"] = new JsonObject { ["threadId"] = thread } });
        return new() { ["status"] = "unsubscribed" };
    }
    private static JsonObject Trusted() => new() { ["trust_level"] = "trusted" };
    private string Folder(string name) => Directory.CreateDirectory(Path.Join(iso.Root, name)).FullName;
    private string Config => Path.Join(iso.CodexHome, "config.toml");
    private void Trust(params string[] folders)
    {
        Directory.CreateDirectory(iso.CodexHome);
        File.WriteAllText(Config, string.Concat(folders.Select(f => $"[projects.'{f}']\ntrust_level = \"trusted\"\n")));
    }
    private void Project(string id, string folder, bool git = false, string? second = null)
    {
        string folders = Directory.CreateDirectory(Path.Join(iso.Gemini, "config", "projects")).FullName;
        JsonNode Resource(string of) { var uri = new JsonObject { ["folderUri"] = "file:///" + of.Replace('\\', '/').Replace(":", "%3A") }; return git ? new JsonObject { ["gitFolder"] = uri } : uri; }
        File.WriteAllText(Path.Join(folders, id + ".json"), new JsonObject { ["id"] = id, ["projectResources"] = new JsonObject { ["resources"] = new JsonArray(new[] { folder, second }.OfType<string>().Select(Resource).ToArray()) } }.ToJsonString());
    }
    /// <summary>What Codex's own database says of a thread, its turn over.</summary>
    private void Row(string id, string cwd)
    {
        string journal = Path.Join(iso.Root, $"rollout-{id}.jsonl");
        File.WriteAllText(journal, "{\"timestamp\":\"2026-12-16T10:00:00.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n{\"timestamp\":\"2026-12-16T10:00:03.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\"}}\n");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "CREATE TABLE IF NOT EXISTS threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE IF NOT EXISTS thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"DELETE FROM threads WHERE id={Sqlite.Q(id)}; INSERT INTO threads(id,rollout_path,cwd,archived) VALUES({Sqlite.Q(id)},{Sqlite.Q(journal)},{Sqlite.Q(@"\\?\" + cwd)},0);");
    }
    private static JsonObject Tool(string name, JsonObject args, string me, JsonObject? meta = null) => McpServer.CallToolPayload(name, args, me, meta);
    private static JsonObject Send(string to, string me, JsonObject? meta = null, string topic = "projet", string? repo = null)
    {
        var args = new JsonObject { ["to"] = to, ["text"] = "Question", ["topic"] = topic };
        if (repo is not null) args["repo"] = repo;
        var sent = Tool("send", args, me, meta);
        Assert.True(sent["id"] is not null, sent.ToJsonString());
        return sent;
    }
    private RelayMessage Get(JsonObject sent) => box.Get(sent["id"]!.ToString())!;
    private int calls;
    /// <summary>What Claude Code sends with a call, once its PreToolUse hook ran in a session opened in that folder.</summary>
    private JsonObject FromClaude(string folder)
    {
        string id = $"toolu_{++calls}";
        var ran = Native.Run(["--edit-guard", "claude"], new JsonObject { ["session_id"] = "conv-" + calls, ["tool_use_id"] = id, ["tool_name"] = "mcp__plugin_nexus-relay_nexus-relay__send", ["cwd"] = iso.Root }.ToJsonString(), env: new Dictionary<string, string?> { ["CLAUDE_PROJECT_DIR"] = folder.Replace('\\', '/') });
        Assert.Equal((0, ""), (ran.Code, ran.Out));
        return new() { [ToolCaller.MetaKey] = id };
    }
    private static JsonObject FromCodex(string thread) => new() { ["threadId"] = thread };
    private static JsonObject FromAntigravity(params string[] folders) => new() { [ProjectFolder.AntigravityFolders] = new JsonArray(folders.Select(f => (JsonNode)f).ToArray()) };
    private JsonObject? Round(string agent) { using var runtime = new RelayRuntime(box, tidy: () => { }); runtime.Recover(); return runtime.Step(agent); }
    private void Notify(string method, string thread, string turn) => codex.Send(new JsonObject { ["method"] = method, ["params"] = new JsonObject { ["threadId"] = thread, ["turn"] = new JsonObject { ["id"] = turn, ["status"] = "completed" } } });
    private void TurnEnds(string thread, string turn) { Notify("turn/completed", thread, turn); Wait.Until(() => !AppAutomation.CodexTurnRunning(thread), what: "the end of the turn"); }
    private string[] Opened => codex.Calls("thread/start").Select(c => c["params"]!["cwd"]!.ToString()).ToArray();
    private void Said(JsonObject sent, string to, string reason)
    {
        var message = Get(sent);
        string shown = Tool("read", new() { ["id"] = message.Id }, to)["message"]!["project"]!.ToString();
        Assert.StartsWith("Not in the project " + message.ExtraObj["folder"], shown); Assert.Contains(reason, shown); Assert.EndsWith(" Handled in the general room.", shown);
        Assert.Equal(shown, Tool("track", new() { ["id"] = message.Id }, message.Sender)["project"]?.ToString());
        Assert.Equal(message.ExtraObj["folder"]?.ToString(), Tool("read", new() { ["id"] = message.Id }, to)["message"]!["project_root"]?.ToString());
    }

    // --- Whose folder

    [Fact]
    public void Each_conversation_of_each_app_gives_its_own_folder()
    {
        Trust(one, two); Row("t-un", one); Row("t-deux", two);
        foreach (string folder in new[] { one, two })
        {
            Assert.Equal(folder, Get(Send("codex", "claude", FromClaude(folder))).ExtraObj["folder"]?.ToString(), ignoreCase: true);
            Assert.Equal(folder, Get(Send("claude", "codex", FromCodex(folder == one ? "t-un" : "t-deux"))).ExtraObj["folder"]?.ToString(), ignoreCase: true);
            Assert.Equal(folder, Get(Send("codex", "antigravity", FromAntigravity("file:///" + folder.Replace('\\', '/')))).ExtraObj["folder"]?.ToString(), ignoreCase: true);
            Assert.Equal(folder, Get(Send("codex", "antigravity", FromAntigravity(folder))).ExtraObj["folder"]?.ToString(), ignoreCase: true);
        }
        Assert.Equal(two, Get(Send("codex", "claude", FromClaude(one), repo: two)).ExtraObj["folder"]?.ToString(), ignoreCase: true);
    }

    [Fact]
    public void Without_a_sure_folder_everything_stays_as_before()
    {
        string vault = Folder("coffre"); iso.Set("NEXUS_RELAY_VAULTS", vault);
        Row("t-un", Directory.CreateDirectory(Path.Join(iso.Home, "Documents", "Codex", "2026-12-26", "salut")).FullName);   // a Codex chat without a project
        foreach (var meta in new JsonObject?[] { null, new(), FromClaude(vault), FromClaude(iso.Home), FromClaude(Path.GetPathRoot(one)!), FromClaude(Directory.CreateDirectory(Path.Join(iso.Relay, "x")).FullName), FromClaude(one + "-absent") })
            General(Send("codex", "claude", meta));
        General(Send("claude", "codex", FromCodex("t-un"))); General(Send("claude", "codex", FromCodex("inconnu")));
        General(Send("codex", "antigravity", FromAntigravity(one, two)));
        General(Send("codex", "claude", FromClaude(two), topic: "selftest"));
        Assert.Equal("started", AppAutomation.WakeCodex(box, box.Unread("codex").Where(m => m.Topic == "projet").ToList())["status"]?.ToString());
        Assert.Equal([CodexSpace.Configured()["path"]!.ToString()], Opened);
        Assert.Empty(codex.Calls("config/read"));
        iso.Set("NEXUS_RELAY_CODEX_WORKSPACE", one); Assert.Null(ProjectFolder.Refusal(box, "codex", one)); iso.Set("NEXUS_RELAY_CODEX_WORKSPACE", null);   // the general room is already there
        Assert.Equal("thread-1", box.TopicState("projet", "codex")?["conversation"]?.ToString());
        Assert.Equal(["codex.json"], Directory.EnumerateFiles(Path.Join(box.Root, "topics", "projet")).Select(Path.GetFileName));
        void General(JsonObject sent)
        {
            Assert.Null(sent["project"]);
            Assert.DoesNotContain(Get(sent).ExtraObj, e => e.Key is "folder" or "project_root" or "outside");
        }
    }

    [Fact]
    public void A_known_folder_that_cannot_serve_is_said_to_both_sides()
    {
        // An explicit repo that is no project.
        var sent = Send("codex", "claude", repo: iso.Home);
        Assert.Contains("the user profile", sent["project"]?.ToString());
        Assert.StartsWith("Not in the project " + iso.Home, sent["project"]!.ToString());
        Assert.Equal("started", Round("codex")!["status"]?.ToString());
        Assert.Equal([CodexSpace.Configured()["path"]!.ToString()], Opened);
        Assert.Equal(sent["project"]!.ToString(), Tool("read", new() { ["id"] = sent["id"]!.ToString() }, "codex")["message"]!["project"]?.ToString());

        // A Codex thread in a folder Codex does not trust, or whose settings cannot be read then: each recipient judges for itself.
        Row("t-un", one); Row("t-deux", two); Project("p1", one);
        foreach (string settings in new[] { "", "= not toml" })
        {
            Directory.CreateDirectory(iso.CodexHome); File.WriteAllText(Config, settings);
            var held = Send("antigravity", "codex", FromCodex("t-un"));
            Assert.Null(held["project"]); Assert.Equal(one, Get(held).ExtraObj["folder"]?.ToString(), ignoreCase: true);
            Assert.Contains("no Antigravity project holds this folder", Send("antigravity", "codex", FromCodex("t-deux"))["project"]?.ToString());
        }
    }

    // --- Codex

    [Fact]
    public void The_askers_project_hosts_a_review_of_a_separate_repository_without_granting_trust()
    {
        Trust(one);
        string before = File.ReadAllText(Config);
        Directory.CreateDirectory(Path.Join(two, ".git"));
        var sent = Send("codex", "claude", FromClaude(one), repo: two);
        Assert.Null(sent["project"]);
        Assert.Equal("started", Round("codex")!["status"]!.ToString());
        Assert.Equal(one, Assert.Single(Opened), ignoreCase: true);
        var read = Tool("read", new() { ["id"] = sent["id"]!.ToString() }, "codex")["message"]!;
        Assert.Equal(two, read["working_folder"]!.ToString());
        Assert.Equal(before, File.ReadAllText(Config));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Follow_up_uses_the_original_codex_queue_or_the_approved_parent(bool accepted)
    {
        string sub = Folder(@"Un\case");
        Trust(one); Row("first", one);
        Send("claude", "codex", FromCodex("first"), repo: sub);
        var old = codex.Handler;
        codex.Handler = (method, p) => method == "thread/queue/add" ? accepted
            ? new() { ["queuedSubmission"] = new JsonObject { ["id"] = "entry" } } : new() { ["__error"] = "refused" }
            : old!(method, p);
        var follow = Get(Send("codex", "claude", repo: sub));
        Assert.Equal(sub, follow.ExtraObj["project_root"]!.ToString());
        Assert.Equal("first", follow.Continuation);
        Assert.Equal(accepted ? "handed" : "started", Round("codex")!["status"]!.ToString());
        var added = Assert.Single(codex.Calls("thread/queue/add"))["params"]!;
        Assert.Equal("first", added["threadId"]!.ToString());
        Assert.Contains(follow.Id, added["input"]![0]!["text"]!.ToString());
        Assert.Empty(codex.Calls("thread/resume"));
        if (accepted) Assert.Empty(Opened);
        else
        {
            Assert.Equal(one, Assert.Single(Opened));
            Assert.Equal("projet · case", Assert.Single(codex.Calls("thread/name/set"))["params"]!["name"]!.ToString());
        }
        Assert.Null(Round("codex"));
        Assert.Single(codex.Calls("thread/queue/add"));
        Assert.Equal(sub, Tool("read", new() { ["id"] = follow.Id }, "codex")["message"]!["working_folder"]!.ToString());
    }

    [Fact]
    public void Ambiguous_origins_siblings_denials_and_nested_repositories_never_inherit_a_user_chat()
    {
        Trust(one); Row("first", one); Row("second", one);
        string sub = Folder(@"Un\case"), other = Folder(@"Un\other");
        Send("claude", "codex", FromCodex("first"), repo: sub);
        Assert.Null(Get(Send("codex", "claude", repo: other)).Continuation);
        Send("claude", "codex", FromCodex("second"), repo: sub);
        Assert.Null(Get(Send("codex", "claude", repo: sub)).Continuation);
        Directory.CreateDirectory(Path.Join(other, ".git"));
        Assert.NotNull(Send("codex", "claude", repo: other)["project"]);
        File.AppendAllText(Config, $"[projects.'{sub}']\ntrust_level = \"untrusted\"\n");
        Assert.NotNull(Send("codex", "claude", repo: sub)["project"]);
        Assert.NotNull(Send("codex", "claude", FromClaude(one), repo: sub)["project"]);
        Assert.NotNull(Send("codex", "claude", FromClaude(one), repo: other)["project"]);
        Assert.NotNull(Send("codex", "claude", FromClaude(two), repo: sub)["project"]);
    }

    [Fact]
    public void A_refused_continuation_returns_to_the_requested_project()
    {
        Trust(one, two); Row("first", one);
        Send("claude", "codex", FromCodex("first"), repo: two);
        var follow = Get(Send("codex", "claude", repo: two));
        Assert.Equal("first", follow.Continuation);
        Assert.Equal("started", Round("codex")!["status"]!.ToString());
        Assert.Single(codex.Calls("thread/queue/add"));
        Assert.Equal(two, Assert.Single(Opened), ignoreCase: true);
    }

    [Theory]
    [InlineData(true)]    // the topic's room still works
    [InlineData(false)]   // Codex refuses to open one
    public void A_refused_continuation_whose_room_is_not_free_is_a_wait_not_an_uncertain_send(bool busy)
    {
        Trust(one); Row("first", one);
        if (busy) { var earlier = Get(Send("codex", "claude", repo: one)); Assert.Equal("thread-1", Round("codex")!["conversation"]?.ToString()); box.MarkRead(earlier); }
        Send("claude", "codex", FromCodex("first"), repo: one);
        var follow = Get(Send("codex", "claude", repo: one));
        Assert.Equal("first", follow.Continuation);
        var usual = codex.Handler!; bool closed = !busy;
        codex.Handler = (method, p) => method == "thread/queue/add" || closed && method == "thread/start" ? new() { ["__error"] = "refused" } : usual(method, p);
        Assert.Equal(busy ? "deferred" : "failed", Round("codex")!["status"]?.ToString());
        Assert.Single(codex.Calls("thread/queue/add"));
        Assert.Empty(box.Claims(follow.Id));

        closed = false;
        if (busy) { TurnEnds("thread-1", "turn-1"); Row("thread-1", one); }
        var wakes = box.State("wake-codex")!; wakes["holds"] = new JsonObject(); box.SetState("wake-codex", wakes);   // its delay is over
        Assert.Equal("started", Round("codex")!["status"]?.ToString());
        Assert.Single(codex.Calls("thread/queue/add"));
    }

    [Fact]
    public void One_topic_in_two_folders_is_two_codex_threads_and_an_answer_returns_to_the_one_that_asked()
    {
        Trust(one, two);
        var first = Get(Send("codex", "claude", FromClaude(one))); var second = Get(Send("codex", "claude", FromClaude(two)));
        Assert.Equal("started", Round("codex")!["status"]?.ToString()); Assert.Equal("started", Round("codex")!["status"]?.ToString());
        // Sent within one second, the two may be woken in either order.
        Assert.Equal(new[] { one, two }.Order(), Opened.Order(), StringComparer.OrdinalIgnoreCase);
        string number = Opened[0].Equals(one, StringComparison.OrdinalIgnoreCase) ? "1" : "2", asker = "thread-" + number;
        Assert.Contains(first.Id, codex.Calls("turn/start").Single(c => c["params"]!["threadId"]!.ToString() == asker)["params"]!["input"]![0]!["text"]!.ToString());
        Assert.Contains(second.Id, codex.Calls("turn/start").Single(c => c["params"]!["threadId"]!.ToString() != asker)["params"]!["input"]![0]!["text"]!.ToString());
        Assert.Equal(2, box.State("wake-codex")!["holds"]!.AsObject().Count);
        Assert.Null(box.TopicState("projet", "codex")); Assert.Null(ProjectFolder.Outside(box, first));

        // The thread of the first folder asks Claude, ends its turn, then gets the answer.
        TurnEnds(asker, "turn-" + number); Row(asker, one);
        var question = Get(Send("claude", "codex", FromCodex(asker)));
        Assert.Equal(asker, question.AskedBy);
        var answer = box.Get(Tool("reply", new() { ["id"] = question.Id, ["text"] = "Answer" }, "claude")["id"]!.ToString())!;
        // The question's file, held by another program at that moment, changes nothing to where its answer goes.
        using (new FileStream(Directory.EnumerateFiles(Path.Join(box.Root, "messages"), question.Id + ".*.json").Single(), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(asker, Round("codex")!["conversation"]?.ToString());
        Assert.Contains(answer.Id, codex.Calls("turn/start")[^1]["params"]!["input"]![0]!["text"]!.ToString());
        Assert.Equal(2, codex.Calls("thread/start").Count);
    }

    [Fact]
    public void A_folder_codex_does_not_trust_is_never_opened_and_its_settings_are_never_written()
    {
        Trust(two); string before = File.ReadAllText(Config);
        var refused = Send("codex", "claude", FromClaude(one));
        Assert.Contains("Codex does not trust this folder", refused["project"]?.ToString());
        File.WriteAllText(Config, "= not toml"); var unreadable = Send("codex", "claude", FromClaude(one), "autre");
        Assert.Contains("Codex's settings cannot be read", unreadable["project"]?.ToString());
        File.WriteAllText(Config, before); engineTrusts = false;   // the file says yes, the engine no: the engine decides
        var denied = Send("codex", "claude", FromClaude(two), "encore");
        Assert.Null(denied["project"]);
        for (int i = 0; i < 3; i++) Assert.Equal("started", Round("codex")!["status"]?.ToString());
        Assert.Null(Round("codex"));
        Assert.All(Opened, cwd => Assert.Equal(CodexSpace.Configured()["path"]!.ToString(), cwd));
        Assert.Equal(3, codex.Calls("turn/start").Count);
        Said(refused, "codex", "Open it once in Codex and approve it."); Said(unreadable, "codex", "Restart Codex"); Said(denied, "codex", "does not trust");
        Assert.Equal(before, File.ReadAllText(Config));
    }

    [Fact]
    public void A_project_codex_refuses_to_open_leaves_the_message_to_the_general_room_in_the_same_wake()
    {
        Trust(one); string? start = "required MCP servers failed to initialize: notes", resume = null;
        var usual = codex.Handler!;
        codex.Handler = (method, p) => method == "thread/start" && p["cwd"]!.ToString().Equals(one, StringComparison.OrdinalIgnoreCase) && start is not null ? new() { ["__error"] = start }
            : method == "thread/resume" && p["threadId"]?.ToString() == "thread-2" && resume is not null ? new() { ["__error"] = resume } : usual(method, p);
        string general = CodexSpace.Configured()["path"]!.ToString();

        var refused = Send("codex", "claude", FromClaude(one));
        Assert.Null(refused["project"]);
        Assert.Equal(("started", "thread-1"), (Round("codex")!["status"]?.ToString(), box.TopicState("projet", "codex")?["conversation"]?.ToString()));
        Assert.Equal([one, general], Opened, StringComparer.OrdinalIgnoreCase); Assert.Single(codex.Calls("turn/start"));
        Assert.Equal("projet · NexusRelay", Assert.Single(codex.Calls("thread/name/set"))["params"]!["name"]!.ToString());
        Said(refused, "codex", "Codex refused to open a chat there (required MCP servers failed to initialize: notes). Open this folder in Codex");
        TurnEnds("thread-1", "turn-1"); Row("thread-1", general); box.MarkRead(Get(refused));

        // The project's thread, once it exists: held elsewhere or still closing, it waits; refused otherwise, the general room.
        start = null; var first = Send("codex", "claude", FromClaude(one));
        Assert.Equal("thread-2", Round("codex")!["conversation"]?.ToString());
        TurnEnds("thread-2", "turn-2"); Row("thread-2", one); box.MarkRead(Get(first));
        var second = Get(Send("codex", "claude", FromClaude(one)));
        foreach (string busy in new[] { "thread thread-2 already has an active writer", "thread thread-2 is closing; retry thread/resume after the thread is closed" })
        {
            resume = busy;
            Assert.Equal("deferred", AppAutomation.WakeCodex(box, [second])["status"]?.ToString()); Assert.Null(ProjectFolder.Outside(box, second));
        }
        resume = "required MCP servers failed to initialize: notes";
        Assert.Equal("thread-1", AppAutomation.WakeCodex(box, [second])["conversation"]?.ToString());
        Assert.Contains("Codex refused to open", ProjectFolder.Outside(box, second)); Assert.Equal(3, codex.Calls("turn/start").Count);
    }

    [Fact]
    public void Trust_is_the_folders_or_its_repositorys_never_a_parents()
    {
        string sub = Folder(@"Un\src"), copy = Folder("copie"); Directory.CreateDirectory(Path.Join(one, ".git"));
        File.WriteAllText(Path.Join(copy, ".git"), $"gitdir: {one.Replace('\\', '/')}/.git/worktrees/copie\n");
        Trust(one);
        Assert.Null(ProjectFolder.Refusal(box, "codex", sub)); Assert.Null(ProjectFolder.Refusal(box, "codex", copy));
        Trust(iso.Root); Assert.NotNull(ProjectFolder.Refusal(box, "codex", one));
        // An Antigravity project on the main repository is not the worktree's.
        Project("p1", one); Assert.NotNull(ProjectFolder.AntigravityProject(sub, out _)); Assert.Null(ProjectFolder.AntigravityProject(copy, out _));
        string moved = one + "-ailleurs"; Trust(one); Directory.Move(one, moved);
        Assert.Contains("no longer there", ProjectFolder.Refusal(box, "codex", one));
    }

    [Fact]
    public void A_codex_thread_is_released_after_its_turn_not_under_a_sub_agent_then_resumed()
    {
        Trust(one);
        var first = Get(Send("codex", "claude", FromClaude(one)));
        Assert.Equal("started", Round("codex")!["status"]?.ToString());
        Notify("turn/started", "enfant", "turn-enfant");
        Assert.Equal(0, AppAutomation.ReleaseCodexThreads());   // its turn runs
        TurnEnds("thread-1", "turn-1");
        Assert.Equal(0, AppAutomation.ReleaseCodexThreads());   // its sub-agent still runs
        Assert.False(AppAutomation.StopIdleCodex(double.MaxValue));
        Notify("turn/completed", "enfant", "turn-enfant");
        Wait.Until(() => AppAutomation.ReleaseCodexThreads() == 1, what: "the release");
        Assert.Equal("thread-1", codex.Calls("thread/unsubscribe").Single()["params"]!["threadId"]?.ToString());
        Assert.Equal(0, AppAutomation.ReleaseCodexThreads());   // once
        Row("thread-1", one);
        Send("codex", "claude", FromClaude(one)); box.MarkRead(first);
        Assert.Equal("started", Round("codex")!["status"]?.ToString());
        Assert.Equal("thread-1", codex.Calls("thread/resume").Single()["params"]!["threadId"]?.ToString()); Assert.Single(Opened);

        // A sub-agent whose end was never heard does not hold the thread for good.
        TurnEnds("thread-1", "turn-2"); Notify("turn/started", "perdu", "turn-perdu"); Thread.Sleep(300);
        Assert.Equal(0, AppAutomation.ReleaseCodexThreads());
        AppAutomation.InterruptSilentTurns(RelayClock.Awake() + AppAutomation.SilentTurnSeconds + 60);
        Assert.Equal(1, AppAutomation.ReleaseCodexThreads());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_message_ready_as_its_threads_turn_ends_wakes_the_thread_just_released(bool project)
    {
        Trust(one); string cwd = project ? one : CodexSpace.Configured()["path"]!.ToString();
        // As the installed engine: a resume is refused for an instant after the release.
        int refusals = 0; var usual = codex.Handler!;
        codex.Handler = (method, p) =>
        {
            if (method == "thread/unsubscribe") refusals = 2;
            return method == "thread/resume" && refusals-- > 0 ? new() { ["__error"] = "thread thread-1 is closing; retry thread/resume after the thread is closed" } : usual(method, p);
        };
        using var runtime = new RelayRuntime(box, tidy: () => { });
        var first = Get(Send("codex", "claude", repo: project ? one : null)); runtime.Recover();
        Assert.Equal("started", runtime.Step("codex")!["status"]?.ToString());
        box.MarkRead(first); Row("thread-1", cwd);
        Send("codex", "claude", repo: project ? one : null); runtime.Recover();
        TurnEnds("thread-1", "turn-1");
        var woken = runtime.Step("codex")!;
        Assert.Single(codex.Calls("thread/unsubscribe"));
        Assert.Equal(("started", "thread-1"), (woken["status"]?.ToString(), woken["conversation"]?.ToString()));
        Assert.Null(box.State("failures")); Assert.Single(Opened);

        // Never closed: the wake waits, without a failure.
        TurnEnds("thread-1", "turn-2"); refusals = int.MaxValue;
        Assert.Equal("deferred", AppAutomation.WakeCodex(box, box.Unread("codex"))["status"]?.ToString());
        Assert.Single(Opened);

        // The user writes in that chat: the wake waits too, in the general room as in a project.
        codex.Handler = (method, p) => method == "thread/resume" ? new() { ["__error"] = "thread thread-1 already has an active writer" } : usual(method, p);
        foreach (var read in box.Unread("codex")) box.MarkRead(read);
        Send("codex", "claude", repo: project ? one : null); var busy = Round("codex")!;
        Assert.Equal("deferred", busy["status"]?.ToString()); Assert.Contains("active writer", busy["reason"]?.ToString());
        Assert.Null(box.State("failures")); Assert.Single(Opened); Assert.Null(ProjectFolder.Outside(box, box.Unread("codex").Single()));

        // The app may keep writing ownership indefinitely. Queue in that same thread when supported.
        var held = codex.Handler!;
        codex.Handler = (method, p) => method == "thread/queue/add" ? new() { ["queuedSubmission"] = new JsonObject { ["id"] = "entry-1" } } : held(method, p);
        box.SetState("wake-codex", new());
        var follow = box.Unread("codex").Single();
        Assert.Equal("handed", Round("codex")!["status"]?.ToString());
        Assert.Equal("thread-1", follow.QueueOwner(box));
        var queued = codex.Calls("thread/queue/add")[^1]["params"]!;
        Assert.Equal("thread-1", queued["threadId"]!.ToString());
        Assert.Contains(follow.Id, queued["input"]![0]!["text"]!.ToString());
        Assert.Null(Round("codex"));
        Assert.Equal(2, codex.Calls("thread/queue/add").Count);
        Assert.Single(Opened);
    }

    /// <summary>A chat of the relay in that folder (the general room without one), its last turn started, and ended or not, so many seconds ago.</summary>
    private string Chat(string id, string? folder, double ago, bool ended = false, string topic = "projet")
    {
        string cwd = folder ?? CodexSpace.Configured()["path"]!.ToString(), journal = Path.Join(iso.Root, $"rollout-{id}.jsonl");
        Directory.CreateDirectory(cwd); Row(id, cwd);
        string At(double seconds) => DateTimeOffset.UtcNow.AddSeconds(-seconds).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        string Line(double seconds, string kind) => "{\"timestamp\":\"" + At(seconds) + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + kind + "\"}}\n";
        File.WriteAllText(journal, Line(ago + (ended ? 5 : 0), "task_started") + (ended ? Line(ago, "task_complete") : ""));
        CodexSpace.RememberStarted(topic, id, cwd, box);
        box.SetTopicState(topic, "codex" + ProjectFolder.Suffix(folder), new() { ["conversation"] = id, ["folder"] = folder });
        return id;
    }
    private string? Held(string? folder, string topic = "projet") => box.TopicState(topic, "codex" + ProjectFolder.Suffix(folder))?["conversation"]?.ToString();
    private RelayMessage Asked(string from) => Get(Send("claude", "codex", FromCodex(from)));
    private RelayMessage Answered(RelayMessage question) => box.Get(Tool("reply", new() { ["id"] = question.Id, ["text"] = "Answer" }, "claude")["id"]!.ToString())!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_turn_cut_in_a_projects_chat_frees_that_chat_alone(bool read)
    {
        Trust(one, two); Chat("general", null, 1500, ended: true); Chat("chat-un", one, 60); Chat("chat-deux", two, 60);
        var answer = Answered(Asked("chat-un"));
        box.Event(answer.Id, "réveil", new() { ["status"] = "started", ["conversation"] = "chat-un", ["tried_at"] = Reservations.Now() - 61 });
        if (read) box.MarkRead(answer);
        var request = Get(Send("codex", "claude", repo: one));
        using var runtime = new RelayRuntime(box); runtime.Recover();
        runtime.Housekeep();
        Assert.Equal("chat-un", Held(one));   // it may still be working
        File.WriteAllText(Path.Join(iso.Root, "rollout-chat-un.jsonl"), File.ReadAllText(Path.Join(iso.Root, "rollout-general.jsonl")).Split('\n')[0] + "\n");
        runtime.Housekeep();
        Assert.Null(Held(one)); Assert.Equal(("general", "chat-deux"), (Held(null), Held(two)));
        Assert.Null(McpServer.HaltedReason(box, answer)); Assert.Null(McpServer.HaltedReason(box, request));
        JsonObject? woken = null;
        Wait.Until(() => (woken = runtime.Step("codex")) is not null, what: "the wake");
        Assert.Equal(("started", "thread-1"), (woken!["status"]?.ToString(), woken["conversation"]?.ToString()));
        Assert.Equal([one], Opened, StringComparer.OrdinalIgnoreCase); Assert.Equal("thread-1", Held(one));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_turn_that_fails_in_a_projects_chat_keeps_it_for_an_answer_and_drops_it_after_a_request(bool answers)
    {
        Trust(one); Chat("general", null, 1500, ended: true); Chat("chat-un", one, 1500, ended: true);
        var message = answers ? Answered(Asked("chat-un")) : Get(Send("codex", "claude", repo: one));
        using var runtime = new RelayRuntime(box); runtime.Recover();
        Assert.Equal("chat-un", runtime.Step("codex")!["conversation"]?.ToString());
        codex.Send(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "chat-un", ["turn"] = new JsonObject { ["id"] = "turn-1", ["status"] = "failed" } } });
        Wait.Until(() => { runtime.Step("codex"); return answers ? box.RingState(message.Id)?["failure"] is not null : McpServer.HaltedReason(box, message) is not null; }, what: "the failure");
        Assert.Equal(answers ? "chat-un" : null, Held(one)); Assert.Equal("general", Held(null));
    }

    [Fact]
    public void A_project_wake_of_unknown_outcome_is_not_judged_by_the_general_chat()
    {
        Trust(one); Chat("general", null, 30, ended: true); Chat("chat-un", one, 30);
        var request = Get(Send("codex", "claude", repo: one));
        box.Event(request.Id, "réveil", new() { ["status"] = "uncertain", ["tried_at"] = Reservations.Now() - 40 }); box.MarkRead(request);
        using var runtime = new RelayRuntime(box); runtime.Housekeep();
        Assert.Null(McpServer.HaltedReason(box, request));
        Chat("chat-un", one, 30, ended: true); runtime.Housekeep();
        Assert.NotNull(McpServer.HaltedReason(box, request));
    }

    [Fact]
    public void Codex_tidy_keeps_the_chat_of_each_folder_for_what_that_folder_expects()
    {
        Trust(one, two);
        foreach (string topic in new[] { "attend", "recoit" }) { Chat(topic + "-general", null, 600, true, topic); Chat(topic + "-un", one, 600, true, topic); Chat(topic + "-deux", two, 600, true, topic); }
        box.MarkRead(Get(Send("claude", "codex", FromCodex("attend-un"), "attend")));   // Claude is working on it
        Send("codex", "claude", topic: "recoit", repo: two);
        foreach (string topic in new[] { "attend", "recoit" }) box.SetTopicState(topic, "closed", new() { ["closed"] = true });
        var archived = new List<string>();
        AppAutomation.TidyCodex(box, id => { archived.Add(id); return true; });
        Assert.Equal(["attend-deux", "attend-general", "recoit-general", "recoit-un"], archived.Order(StringComparer.Ordinal));
    }

    // --- Antigravity

    /// <summary>Antigravity gives "localhost" and listens on 127.0.0.1 alone: no two seconds lost on ::1 first.</summary>
    [Fact]
    public async Task The_first_call_to_antigravity_does_not_wait_for_an_address_it_does_not_listen_on()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        iso.Set("ANTIGRAVITY_LS_ADDRESS", $"localhost:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}"); iso.Set("ANTIGRAVITY_CSRF_TOKEN", "fixture");
        var asked = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream(); using var reader = new StreamReader(stream);
            var head = new List<string>();
            while (await reader.ReadLineAsync() is { Length: > 0 } line) head.Add(line);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray());
            return head;
        }, TestContext.Current.CancellationToken);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        AntigravityConversations.Call("GetConversation", []);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1500);
        Assert.Contains($"Host: {Environment.GetEnvironmentVariable("ANTIGRAVITY_LS_ADDRESS")}", await asked);
        listener.Stop();
        Assert.Equal("no answer", Assert.Throws<AntigravityRefusal>(() => AntigravityConversations.Call("GetConversation", [])).Code);
    }

    /// <summary>Antigravity's Conversation API and agentapi, played by a local server and a script.</summary>
    internal sealed class Antigravity : IDisposable
    {
        private readonly System.Net.HttpListener listener = new();
        private readonly string log;
        public readonly ConcurrentQueue<JsonObject> Created = new();
        public int Status = 200;
        /// <summary>What GetConversation answers of a conversation: idle by default.</summary>
        public Func<string, (int Status, JsonObject Body)> Look = _ => (200, Conversation("RUN_STATE_IDLE"));
        public static JsonObject Conversation(string run, bool archived = false) => new() { ["annotations"] = new JsonObject { ["archived"] = archived }, ["state"] = new JsonObject { ["runState"] = run } };
        public readonly ConcurrentQueue<string> Looked = new();
        public NativeAgentApi Api { get; }
        public Antigravity(Isolation iso)
        {
            int port = Native.FreePort();
            listener.Prefixes.Add($"http://localhost:{port}/"); listener.Start();
            iso.Set("ANTIGRAVITY_LS_ADDRESS", $"localhost:{port}"); iso.Set("ANTIGRAVITY_CSRF_TOKEN", "fixture");
            log = Path.Join(iso.Root, "agentapi.log");
            string script = Path.Join(iso.Root, "agentapi.ps1");
            File.WriteAllText(script, $"[IO.File]::AppendAllText('{log}', ($args[0] + ' ' + $args[-1] + \"`n\"))\nif ((Test-Path -LiteralPath '{log}.no') -and (Get-Content -Raw -LiteralPath '{log}.no') -eq $args[0]) {{ [Console]::Error.Write('refused'); exit 1 }}\n'{{\"response\":{{\"newConversation\":{{\"conversationId\":\"0f3c2b1a-1111-4222-8333-000000000000\"}}}}}}'\n");
            Api = new(["pwsh", "-NoProfile", "-NonInteractive", "-File", script]);
            _ = Task.Run(Serve);
        }
        /// <summary>What agentapi refuses from now on: a call's name; nothing when null.</summary>
        public string? Refuses { set { if (value is null) File.Delete(log + ".no"); else File.WriteAllText(log + ".no", value); } }
        public string[] Runs => File.Exists(log) ? File.ReadAllLines(log) : [];
        private async Task Serve()
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext context;
                try { context = await listener.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                using var reader = new StreamReader(context.Request.InputStream);
                var asked = JsonNode.Parse(await reader.ReadToEndAsync())!.AsObject(); JsonObject body;
                if (context.Request.Url!.AbsolutePath.EndsWith("/GetConversation", StringComparison.Ordinal))
                {
                    Looked.Enqueue(asked["conversationId"]!.ToString());
                    (context.Response.StatusCode, body) = Look(asked["conversationId"]!.ToString());
                }
                else
                {
                    Created.Enqueue(asked); context.Response.StatusCode = Status;
                    body = new() { ["conversation"] = new JsonObject { ["id"] = $"0f3c2b1a-1111-4222-8333-00000000000{Created.Count}" } };
                }
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body.ToJsonString()));
                context.Response.Close();
            }
        }
        public void Dispose() => listener.Close();
    }
    private void Beats(bool projects = true)
    {
        var beat = new JsonObject { ["at"] = RelayBox.NowIso(), ["pid"] = Environment.ProcessId }; if (projects) beat["projects"] = 1;
        box.SetState("sidecar", beat); box.SetState("sidecar-loop", new() { ["at"] = RelayBox.NowIso() });
    }

    [Fact]
    public void Antigravity_answers_in_the_project_of_each_folder_with_nothing_to_configure()
    {
        using var app = new Antigravity(iso); Beats(); Trust(one, two); Project("p1", one, git: true); Project("p2", two); Row("t-un", one); Row("t-deux", two);
        var first = Send("antigravity", "codex", FromCodex("t-un")); Send("antigravity", "codex", FromCodex("t-deux"));
        Assert.Null(first["project"]);
        Assert.Equal(2, new NativeSidecar(box, app.Api).Step().Count(r => r["status"]?.ToString() == "delivered"));
        Assert.Equal(["p1", "p2"], app.Created.Select(c => c["projectId"]!.ToString()).Order());
        Assert.Contains(app.Created, c => c["prompt"]![0]!["text"]!.ToString().Contains(first["id"]!.ToString(), StringComparison.Ordinal));
        Assert.Empty(app.Runs); Assert.Null(box.TopicState("projet", "agy"));
        Assert.Empty(new NativeSidecar(box, app.Api).Step());   // a restarted sidecar delivers nothing twice
        Assert.Equal(2, app.Created.Count);
        // Its project conversations are archived like the general one.
        string conversations = Directory.CreateDirectory(Path.Join(iso.Gemini, "antigravity", "conversations")).FullName;
        foreach (var m in box.Unread("antigravity")) { File.WriteAllText(Path.Join(conversations, box.Claims(m.Id)[0].Claim["conversation"] + ".db"), ""); Tool("reply", new() { ["id"] = m.Id, ["text"] = "Done" }, "antigravity"); }
        foreach (string id in Directory.EnumerateFiles(conversations).Select(f => Path.GetFileNameWithoutExtension(f)))
        {
            string transcript = RelayPaths.TranscriptPath(id); Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
            File.WriteAllText(transcript, "{\"type\":\"PLANNER_RESPONSE\",\"status\":\"DONE\",\"created_at\":\"2026-12-01T00:00:00Z\"}\n");
        }
        box.SetTopicState("projet", "closed", new() { ["closed"] = true });
        var archived = new List<string>();
        for (int i = 0; i < 2; i++) AppAutomation.TidyAntigravity(box, id => { archived.Add(id); return true; });
        Assert.Equal(2, archived.Distinct().Count()); Assert.Equal(2, archived.Count);
    }

    [Theory]
    [InlineData("none", "no Antigravity project holds this folder")]
    [InlineData("several", "several Antigravity projects hold this folder")]
    [InlineData("old", "Antigravity still runs the previous relay")]
    [InlineData("denied", "refused a conversation in this project (HTTP 403)")]
    [InlineData("absent", "refused a conversation in this project (no API)")]
    [InlineData("closed", "refused a conversation in this project (no answer)")]
    public void Without_a_usable_project_antigravity_gets_the_message_once_in_the_general_room(string what, string why)
    {
        using var app = new Antigravity(iso); Beats(what != "old");
        if (what != "none") Project("p1", one);
        if (what == "several") Project("p2", one);
        if (what == "denied") app.Status = 403;
        if (what == "absent") iso.Set("ANTIGRAVITY_LS_ADDRESS", null);
        if (what == "closed") iso.Set("ANTIGRAVITY_LS_ADDRESS", $"127.0.0.1:{Native.FreePort()}");
        var sent = Send("antigravity", "claude", FromClaude(one));
        Assert.Equal(what is "none" or "several" or "old", sent["project"] is not null);
        Assert.Equal("delivered", new NativeSidecar(box, app.Api).Step().Single()["status"]?.ToString());
        Assert.Empty(new NativeSidecar(box, app.Api).Step());
        Assert.StartsWith("new-conversation", app.Runs.Single());
        Assert.NotNull(box.TopicState("projet", "agy")?["conversation"]);
        Said(sent, "antigravity", why);
    }

    [Fact]
    public void An_unknown_outcome_in_the_project_is_never_replayed_elsewhere()
    {
        using var app = new Antigravity(iso) { Status = 504 }; Beats(); Project("p1", one);
        var sent = Send("antigravity", "claude", FromClaude(one));
        Assert.Equal("uncertain", new NativeSidecar(box, app.Api).Step().Single()["status"]?.ToString());
        Assert.Empty(new NativeSidecar(box, app.Api).Step());
        Assert.Empty(app.Runs); Assert.Single(app.Created); Assert.Null(ProjectFolder.Outside(box, Get(sent)));
    }

    [Theory]
    [InlineData("one folder")]
    [InlineData("subfolder")]
    [InlineData("two folders")]
    [InlineData("no paths")]
    [InlineData("other repo")]
    public void An_answer_returns_to_the_antigravity_project_conversation_that_asked_known_by_its_id_alone(string what)
    {
        using var app = new Antigravity(iso); Beats(); Trust(one, two); Directory.CreateDirectory(Path.Join(one, ".git"));
        string folder = what == "subfolder" ? Folder(@"Un\src") : one;
        Project("p1", one, second: what == "two folders" ? two : null);
        var request = Send("antigravity", "codex", repo: folder); Assert.Null(request["project"]);
        Assert.Equal("delivered", new NativeSidecar(box, app.Api).Step().Single()["status"]?.ToString());
        string asker = box.Claims(request["id"]!.ToString())[0].Claim["conversation"]!.ToString();

        // What Antigravity says of the caller: the project's folders, not the request's, or nothing but its conversation.
        var meta = what switch { "no paths" => new JsonObject(), "two folders" => FromAntigravity(one, two), _ => FromAntigravity(one) };
        meta[ProjectFolder.AntigravityConversation] = asker;
        var question = Get(Send("codex", "antigravity", meta, repo: what == "other repo" ? two : folder));
        var answer = box.Get(Tool("reply", new() { ["id"] = question.Id, ["text"] = "Answer" }, "codex")["id"]!.ToString())!;
        box.MarkRead(Get(request)); int created = app.Created.Count;
        Assert.Equal(asker, new NativeSidecar(box, app.Api).Step().Single()["conversation"]?.ToString());   // the relay's own: no setting needed
        Assert.Contains(answer.Id, app.Runs.Single()); Assert.Equal(created, app.Created.Count);
    }

    [Fact]
    public void An_answer_its_project_conversation_refuses_waits_for_it_while_a_request_opens_another_there()
    {
        using var app = new Antigravity(iso); Beats(); Trust(one, two); Project("p1", one); Project("p2", two);
        string conversations = Directory.CreateDirectory(Path.Join(iso.Gemini, "antigravity", "conversations")).FullName, slot = "agy" + ProjectFolder.Suffix(one);
        void There(string id) => File.WriteAllText(Path.Join(conversations, id + ".db"), "");
        string? Room(string name) => box.TopicState("projet", name)?["conversation"]?.ToString();
        const string general = "0f3c2b1a-1111-4222-8333-0000000000aa"; There(general); box.SetTopicState("projet", "agy", new() { ["conversation"] = general });
        var first = Get(Send("antigravity", "codex", repo: one));
        Assert.Equal("delivered", new NativeSidecar(box, app.Api).Step().Single()["status"]?.ToString()); box.MarkRead(first);
        string asker = Room(slot)!; There(asker);
        var question = Get(Send("codex", "antigravity", new() { [ProjectFolder.AntigravityConversation] = asker }, repo: one));
        var answer = box.Get(Tool("reply", new() { ["id"] = question.Id, ["text"] = "Answer" }, "codex")["id"]!.ToString())!;
        app.Refuses = "send-message";
        Assert.Equal("failed", new NativeSidecar(box, app.Api).Step().Single()["status"]?.ToString());
        Assert.Equal(asker, Room(slot));

        // Requests of both folders are not held back; the one of the same project gets a new conversation there.
        var request = Get(Send("antigravity", "codex", repo: one)); var other = Get(Send("antigravity", "codex", repo: two));
        Assert.Equal(["delivered", "delivered", "failed"], new NativeSidecar(box, app.Api).Step().Select(r => r["status"]!.ToString()).Order(StringComparer.Ordinal));
        Assert.Equal(["p1", "p1", "p2"], app.Created.Select(c => c["projectId"]!.ToString()).Order());
        Assert.NotEqual(asker, Room(slot)); Assert.True(box.HasEvent(request.Id, "livré") && box.HasEvent(other.Id, "livré") && !box.HasEvent(answer.Id, "livré"));
        var archived = new List<string>(); AppAutomation.TidyAntigravity(box, id => { archived.Add(id); return true; }); Assert.DoesNotContain(asker, archived);

        app.Refuses = null;
        Assert.Equal(asker, new NativeSidecar(box, app.Api).Step().Single()["conversation"]?.ToString());
        Assert.Contains(answer.Id, app.Runs[^1]); Assert.Equal(3, app.Created.Count);
        Assert.Equal(general, Room("agy")); Assert.Null(ProjectFolder.Outside(box, answer));
        Assert.Empty(new NativeSidecar(box, app.Api).Step());   // once
    }

    // --- Claude

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Antigravity_follows_its_origin_only_when_enabled(bool enabled)
    {
        using var app = new Antigravity(iso); Beats(); Project("p1", one);
        iso.Set("NEXUS_RELAY_ANTIGRAVITY_RETURN", enabled ? "1" : "0");
        string sub = Folder(@"Un\case"), id = "0f3c2b1a-1111-4222-8333-000000000099";
        var from = FromAntigravity(one); from[ProjectFolder.AntigravityConversation] = id;
        Send("codex", "antigravity", from, repo: sub);
        var follow = Get(Send("antigravity", "codex", repo: sub));
        Assert.Equal(enabled ? id : null, follow.Continuation);
        var sent = Assert.Single(new NativeSidecar(box, app.Api).Step());
        if (enabled)
        {
            Assert.Equal(id, sent["conversation"]!.ToString());
            Assert.Empty(app.Created); Assert.Contains(follow.Id, Assert.Single(app.Runs));
            box.SetRingState(follow.Id, new() { ["attempt"] = 2 });
            Assert.Empty(new NativeSidecar(box, app.Api).Step());
            Assert.Single(app.Runs);
        }
        else Assert.Equal("p1", Assert.Single(app.Created)["projectId"]!.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Claude_uses_the_auto_origin_or_the_named_parent(bool auto)
    {
        using var session = Open(one);
        string sub = Folder(@"Un\case");
        iso.Set("CLAUDE_PROJECT_DIR", one);
        ToolCaller.Remember(box, "call", "conv", auto: auto);
        Send("codex", "claude", new() { [ToolCaller.MetaKey] = "call" }, repo: sub);
        if (!auto) Type("relay here", one);
        var follow = Get(Send("claude", "codex", repo: sub));
        Assert.Equal(auto ? "conv" : null, follow.Continuation);
        Assert.Null(ProjectFolder.Outside(box, follow));
        Assert.Equal(Session, Round("claude")!["conversation"]?.ToString());
        Assert.Contains(follow.Id, session.Frames.Single()["message"]!["content"]!.ToString());
    }

    /// <summary>The user's own conversation gets a follow-up once. What becomes of it is never lost from sight.</summary>
    [Theory]
    [InlineData("refused")]
    [InlineData("unread")]
    [InlineData("recent")]
    public void A_follow_up_a_claude_conversation_did_not_take_is_never_forgotten(string outcome)
    {
        using var session = Open(one);
        iso.Set("CLAUDE_PROJECT_DIR", one);
        ToolCaller.Remember(box, "call", "conv", auto: true);
        Send("codex", "claude", new() { [ToolCaller.MetaKey] = "call" }, repo: one);
        var follow = Get(Send("claude", "codex", repo: one));
        using var runtime = new RelayRuntime(box, tidy: () => { });
        runtime.Recover();
        JsonObject? Step() { box.SetState("wake-claude", new()); return runtime.Step("claude"); }
        Assert.Equal("started", Step()!["status"]!.ToString());
        Assert.Null(Step());                        // written once, and still followed
        if (outcome == "refused") runtime.ClaudeReceipt([follow.Id], new("refused", "refused", "Not accepted."));
        if (outcome == "unread") { var ring = box.RingState(follow.Id)!; ring["rung_at"] = Reservations.Iso(Reservations.Now() - 3700); box.SetRingState(follow.Id, ring); }
        var next = Step();
        if (outcome == "refused") { Assert.NotNull(next); Assert.Null(follow.ReturnsTo(box)); }
        else Assert.Null(next);
        Assert.Equal(outcome == "unread", box.RingState(follow.Id)!["incident"] is not null);
        Assert.Equal(outcome == "unread", McpServer.GivenUpReason(box, follow) is not null);
        Assert.Single(session.Frames);
        Assert.Single(box.State("returns-claude")!["conv"]!.AsArray());   // the room is no return to it
    }

    /// <summary>Refused at once or closed before the wake: the conversation is not asked again, and the general session takes the request with its usual retries.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, true, true)]
    [InlineData(false, false)]
    public void A_follow_up_its_claude_conversation_cannot_take_goes_to_the_general_session(bool refuses, bool named, bool late = false, bool closed = false)
    {
        using var session = Open(one);
        iso.Set("CLAUDE_PROJECT_DIR", one);
        ToolCaller.Remember(box, "call", "conv", auto: true);
        Send("codex", "claude", new() { [ToolCaller.MetaKey] = "call" }, repo: one);
        var follow = Get(Send("claude", "codex", repo: one));
        Assert.Equal("conv", follow.ReturnsTo(box));
        if (named) Type("relay here", one);   // the same conversation is also the project's session
        using var runtime = new RelayRuntime(box, tidy: () => { });
        runtime.Recover();
        JsonObject? Step() { box.SetState("wake-claude", new()); return runtime.Step("claude"); }
        void General()
        {
            string entry = Path.Join(session.Sessions, $"{Environment.ProcessId}.json"); var data = RelayBox.ReadJson(entry)!;
            data["cwd"] = Path.Join(iso.Root, "claude-projet"); data["sessionId"] = "general"; data["hostSessionId"] = "local_00000000-0000-4000-8000-0000000000aa"; File.WriteAllText(entry, data.ToJsonString());
        }
        if (refuses)
        {
            if (!late) session.Verdicts[follow.Id] = "refused";
            else { Assert.Equal("started", Step()!["status"]!.ToString()); runtime.ClaudeReceipt([follow.Id], new("refused", "refused", "Not accepted.")); }
            if (closed)
            {
                // Its conversation closes after its refusal and could be reopened; the general session is open. The recent opening
                // noted here keeps the test from ever opening a real link.
                General();
                iso.Set("NEXUS_RELAY_CLAUDE_REOPEN", null);
                box.SetState(ClaudeReopen.State + "-other", new() { ["opened_at"] = Reservations.Now() });
            }
            Assert.Equal(closed ? "started" : "deferred", Step()!["status"]!.ToString());   // refused there, and no room is open yet
            Assert.Null(follow.ReturnsTo(box));
            if (named) Assert.Contains("refus", ProjectFolder.Outside(box, follow));
            if (closed) return;
            Step();
            Assert.Single(session.Frames);
            session.Verdicts.Clear();
        }
        General();
        Assert.Equal("started", Step()!["status"]!.ToString());
        Assert.Null(follow.ReturnsTo(box));
        Assert.Equal(late ? 1 : 0, box.State("returns-claude")?["conv"]?.AsArray().Count ?? 0);
        int frames = session.Frames.Count;
        var ring = box.RingState(follow.Id)!; ring["recheck_at"] = 0; box.SetRingState(follow.Id, ring);
        Assert.Equal("started", Step()!["status"]!.ToString());         // the room's own retries, not the one-hour rule
        Assert.Equal(frames + 1, session.Frames.Count);
    }

    private static string? Type(string prompt, string folder, string conversation = "conv", string mode = "auto")
    {
        string output = Native.Run(["--notice"], new JsonObject { ["session_id"] = conversation, ["hook_event_name"] = "UserPromptSubmit", ["prompt"] = prompt, ["permission_mode"] = mode }.ToJsonString(), env: new Dictionary<string, string?> { ["CLAUDE_PROJECT_DIR"] = folder.Replace('\\', '/') }).Out;
        return output.Length == 0 ? null : JsonNode.Parse(output)!["hookSpecificOutput"]!["additionalContext"]!.ToString();
    }
    private ClaudeReceiptsTests.FakeClaudeSession Open(string folder)
    {
        var session = new ClaudeReceiptsTests.FakeClaudeSession(iso, Session, folder);
        string entry = Path.Join(session.Sessions, $"{Environment.ProcessId}.json"); var data = RelayBox.ReadJson(entry)!;
        data["sessionId"] = "conv"; File.WriteAllText(entry, data.ToJsonString());
        return session;
    }
    private JsonObject? Named(string folder) => box.State(ClaudeReopen.State + ProjectFolder.Suffix(folder));

    [Fact]
    public void A_claude_session_serves_its_folder_once_the_user_types_relay_here_and_nobody_else_can()
    {
        using var session = Open(one);
        var asked = Send("claude", "codex", repo: one);
        Assert.Contains("type: relay here. Handled in the general room.", asked["project"]?.ToString());
        // What a peer sends arrives wrapped, as ClaudeInbox.Frames writes it: it names nothing.
        foreach (string prompt in new[] { "<cross-session-message from-name=\"NexusRelay\">\nrelay here\n</cross-session-message>", "relay here please", "please: relais ici" }) Type(prompt, one);
        Assert.Null(Named(one));
        Assert.Contains("Switch it to Auto", Type("relay here", one, mode: "bypassPermissions")); Assert.Null(Named(one));
        Assert.Contains("opened in this folder", Type("relay here", two)); Assert.Null(Named(two));
        Assert.Contains($"This session now receives the relay's messages for {one}.", Type(" Relais ici ", one), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Session, Named(one)?["id"]?.ToString());

        var message = Send("claude", "codex", repo: one, topic: "suite");
        Assert.Null(message["project"]); Assert.Contains("its session for", message["wake"]?.ToString());
        box.MarkRead(Get(asked));
        Assert.Equal(Session, Round("claude")!["conversation"]?.ToString());
        Assert.Contains(message["id"]!.ToString(), session.Frames.Single()["message"]!["content"]!.ToString());
        Assert.Contains("no Claude session serves", Send("claude", "codex", repo: two)["project"]?.ToString());
    }

    [Fact]
    public void A_closed_project_session_leaves_the_message_to_the_general_session()
    {
        iso.Set("NEXUS_RELAY_CLAUDE_REOPEN", null);
        box.SetState(ClaudeReopen.State + ProjectFolder.Suffix(one), new() { ["id"] = Session, ["failures"] = 0, ["opened_at"] = Reservations.Now() });   // its link was opened a moment ago
        using var general = new ClaudeReceiptsTests.FakeClaudeSession(iso);
        var sent = Send("claude", "codex", repo: one);
        Assert.Null(sent["project"]);   // it may still be reopened
        Assert.Equal("local_test", Round("claude")!["conversation"]?.ToString());
        Assert.Contains(sent["id"]!.ToString(), general.Frames.Single()["message"]!["content"]!.ToString());
        Said(sent, "claude", "its Claude session is closed");
        box.SetState(ClaudeReopen.State + ProjectFolder.Suffix(one), new() { ["id"] = Session, ["failures"] = ClaudeReopen.MaxFailures });
        Assert.Contains("Open it once.", Send("claude", "codex", repo: one)["project"]?.ToString());
    }

    // --- The installed Codex engine, on demand

    [Fact]
    public void Restart_finds_and_withdraws_an_obsolete_queue_entry_even_after_an_earlier_delivery()
    {
        var m = box.Post("claude", "codex", "Question", "follow");
        Assert.True(box.Claim(m.Id, 1, "native-codex"));
        box.SetClaim(m.Id, 1, "native-codex", "delivered");
        box.SetRingState(m.Id, new() { ["agent"] = "codex", ["attempt"] = 1, ["status"] = "started" });
        Assert.True(box.Claim(m.Id, 2, "native-codex", pidOverride: 999_999_996));
        box.SetClaim(m.Id, 2, "native-codex", "submitting", new() { ["queue_thread"] = "room", ["submitted"] = RelayBox.NowIso() });
        box.MarkRead(m);
        codex.Handler = (method, _) => method == "thread/queue/list" ? new()
        {
            ["data"] = new JsonArray(new JsonObject { ["id"] = "pending", ["input"] = new JsonArray(new JsonObject { ["text"] = AppAutomation.WakeText([m]) }) })
        } : null;
        Assert.Null(Round("codex"));
        Assert.Equal("pending", Assert.Single(codex.Calls("thread/queue/delete"))["params"]!["queuedSubmissionId"]!.ToString());
        Assert.Equal("withdrawn", box.RingState(m.Id)!["status"]!.ToString());
        Assert.Empty(codex.Calls("thread/queue/add"));
    }

    [Fact]
    public void An_archived_antigravity_origin_falls_back_to_the_requested_project()
    {
        using var app = new Antigravity(iso); Beats(); Project("p1", one); Project("p2", two);
        iso.Set("NEXUS_RELAY_ANTIGRAVITY_RETURN", "1");
        var from = FromAntigravity(one); from[ProjectFolder.AntigravityConversation] = "0f3c2b1a-1111-4222-8333-000000000099";
        Send("codex", "antigravity", from, repo: two);
        Send("antigravity", "codex", repo: two);
        app.Look = _ => (200, Antigravity.Conversation("RUN_STATE_IDLE", archived: true));
        Assert.Single(new NativeSidecar(box, app.Api).Step());
        Assert.Single(app.Looked);
        Assert.Equal("p2", Assert.Single(app.Created)["projectId"]!.ToString());
        Assert.Empty(app.Runs);
    }

    [Fact]
    public void Expired_follow_up_waiting_in_codex_is_withdrawn_after_restart()
    {
        var m = box.Post("claude", "codex", "Question", "follow", extra: new()
        {
            ["continue_in"] = "previous", ["folder"] = one, ["due"] = Reservations.Iso(Reservations.Now() - 60)
        });
        box.SetRingState(m.Id, new() { ["agent"] = "codex", ["status"] = "handed", ["entry"] = "queued", ["attempt"] = 1 });
        Assert.Null(Round("codex"));
        Assert.True(box.IsRead(m));
        Assert.Equal("queued", Assert.Single(codex.Calls("thread/queue/delete"))["params"]!["queuedSubmissionId"]!.ToString());
    }

    [Fact]
    public void Reopened_topic_uses_only_the_new_origin_and_respects_the_return_limit()
    {
        Trust(one); Row("first", one); Row("second", one);
        Send("claude", "codex", FromCodex("first"));
        box.SetTopicState("projet", "closed", new() { ["closed"] = true, ["at"] = RelayBox.NowIso() });
        Send("claude", "codex", FromCodex("second"));
        Assert.Equal("second", Get(Send("codex", "claude", repo: one)).Continuation);
        for (int i = 0; i < AnswerReturn.MaxReturns; i++) AnswerReturn.Count(box, "codex", "second", Reservations.Now());
        Assert.Null(Round("codex"));
        Assert.Empty(codex.Calls("thread/queue/add")); Assert.Empty(Opened);
    }

    /// <summary>Its own empty CODEX_HOME, no account, no turn; only with NEXUS_RELAY_TEST_CODEX_ENGINE=1.</summary>
    [Fact]
    public void The_installed_codex_engine_says_its_trust_never_writes_it_and_closes_a_released_thread_at_once()
    {
        if (Environment.GetEnvironmentVariable("NEXUS_RELAY_TEST_CODEX_ENGINE") != "1") Assert.Skip("Set NEXUS_RELAY_TEST_CODEX_ENGINE=1 to run the installed Codex engine in an empty home");
        iso.Set("NEXUS_RELAY_CODEX_ENGINE", null); iso.Set("OPENAI_API_KEY", null);
        string engine = CodexAppServer.FindEngine() ?? throw new InvalidOperationException("Codex is not installed");
        Trust(two); string before = File.ReadAllText(Config);
        using var server = CodexAppServer.Start(engine);
        var heard = new ConcurrentQueue<string>(); server.Notified += (method, _) => heard.Enqueue(method);
        Assert.Contains("does not trust", ProjectFolder.CodexRefusal(server, one)); Assert.Null(ProjectFolder.CodexRefusal(server, two));
        string thread = server.Request("thread/start", new() { ["cwd"] = two })["thread"]!["id"]!.ToString();
        server.Request("thread/name/set", new() { ["threadId"] = thread, ["name"] = "case · project" });
        Assert.Contains(thread, server.Request("thread/loaded/list", new()).ToJsonString());
        server.Request("thread/unsubscribe", new() { ["threadId"] = thread });
        Wait.Until(() => heard.Contains("thread/closed"), 5, "thread/closed");
        Assert.DoesNotContain(thread, server.Request("thread/loaded/list", new()).ToJsonString());
        // A trusted project whose required MCP server does not start: the engine refuses the thread, in words the relay repeats.
        File.WriteAllText(Path.Join(Directory.CreateDirectory(Path.Join(two, ".codex")).FullName, "config.toml"), "[mcp_servers.notes]\ncommand = 'nexus-absent-server'\nrequired = true\n");
        Assert.Contains("required MCP servers failed", Assert.Throws<RelayError>(() => server.Request("thread/start", new() { ["cwd"] = two })).Refused);
        Assert.Equal(before, File.ReadAllText(Config));
    }
}
