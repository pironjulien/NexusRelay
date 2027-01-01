using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>Windows' own SQLite, to write app database fixtures.</summary>
internal static partial class Sqlite
{
    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] private static partial int Open(string path, out nint db, int flags, nint vfs);
    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_exec", StringMarshalling = StringMarshalling.Utf8), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] private static partial int Exec(nint db, string sql, nint callback, nint arg, out nint error);
    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_close"), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] private static partial int Close(nint db);
    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_busy_timeout"), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] private static partial int BusyTimeout(nint db, int milliseconds);
    public static string Q(string text) => "'" + text.Replace("'", "''") + "'";
    public static void Run(string path, string sql)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Assert.Equal(0, Open(path, out nint db, 0x02 | 0x04, 0));
        // A write waits for the engine's reads (each poll holds the read lock for one query) rather than failing at once
        // with SQLITE_BUSY; 10 s, the longest wait of a test that polls while a fixture writes.
        Assert.Equal(0, BusyTimeout(db, 10_000));
        try { Assert.Equal(0, Exec(db, sql, 0, 0, out _)); } finally { _ = Close(db); }
    }
    /// <summary>A reader inside a transaction (shared lock held) until disposed, as the engine's polls hold one.</summary>
    public static IDisposable Reading(string path)
    {
        Assert.Equal(0, Open(path, out nint db, 0x01, 0));
        Assert.Equal(0, Exec(db, "BEGIN; SELECT count(*) FROM sqlite_master;", 0, 0, out _));
        return new Reader(db);
    }
    /// <summary>A writer keeping every reader out (SQLITE_BUSY) until disposed.</summary>
    public static IDisposable Writing(string path)
    {
        Assert.Equal(0, Open(path, out nint db, 0x02, 0));
        Assert.Equal(0, Exec(db, "BEGIN EXCLUSIVE;", 0, 0, out _));
        return new Reader(db);
    }
    private sealed class Reader(nint db) : IDisposable
    {
        public void Dispose() { _ = Exec(db, "COMMIT;", 0, 0, out _); _ = Close(db); }
    }
}

/// <summary>Command-line entry points of the engine: hooks, commit guard, app activity and history, quota, CDP, sidecar.</summary>
public sealed class CliTests : IDisposable
{
    private static readonly bool[] NotBrokerThenBroker = [false, true];

    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();
    private const string CodexSchema = "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode'); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);";

    [Fact]
    public void Edit_guard_begin_finish_and_notice_in_utf8()
    {
        Native.Git(iso.Root, "init", "-q");
        string target = Path.Join(iso.Root, "épreuve.py");
        var edit = new JsonObject { ["session_id"] = "root-a", ["tool_use_id"] = "appel-1", ["tool_name"] = "apply_patch", ["tool_input"] = new JsonObject { ["command"] = $"*** Add File: {target}" } };
        var begin = Native.Run(["--edit-guard", "codex"], edit.ToJsonString());
        Assert.Equal(0, begin.Code);
        Assert.Equal("", begin.Out);
        var box = iso.Box();
        var held = Reservations.Active(box);
        Assert.Single(held);
        Assert.Equal("root-a", held[0]["session"]?.ToString());
        Assert.Equal([target], (held[0]["paths"] as JsonArray)!.Select(p => p!.ToString()));
        Assert.Equal("{}", Native.Run(["--edit-guard", "codex", "--finish-tool"], edit.ToJsonString()).Out.Trim());
        Assert.Empty(Reservations.Active(box));
        var incoming = box.Post("codex", "claude", "Avis technique", "native-hooks", info: true);
        string prompt = new JsonObject { ["session_id"] = "root-a", ["hook_event_name"] = "UserPromptSubmit" }.ToJsonString();
        var notice = JsonNode.Parse(Native.Run(["--notice"], prompt).Out)!;
        Assert.Equal("UserPromptSubmit", notice["hookSpecificOutput"]?["hookEventName"]?.ToString());
        Assert.Contains("native-hooks", notice["hookSpecificOutput"]!["additionalContext"]!.ToString());
        Assert.False(box.IsRead(incoming));
        Assert.Equal("", Native.Run(["--notice"], prompt).Out);  // one notice per host conversation, no destructive read
    }

    [Fact]
    public void Two_conversations_edit_different_lines_of_a_file_outside_git_one_after_the_other()
    {
        // 04/11: one Edit of NexusSecure\MANIFEST.md (outside Git, so never "clean") locked it for the other Claude
        // conversations for the rest of the turn, with a one-hour expiry. The lease now ends with the tool call.
        string target = Path.Join(iso.Root, "notes", "MANIFEST.md");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "ligne 1\nligne 2\n");
        JsonObject Edit(string session, string id) => new() { ["session_id"] = session, ["tool_use_id"] = id, ["tool_name"] = "Edit", ["tool_input"] = new JsonObject { ["file_path"] = target } };
        var box = iso.Box();

        Assert.Equal("", Native.Run(["--edit-guard", "claude"], Edit("root-a", "appel-1").ToJsonString()).Out);
        File.WriteAllText(target, "ligne 1 (a)\nligne 2\n");
        Assert.Equal("{}", Native.Run(["--edit-guard", "claude", "--finish-tool"], Edit("root-a", "appel-1").ToJsonString()).Out.Trim());
        Assert.Empty(Reservations.Active(box));  // released at the end of the tool, although the file is not in Git

        Assert.Equal("", Native.Run(["--edit-guard", "claude"], Edit("root-b", "appel-2").ToJsonString()).Out);
        File.WriteAllText(target, "ligne 1 (a)\nligne 2 (b)\n");
        Native.Run(["--edit-guard", "claude", "--finish-tool"], Edit("root-b", "appel-2").ToJsonString());
        Assert.Empty(Reservations.Active(box));
        Assert.Equal("ligne 1 (a)\nligne 2 (b)\n", File.ReadAllText(target));
    }

    [Fact]
    public void Edit_guard_only_warns_while_another_edit_tool_runs_and_refuses_explicit_reservations()
    {
        string target = Path.Join(iso.Root, "partagé.md");
        File.WriteAllText(target, "x");
        JsonObject Edit(string session, string id) => new() { ["session_id"] = session, ["tool_use_id"] = id, ["tool_name"] = "Edit", ["tool_input"] = new JsonObject { ["file_path"] = target } };
        var box = iso.Box();

        Assert.Equal("", Native.Run(["--edit-guard", "codex"], new JsonObject { ["session_id"] = "codex-1", ["tool_use_id"] = "patch-1", ["tool_name"] = "apply_patch", ["tool_input"] = new JsonObject { ["command"] = $"*** Update File: {target}" } }.ToJsonString()).Out);
        var during = JsonNode.Parse(Native.Run(["--edit-guard", "claude"], Edit("root-a", "appel-1").ToJsonString()).Out)!;
        Assert.Null(during["hookSpecificOutput"]?["permissionDecision"]);  // advisory: Codex's patch is running, not refused
        Assert.Contains("codex", during["hookSpecificOutput"]!["additionalContext"]!.ToString());
        Assert.Equal(2, Reservations.Active(box).Count);
        Assert.All(Reservations.Active(box), r => Assert.False(r["exclusive"]!.GetValue<bool>()));

        // An explicit reserve() is never refused by a running automatic lease, and is the only thing that blocks.
        string held = Reservations.Reserve(box, "antigravity", [target], "refonte multi-fichiers")["id"]!.ToString();
        Assert.Contains("deny", Native.Run(["--edit-guard", "claude"], Edit("root-b", "appel-2").ToJsonString()).Out);
        Reservations.Release(box, "antigravity", held);
        Assert.DoesNotContain("deny", Native.Run(["--edit-guard", "claude"], Edit("root-b", "appel-3").ToJsonString()).Out);
    }

    [Fact]
    public void Two_claude_conversations_hold_their_own_reservations()
    {
        // 21/12/2026: reserve() named no conversation, so any Claude conversation could edit, take over and release
        // what another one had reserved.
        string folder = Path.Join(iso.Root, "produit"), target = Path.Join(folder, "a.cs");
        Directory.CreateDirectory(folder);
        var box = iso.Box();
        int calls = 0;
        JsonObject Call(string session, string tool, JsonObject args)
        {
            string id = $"toolu_{++calls}";
            var hook = new JsonObject { ["session_id"] = session, ["tool_use_id"] = id, ["tool_name"] = "mcp__plugin_nexus-relay_nexus-relay__" + tool, ["tool_input"] = args.DeepClone() };
            var ran = Native.Run(["--edit-guard", "claude"], hook.ToJsonString());
            Assert.Equal((0, ""), (ran.Code, ran.Out));   // the call is neither changed nor approved
            return McpServer.CallToolPayload(tool, args, "claude", new JsonObject { [ToolCaller.MetaKey] = id });
        }
        string Edit(string session) => Native.Run(["--edit-guard", "claude"], new JsonObject { ["session_id"] = session, ["tool_use_id"] = $"edit-{++calls}", ["tool_name"] = "Edit", ["tool_input"] = new JsonObject { ["file_path"] = target } }.ToJsonString()).Out;
        JsonObject Paths(string reason) => new() { ["paths"] = new JsonArray(folder), ["reason"] = reason };

        string first = Call("conv-a", "reserve", Paths("travail de A"))["id"]!.ToString();
        Assert.Equal("conv-a", Reservations.Active(box).Single()["session"]?.ToString());
        Assert.DoesNotContain("deny", Edit("conv-a"));
        string refused = JsonNode.Parse(Edit("conv-b"))!["hookSpecificOutput"]!["permissionDecisionReason"]!.ToString();
        Assert.Contains("travail de A", refused);
        Assert.Contains($"release(id=\"{first}\")", refused);   // the way out when that conversation is over
        var taken = Call("conv-b", "reserve", Paths("travail de B"));
        Assert.Equal("error", taken["status"]?.ToString());
        Assert.Contains(first, taken["error"]?.ToString());
        var nothing = Call("conv-b", "release", new());
        Assert.Empty(nothing["released"]!.AsArray());
        Assert.NotNull(nothing["note"]);
        Assert.Contains(Reservations.Active(box), r => r["id"]?.ToString() == first);
        // Asking again extends one's own; a release without an id ends one's own; by its id, one ends a finished conversation's.
        Assert.Equal(first, Call("conv-a", "reserve", Paths("travail de A, suite"))["id"]?.ToString());
        Assert.Equal([first], Call("conv-a", "release", new())["released"]!.AsArray().Select(r => r!.ToString()));
        string left = Call("conv-a", "reserve", Paths("conversation finie"))["id"]!.ToString();
        Assert.Equal([left], Call("conv-b", "release", new() { ["id"] = left })["released"]!.AsArray().Select(r => r!.ToString()));
    }

    /// <summary>The Codex app speaks MCP 2026-07-28, without a session: what tells its conversations apart is the _meta of each call.</summary>
    [Fact]
    public void Two_conversations_of_the_Codex_app_share_no_session_and_hold_their_own_requests_and_reservations()
    {
        string target = Path.Join(iso.Root, "produit", "a.cs");
        var box = iso.Box();
        using var daemon = new Daemon(env: new Dictionary<string, string?> { ["NEXUS_RELAY_HOST"] = "all" });
        JsonNode Call(string thread, string root, string tool, JsonObject args)
        {
            var body = new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args, ["_meta"] = new JsonObject { [StatelessMcp.MetaVersion] = StatelessMcp.Version, ["threadId"] = thread, ["sessionId"] = root } },
            };
            using var response = daemon.Post("codex", body, headers: new Dictionary<string, string> { ["MCP-Protocol-Version"] = StatelessMcp.Version, ["Mcp-Method"] = "tools/call", ["Mcp-Name"] = tool });
            return JsonNode.Parse(response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult())!["result"]!["content"]![0]!["text"] is { } text ? JsonNode.Parse(text.ToString())! : throw new InvalidOperationException(tool);
        }
        string Edit(string session) => Native.Run(["--edit-guard", "codex"], new JsonObject { ["session_id"] = session, ["tool_use_id"] = "patch", ["tool_name"] = "apply_patch", ["tool_input"] = new JsonObject { ["command"] = $"*** Update File: {target}" } }.ToJsonString()).Out;
        JsonObject Paths(string reason) => new() { ["paths"] = new JsonArray(target), ["reason"] = reason };

        string asked = Call("t-child", "t-a", "send", new() { ["to"] = "claude", ["text"] = "Question", ["topic"] = "sans-session" })["id"]!.ToString();
        Assert.Equal("t-a", box.Get(asked)!.AskedBy);
        var answer = box.Post("claude", "codex", "Réponse", "sans-session", replyTo: asked, extra: new() { ["asked_by"] = "t-a" });
        Assert.Empty(Call("t-b", "t-b", "inbox", new())["unread"]!.AsArray()); Assert.False(box.IsRead(answer));

        string held = Call("t-a", "t-a", "reserve", Paths("travail de A"))["id"]!.ToString();
        Assert.Contains("deny", Edit("t-b"));
        Assert.DoesNotContain("deny", Edit("t-a"));   // also its sub-agents': their hooks give the conversation's id
        Assert.Equal("error", Call("t-b", "t-b", "reserve", Paths("travail de B"))["status"]?.ToString());
        Assert.Empty(Call("t-b", "t-b", "release", new())["released"]!.AsArray());
        Assert.Equal([held], Call("t-child", "t-a", "release", new())["released"]!.AsArray().Select(r => r!.ToString()));
    }

    /// <summary>Claude Code's registry entry of a conversation: this test's own process, or its pid given since to another program.</summary>
    private void Registry(string session, bool alive = true)
    {
        string sessions = Path.Join(iso.Root, "claude-sessions");
        iso.Set("NEXUS_RELAY_CLAUDE_SESSIONS", sessions);
        Directory.CreateDirectory(sessions);
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        File.WriteAllText(Path.Join(sessions, session + ".json"), new JsonObject { ["pid"] = me.Id, ["sessionId"] = session, ["procStart"] = (me.StartTime.ToFileTimeUtc() - (alive ? 0 : 1)).ToString(System.Globalization.CultureInfo.InvariantCulture) }.ToJsonString());
    }

    private string Committed(string name = "Kept.cs")
    {
        string repository = Path.Join(iso.Root, "repo");
        Directory.CreateDirectory(repository);
        Native.Git(repository, "init", "-q");
        File.WriteAllText(Path.Join(repository, ".gitignore"), "*.private\nlocal/*\n");
        File.WriteAllText(Path.Join(repository, name), "committed\n");
        Native.Git(repository, "add", ".");
        Native.Git(repository, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "c");
        return repository;
    }

    private static string EditBy(string agent, string file) => Native.Run(["--edit-guard", agent], (agent == "antigravity"
        ? new JsonObject { ["conversationId"] = "other", ["stepIdx"] = 1, ["toolCall"] = new JsonObject { ["args"] = new JsonObject { ["TargetFile"] = file } } }
        : new JsonObject { ["session_id"] = "other", ["tool_use_id"] = "call", ["tool_name"] = "Edit", ["tool_input"] = new JsonObject { ["file_path"] = file } }).ToJsonString()).Out;

    [Theory]
    [InlineData("claude", false)]
    [InlineData("claude", true)]
    [InlineData("antigravity", false)]
    public void A_reservation_forgotten_by_a_closed_claude_conversation_ends_when_its_files_are_needed(string other, bool powerCut)
    {
        string repository = Committed(), target = Path.Join(repository, "Kept.cs");
        var box = iso.Box();
        Registry("conv-a");
        string held = Reservations.Reserve(box, "claude", [Path.Join(repository, "kept.cs"), Path.Join(repository, "new", "planned.cs")], "refonte", 600, session: "conv-a")["id"]!.ToString();
        Assert.Contains("refonte", EditBy(other, target));   // open, even idle: it keeps its files
        Assert.Throws<RelayError>(() => Reservations.Reserve(box, other, [target], "suite", session: "other"));

        if (powerCut) Registry("conv-a", alive: false); else File.Delete(Path.Join(iso.Root, "claude-sessions", "conv-a.json"));
        Assert.Contains(Reservations.Active(box), r => r["id"]?.ToString() == held);   // nobody needed them: kept for a conversation that comes back
        Assert.DoesNotContain("deny", EditBy(other, target));
        Assert.DoesNotContain(Reservations.Active(box), r => r["id"]?.ToString() == held);
        Assert.Equal("conversation-ended", RelayBox.ReadJson(Path.Join(box.Root, "reservations", held + ".json"))?["released_by"]?.ToString());

        // A whole repository, with the ignored files nearly every one has: all is committed, it ends too.
        Directory.CreateDirectory(Path.Join(repository, "local", "deep"));
        File.WriteAllText(Path.Join(repository, "local", "deep", "settings.json"), "{}");
        File.WriteAllText(Path.Join(repository, "Key.private"), "local\n");
        Registry("conv-a");
        Reservations.Reserve(box, "claude", [repository], "refonte", 600, session: "conv-a");
        Registry("conv-a", alive: false);
        Assert.Equal(other, Reservations.Reserve(box, other, [target], "suite", session: "other")["agent"]?.ToString());
    }

    [Theory]
    [InlineData("modified")]
    [InlineData("staged")]
    [InlineData("deleted")]
    [InlineData("untracked")]
    [InlineData("ignored")]
    [InlineData("ignored folder")]
    [InlineData("in an ignored folder")]
    [InlineData("folder with work")]
    [InlineData("wildcard")]
    [InlineData("outside Git")]
    public void A_closed_conversation_with_work_left_or_unverifiable_keeps_its_reservation(string left)
    {
        string repository = Committed(), target = Path.Join(repository, "Kept.cs");
        string other = Path.Join(repository, left switch { "untracked" => "New.cs", "ignored" => "Key.private", "ignored folder" => "local", "in an ignored folder" => @"local\deep\notes.txt", "folder with work" => "src", "wildcard" => "*.cs", "outside Git" => @"..\loose.txt", _ => "Kept.cs" });
        var box = iso.Box();
        Registry("conv-a");
        // Typed in another case than on disk: Git's own path filter would find nothing there.
        string held = Reservations.Reserve(box, "claude", [target.ToLowerInvariant(), other.ToLowerInvariant()], "refonte", 600, session: "conv-a")["id"]!.ToString();
        Registry("conv-a", alive: false);
        if (left == "deleted") File.Delete(target);
        else if (left is "ignored folder" or "in an ignored folder" or "folder with work")
        {
            string inside = left == "folder with work" ? "src" : @"local\deep";
            Directory.CreateDirectory(Path.Join(repository, inside));
            File.WriteAllText(Path.Join(repository, inside, "notes.txt"), "work\n");
        }
        else if (left != "wildcard") File.WriteAllText(other, "work\n");
        if (left == "staged") { Native.Git(repository, "add", "."); }

        string refused = JsonNode.Parse(EditBy("claude", target))!["hookSpecificOutput"]!["permissionDecisionReason"]!.ToString();
        Assert.Contains("conversation est fermée", refused); Assert.Contains($"release(id=\"{held}\")", refused);
        Assert.Contains($"release(id=\"{held}\", force=true)", EditReason(EditBy("antigravity", target)));
        Assert.Contains("conversation est fermée", Assert.Throws<RelayError>(() => Reservations.Reserve(box, "claude", [target], "suite", session: "other")).Message);
        Assert.Contains(Reservations.Active(box), r => r["id"]?.ToString() == held);
        static string EditReason(string output) => JsonNode.Parse(output)!["reason"]!.ToString();
    }

    [Fact]
    public void Nothing_proves_a_conversation_closed_when_the_registry_cannot_say()
    {
        string repository = Committed(), target = Path.Join(repository, "Kept.cs"), sessions = Path.Join(iso.Root, "claude-sessions");
        var box = iso.Box();
        void Kept(string id) { Assert.Contains(id, EditBy("claude", target)); Assert.Contains(Reservations.Active(box), r => r["id"]?.ToString() == id); }
        Registry("conv-b");
        string unseen = Reservations.Reserve(box, "claude", [target], "jamais vue au registre", session: "conv-a")["id"]!.ToString();
        Kept(unseen);
        Reservations.Release(box, "claude", unseen);

        Registry("conv-a");
        string held = Reservations.Reserve(box, "claude", [target], "refonte", session: "conv-a")["id"]!.ToString();
        File.Delete(Path.Join(sessions, "conv-a.json"));
        File.WriteAllText(Path.Join(sessions, "1.json"), "{");
        Kept(held);
        File.WriteAllText(Path.Join(sessions, "1.json"), new JsonObject { ["pid"] = Environment.ProcessId }.ToJsonString());   // alive, conversation not said
        Kept(held);
        Directory.Delete(sessions, true);
        Kept(held);
        Reservations.Release(box, "claude", held);

        // Codex and Antigravity have no such registry: the duration stays the rule, until Codex archives the conversation.
        Registry("conv-b");
        string codex = Reservations.Reserve(box, "codex", [target], "refonte", session: "conv-a")["id"]!.ToString();
        Assert.Contains("deny", EditBy("claude", target));
        Assert.Contains(Reservations.Active(box), r => r["id"]?.ToString() == codex);
    }

    /// <summary>The relay archives its finished Codex chats: one that forgot release() must not refuse its files to the next chat.</summary>
    [Fact]
    public void A_reservation_forgotten_by_an_archived_codex_conversation_ends_when_its_files_are_needed()
    {
        string repository = Committed(), target = Path.Join(repository, "Kept.cs"), db = Path.Join(iso.CodexHome, "state_5.sqlite");
        var box = iso.Box();
        string Reserve() => Reservations.Reserve(box, "codex", [target], "refonte", session: "chat-a")["id"]!.ToString();
        string held = Reserve();
        Sqlite.Run(db, CodexSchema + $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('chat-a',{Sqlite.Q(target)},{Sqlite.Q(repository)},0);");
        Assert.Contains("deny", EditBy("codex", target));
        Sqlite.Run(db, "UPDATE threads SET archived=1;");
        Assert.DoesNotContain("deny", EditBy("codex", target));
        Assert.Equal("conversation-ended", RelayBox.ReadJson(Path.Join(box.Root, "reservations", held + ".json"))?["released_by"]?.ToString());

        // Work left uncommitted there: kept, and said.
        held = Reserve();
        File.WriteAllText(target, "work\n");
        string refused = EditBy("codex", target);
        Assert.Contains("deny", refused); Assert.Contains(held, refused);
        Assert.Contains("conversation est fermée", JsonNode.Parse(refused)!["hookSpecificOutput"]!["permissionDecisionReason"]!.ToString());
    }

    [Fact]
    public void Commit_guard_says_when_the_holder_is_a_closed_conversation_and_checks_the_right_repository()
    {
        string repository = Committed(), target = Path.Join(repository, "Kept.cs");
        var box = iso.Box();
        Registry("conv-a");
        string held = Reservations.Reserve(box, "claude", [target], "refonte", session: "conv-a")["id"]!.ToString();
        File.WriteAllText(target, "work\n");
        Native.Git(repository, "add", ".");
        var open = Native.Run(["--staged"], cwd: repository, env: new Dictionary<string, string?> { ["NEXUS_RELAY_AGENT"] = "claude", ["CLAUDE_CODE_SESSION_ID"] = "other" });
        Assert.Equal(1, open.Code); Assert.Contains($"release(id=\"{held}\")", open.Err);   // as the edit guard, it says what the id is for
        Registry("conv-a", alive: false);
        // In a hook, Git names its own repository in these variables: followed, they would show another one, unchanged.
        string clean = Path.Join(iso.Root, "clean");
        Directory.CreateDirectory(clean);
        Native.Git(clean, "init", "-q");
        var refused = Native.Run(["--staged"], cwd: repository, env: new Dictionary<string, string?> { ["NEXUS_RELAY_AGENT"] = "claude", ["CLAUDE_CODE_SESSION_ID"] = "other" });
        Assert.Equal(1, refused.Code);
        Assert.Contains("conversation est fermée", refused.Err); Assert.Contains(held, refused.Err);
        iso.Set("GIT_DIR", Path.Join(clean, ".git")); iso.Set("GIT_WORK_TREE", clean);
        Assert.Contains("deny", EditBy("claude", target));
    }

    [Fact]
    public void Reservations_without_a_known_conversation_are_never_mixed_up()
    {
        var box = iso.Box();
        string folder = Path.Join(iso.Root, "produit");
        JsonObject Tool(string name, JsonObject args) => McpServer.CallToolPayload(name, args, "claude");
        JsonObject Paths(string reason) => new() { ["paths"] = new JsonArray(folder), ["reason"] = reason };
        string a = Tool("reserve", Paths("travail de A"))["id"]!.ToString();
        Assert.Equal(a, Tool("reserve", Paths("travail de A"))["id"]?.ToString());   // extended
        string b = Tool("reserve", Paths("travail de B"))["id"]!.ToString();
        Assert.NotEqual(a, b);
        var refused = Tool("release", new());
        Assert.Equal("error", refused["status"]?.ToString());
        Assert.Contains(a, refused["error"]?.ToString()); Assert.Contains(b, refused["error"]?.ToString());
        Assert.Equal(2, Reservations.Active(box).Count);
        Tool("release", new() { ["id"] = a });
        Assert.Equal([b], Tool("release", new())["released"]!.AsArray().Select(r => r!.ToString()));   // a single one: no doubt
    }

    [Fact]
    public void Edit_guard_lease_ends_with_the_last_parallel_call_or_the_turn()
    {
        Native.Git(iso.Root, "init", "-q");
        string target = Path.Join(iso.Root, "suivi.md");
        JsonObject Edit(string id) => new() { ["session_id"] = "root-c", ["tool_use_id"] = id, ["tool_name"] = "Write", ["tool_input"] = new JsonObject { ["file_path"] = target } };
        Native.Run(["--edit-guard", "claude"], Edit("appel-3").ToJsonString());
        Native.Run(["--edit-guard", "claude"], Edit("appel-4").ToJsonString());
        File.WriteAllText(target, "contenu");
        var box = iso.Box();
        Native.Run(["--edit-guard", "claude", "--finish-tool"], Edit("appel-3").ToJsonString());
        Assert.Single(Reservations.Active(box));  // appel-4 still running
        Native.Run(["--edit-guard", "claude", "--finish-tool"], Edit("appel-4").ToJsonString());
        Assert.Empty(Reservations.Active(box));  // dirty and untracked: released all the same

        Native.Run(["--edit-guard", "claude"], Edit("appel-5").ToJsonString());  // its completion event never comes
        Native.Run(["--edit-guard", "claude", "--finish-session"], new JsonObject { ["session_id"] = "root-c" }.ToJsonString());
        Assert.Empty(Reservations.Active(box));
    }

    [Fact]
    public void Commit_guard_ignores_automatic_leases_and_honours_explicit_reservations()
    {
        // 02/11: Antigravity's automatic reservation of a modified script outlived its turn and refused Claude's commit
        // for an hour. Automatic leases are advisory: only an explicit reserve() refuses a commit.
        string repository = Path.Join(iso.Root, "repo");
        Directory.CreateDirectory(repository);
        Native.Git(repository, "init", "-q");
        string target = Path.Join(repository, "Repair.ps1");
        var step = new JsonObject { ["conversationId"] = "agy-1", ["stepIdx"] = 7, ["toolCall"] = new JsonObject { ["args"] = new JsonObject { ["TargetFile"] = target } } };
        Assert.Equal("", Native.Run(["--edit-guard", "antigravity"], step.ToJsonString()).Out);
        File.WriteAllText(target, "change = 1\n");
        Native.Git(repository, "add", "Repair.ps1");
        var claude = new Dictionary<string, string?> { ["NEXUS_RELAY_AGENT"] = "claude", ["CLAUDE_CODE_SESSION_ID"] = "claude-1" };
        var during = Native.Run(["--staged"], cwd: repository, env: claude);
        Assert.True(during.Code == 0, during.Err);
        var box = iso.Box();
        Reservations.Reserve(box, "antigravity", [target], "script en cours de refonte", session: "agy-1");
        var refused = Native.Run(["--staged"], cwd: repository, env: claude);
        Assert.Equal(1, refused.Code);
        Assert.Contains("Repair.ps1", refused.Err);
    }
    [Fact]
    public void Commit_guard_allows_siblings_and_rejects_other_chats()
    {
        string repository = Path.Join(iso.Root, "repo");
        Directory.CreateDirectory(repository);
        Native.Git(repository, "init", "-q");
        string target = Path.Join(repository, "a.py");
        File.WriteAllText(target, "change = 1\n");
        Native.Git(repository, "add", "a.py");
        var box = iso.Box();
        string heldId = Reservations.Reserve(box, "codex", [target], "parent's work", session: "root-a")["id"]!.ToString();
        var env = new Dictionary<string, string?> { ["NEXUS_RELAY_AGENT"] = "codex", ["CODEX_SESSION_ID"] = "root-a" };
        foreach (string child in new[] { "child-1", "child-2" })
        {
            var same = Native.Run(["--staged"], cwd: repository, env: new Dictionary<string, string?>(env) { ["CODEX_THREAD_ID"] = child });
            Assert.True(same.Code == 0, same.Err);
        }
        var other = Native.Run(["--staged"], cwd: repository, env: new Dictionary<string, string?>(env) { ["CODEX_SESSION_ID"] = "root-b", ["CODEX_THREAD_ID"] = "child-3" });
        Assert.Equal(1, other.Code);
        Assert.Contains("a.py", other.Err);
        Assert.Equal(heldId, Reservations.Active(box)[0]["id"]?.ToString());  // checking never releases or changes its owner
        var legacy = Native.Run(["--staged"], cwd: repository, env: new Dictionary<string, string?> { ["NEXUS_RELAY_AGENT"] = "codex", ["CODEX_THREAD_ID"] = "root-a" });
        Assert.Equal(0, legacy.Code);
    }

    /// <summary>The commit guard under a parent that is gone, as npm started from Git Bash leaves it: cmd starts a second cmd and
    /// ends; only then does the second one run the engine.</summary>
    private Ran StagedWithoutParent(string repository, Dictionary<string, string?> session)
    {
        string run = Path.Join(iso.Root, "orphan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Join(run, "first.cmd"), "@start \"\" /b cmd /d /c \"%RUN%\\second.cmd\" >nul 2>nul <nul\r\n");
        File.WriteAllText(Path.Join(run, "second.cmd"), "@echo off\r\n:wait\r\nif not exist \"%RUN%\\go\" (ping -n 2 127.0.0.1 >nul & goto wait)\r\n"
            + "\"%ENGINE%\" --staged >\"%RUN%\\out\" 2>\"%RUN%\\err\"\r\n>\"%RUN%\\code.part\" echo %errorlevel%\r\nmove /y \"%RUN%\\code.part\" \"%RUN%\\code\" >nul\r\n");
        var env = new Dictionary<string, string?>(session) { ["NEXUS_RELAY_AGENT"] = null, ["RUN"] = run, ["ENGINE"] = Native.Exe };
        // Kept open until the end: Windows gives its pid to no other process meanwhile.
        using var parent = System.Diagnostics.Process.Start(Native.Start("cmd", ["/d", "/c", Path.Join(run, "first.cmd")], repository, env))!;
        Assert.True(parent.WaitForExit(20_000), "the parent did not end");
        File.WriteAllText(Path.Join(run, "go"), "");
        Wait.Until(() => File.Exists(Path.Join(run, "code")), 30, "the orphan commit guard");
        return new(int.Parse(File.ReadAllText(Path.Join(run, "code")), System.Globalization.CultureInfo.InvariantCulture), File.ReadAllText(Path.Join(run, "out")), File.ReadAllText(Path.Join(run, "err")));
    }

    [Theory]
    [InlineData("claude", "CLAUDE_CODE_SESSION_ID", "codex", "CODEX_THREAD_ID")]
    [InlineData("codex", "CODEX_THREAD_ID", "antigravity", "ANTIGRAVITY_CONVERSATION_ID")]
    [InlineData("codex", "CODEX_SESSION_ID", "claude", "CLAUDE_CODE_SESSION_ID")]
    [InlineData("antigravity", "ANTIGRAVITY_CONVERSATION_ID", "claude", "CLAUDE_CODE_SESSION_ID")]
    public void Commit_guard_recognizes_the_session_when_the_parent_chain_is_cut(string agent, string variable, string otherAgent, string otherVariable)
    {
        // 2026-12-31: npm started from Git Bash left a parent that is gone; the guard took Claude for the user and refused its own files.
        string repository = Path.Join(iso.Root, "repo");
        Directory.CreateDirectory(repository);
        Native.Git(repository, "init", "-q");
        string target = Path.Join(repository, "a.py");
        File.WriteAllText(target, "change = 1\n");
        Native.Git(repository, "add", "a.py");
        Reservations.Reserve(iso.Box(), agent, [target], "my work", session: "chat-a");
        void Refused(Dictionary<string, string?> session, string journaled)
        {
            string file = Path.Join(iso.Root, "journal", "relay", journaled, $"{DateTime.UtcNow:yyyy-MM}.jsonl");
            int before = File.Exists(file) ? File.ReadAllLines(file).Length : 0;
            var ran = StagedWithoutParent(repository, session);
            Assert.Equal(1, ran.Code);
            Assert.Contains("a.py", ran.Err);
            string line = Assert.Single(File.ReadAllLines(file).Skip(before));
            var row = JsonNode.Parse(line)!;
            // As for a refused edit, `app` names a peer: null for another conversation of the same AI.
            Assert.Equal(("commit_guard", "refus", journaled == agent ? null : agent, "fichier réservé", journaled), (row["action"]!.ToString(), row["issue"]!.ToString(), row["app"]?.ToString(), row["erreur"]!.ToString(), row["agent"]!.ToString()));
            Assert.DoesNotContain("a.py", line); Assert.DoesNotContain("my work", line);
        }

        var same = StagedWithoutParent(repository, new() { [variable] = "chat-a" });
        Assert.True(same.Code == 0, same.Err);
        Refused(new() { [variable] = "chat-b" }, agent);
        Refused(new() { [otherVariable] = "chat-a" }, otherAgent);
        // Two AIs' ids do not say which one commits, and CLAUDECODE alone names no conversation: nobody's files pass.
        Refused(new() { [variable] = "chat-a", [otherVariable] = "chat-c" }, "unknown");
        Refused(new() { ["CLAUDECODE"] = "1" }, "unknown");
    }

    [Fact]
    public void Commit_guard_failure_refuses_the_commit_and_is_journaled()
    {
        string plain = Path.Join(iso.Root, "no-repository");
        Directory.CreateDirectory(plain);
        var ran = Native.Run(["--staged"], cwd: plain, env: new Dictionary<string, string?> { ["GIT_CEILING_DIRECTORIES"] = iso.Root });
        Assert.Equal(1, ran.Code);
        var row = JsonNode.Parse(Assert.Single(File.ReadAllLines(Path.Join(iso.Root, "journal", "relay", "claude", $"{DateTime.UtcNow:yyyy-MM}.jsonl"))))!;
        Assert.Equal(("commit_guard", "✗", "IOException"), (row["action"]!.ToString(), row["issue"]!.ToString(), row["erreur"]!.ToString()));
    }

    [Fact]
    public void Commit_guard_defaults_to_the_repositories_under_the_system_drive_Nexus_folder()
    {
        // Without -Root the guard goes to the Nexus workstation poles (<system drive>\Nexus\NexusHarness…), not to
        // OneDrive; with no such folder it says to pass -Root instead of silently doing nothing.
        string drive = Path.Join(iso.Root, "drive");
        string repository = Path.Join(drive, "Nexus", "NexusHarness", "Product");
        Directory.CreateDirectory(repository);
        Native.Git(repository, "init", "-q");
        string script = Path.Join(Paths.Repo(), "scripts", "install_commit_guard.ps1");
        string[] args = ["-NoProfile", "-NonInteractive", "-File", script];
        var install = Native.RunFile("pwsh", args, env: new Dictionary<string, string?> { ["SystemDrive"] = drive });
        Assert.True(install.Code == 0, install.Err + install.Out);
        Assert.Contains("Garde de commit NexusRelay", File.ReadAllText(Path.Join(repository, ".git", "hooks", "pre-commit")));
        var none = Native.RunFile("pwsh", args, env: new Dictionary<string, string?> { ["SystemDrive"] = Path.Join(iso.Root, "empty") });
        Assert.NotEqual(0, none.Code);
        Assert.Contains("-Root", none.Err + none.Out);
    }

    [Fact]
    public void Git_commit_hooks_call_the_installed_engine_through_its_stable_path()
    {
        // The hooks installed by scripts/install_commit_guard.ps1, run by Git's own sh with HOME pointing at a fixture
        // profile whose ~/.nexus/nexus-relay/bin holds the engine.
        string bin = Path.Join(iso.Home, ".nexus", "nexus-relay", "bin");
        Directory.CreateDirectory(bin);
        foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.TopDirectoryOnly))
            File.Copy(file, Path.Join(bin, Path.GetFileName(file)));
        string repository = Path.Join(iso.Root, "guarded");
        Directory.CreateDirectory(repository);
        Native.Git(repository, "init", "-q");
        Native.Git(repository, "config", "user.email", "fixture@example.org");
        Native.Git(repository, "config", "user.name", "Fixture");
        // A guard installed before 1.13.2 carries the old marker ("Nexus Relay"): still ours, so it is replaced.
        string legacyHook = Path.Join(repository, ".git", "hooks", "pre-commit");
        File.WriteAllText(legacyHook, "#!/bin/sh\n# Garde de commit Nexus Relay (ancienne)\nexit 1\n");
        var install = Native.Pwsh(Path.Join(Paths.Repo(), "scripts", "install_commit_guard.ps1"), "-Root", repository);
        Assert.True(install.Code == 0, install.Err + install.Out);
        Assert.Contains("pre-commit", install.Out);
        Assert.Contains("Garde de commit NexusRelay", File.ReadAllText(legacyHook));
        string target = Path.Join(repository, "réservé.txt");
        File.WriteAllText(target, "x");
        var box = iso.Box();
        Reservations.Reserve(box, "antigravity", [target], "fixture held by another agent");
        Native.Git(repository, "add", "réservé.txt");
        var env = new Dictionary<string, string?> { ["HOME"] = iso.Home, ["NEXUS_RELAY_AGENT"] = "codex" };
        var refused = Native.RunFile("git", ["-C", repository, "commit", "-q", "-m", "fixture"], env: env);
        Assert.NotEqual(0, refused.Code);
        Reservations.Release(box, "antigravity");
        var accepted = Native.RunFile("git", ["-C", repository, "commit", "-q", "-m", "fixture"], env: env);
        Assert.True(accepted.Code == 0, accepted.Err);
    }

    [Fact]
    public void History_registration_never_adopts_a_human_child_or_current_chat()
    {
        string documents = Path.Join(iso.Root, "Documents");
        iso.Set("NEXUS_RELAY_CODEX_WORKSPACE", documents);
        iso.Set("NEXUS_RELAY_CODEX_PROJECT", "Documents");
        iso.Set("NEXUS_RELAY_CODEX_PROJECT_ID", "official-fixture-id");
        iso.Set("CODEX_SESSION_ID", "parent");
        var box = iso.Box();
        var sql = new StringBuilder(CodexSchema);
        foreach (string chat in new[] { "relay", "renamed", "human", "quoted", "child", "parent" })
        {
            var ask = box.Post("claude", "codex", "fixture", "ownership");
            // "relay": a wake written before 1.13.2 ("Nexus Relay"); "renamed": the current one ("NexusRelay").
            string text = chat == "renamed" ? AppAutomation.WakeText([ask.Id]) : $"Nexus Relay : message d'un pair pour toi, read(id=\"{ask.Id}\").";
            if (chat == "quoted") text = "A user quote: " + text;
            string log = Path.Join(iso.Root, chat + ".jsonl");
            File.WriteAllText(log, new JsonObject { ["type"] = "response_item", ["payload"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = text }) } }.ToJsonString() + "\n");
            sql.Append(System.Globalization.CultureInfo.InvariantCulture, $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES({Sqlite.Q(chat)},{Sqlite.Q(log)},{Sqlite.Q(documents)},1);");
            if (chat != "human") box.Event(ask.Id, "réveil", new() { ["status"] = "started", ["conversation"] = chat });
        }
        sql.Append("INSERT INTO thread_spawn_edges VALUES('relay','child');");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), sql.ToString());
        var result = Native.Json("--register-known-relay-chats");
        Assert.Equal(["relay", "renamed"], (result["registered"] as JsonArray)!.Select(n => n!.ToString()));
        var registry = box.State("codex-owned")!;
        Assert.Equal(["relay", "renamed"], registry["threads"]!.AsObject().Select(p => p.Key));
        Assert.Equal("verified-relay-history", registry["threads"]!["relay"]!["origin"]?.ToString());
        Assert.Equal(0, Native.Json("--register-known-relay-chats")["count"]!.GetValue<int>());
    }

    [Fact]
    public void Default_codex_project_keeps_the_name_the_user_gave_it()
    {
        // The user adds the Codex project by hand: the current name and the one used before 1.13.2 both work.
        var space = CodexSpace.Configured();
        Assert.Equal("NexusRelay", space["label"]?.ToString());
        string wake = AppAutomation.WakeText(["fixture"]);
        Assert.StartsWith("NexusRelay", wake, StringComparison.Ordinal);
        Assert.Contains(CodexSpace.WakePrefixes, prefix => wake.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static JsonNode Activity() => Native.Json("--activity-status");

    [Fact]
    public void Codex_subagent_and_exec_threads_without_journal_do_not_make_the_app_busy()
    {
        string log = Path.Join(iso.Root, "rollout.jsonl");
        File.WriteAllText(log, """{"timestamp": "2000-01-01T00:00:00Z", "payload": {"type": "task_complete"}}""" + "\n");
        string gone = Path.Join(iso.Root, "deleted.jsonl");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), CodexSchema +
            $"INSERT INTO threads VALUES('chat',{Sqlite.Q(log)},'workspace',0,'vscode');" +
            $"INSERT INTO threads VALUES('exec',{Sqlite.Q(gone)},'workspace',0,'exec');" +
            $"INSERT INTO threads VALUES('subagent',{Sqlite.Q(gone)},'workspace',0,{Sqlite.Q("""{"subagent":{"thread_spawn":{"parent_thread_id":"chat","depth":1}}}""")});");
        Assert.Equal("idle", Activity()["codex"]?["status"]?.ToString());
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), $"INSERT INTO threads VALUES('lost',{Sqlite.Q(gone)},'workspace',0,'vscode');");
        Assert.Equal("unknown", Activity()["codex"]?["status"]?.ToString());
    }

    [Fact]
    public void A_blank_Codex_chat_without_journal_does_not_make_the_app_busy()
    {
        // 2026-12-01: a chat opened on 06/11 and never used (no first message, no tokens, journal gone) kept Codex "unknown",
        // so the relay never restarted Codex with its debugging port. A used chat that lost its journal stays unknown, even
        // with has_user_event at 0: the Codex app leaves that column at 0 for chats that ran turns.
        string gone = Path.Join(iso.Root, "deleted.jsonl");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"),
            "CREATE TABLE threads(id TEXT,rollout_path TEXT,cwd TEXT,archived INTEGER,source TEXT DEFAULT 'vscode',tokens_used INTEGER NOT NULL DEFAULT 0,has_user_event INTEGER NOT NULL DEFAULT 0,first_user_message TEXT NOT NULL DEFAULT ''); CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);" +
            $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('blank',{Sqlite.Q(gone)},'workspace',0);");
        Assert.Equal("idle", Activity()["codex"]?["status"]?.ToString());
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), $"INSERT INTO threads(id,rollout_path,cwd,archived,first_user_message) VALUES('used',{Sqlite.Q(gone)},'workspace',0,'NexusRelay: message from a peer for you');");
        Assert.Equal("unknown", Activity()["codex"]?["status"]?.ToString());
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), "DELETE FROM threads WHERE id='used';" + $"INSERT INTO threads(id,rollout_path,cwd,archived,tokens_used) VALUES('tokens',{Sqlite.Q(gone)},'workspace',0,129677);");
        Assert.Equal("unknown", Activity()["codex"]?["status"]?.ToString());
    }

    [Fact]
    public void A_compressed_Codex_journal_is_read()
    {
        // 2026-12-01: Codex compresses an idle chat's rollout to rollout-….jsonl.zst; the relay took the chat for one without
        // a journal and kept Codex "unknown". The compressed journal is read: finished turn idle, unfinished turn working.
        string log = Path.Join(iso.Root, "rollout.jsonl");
        void Compress(string jsonl)
        {
            using var file = File.Create(log + ".zst");
            using var zstd = new System.IO.Compression.ZstandardStream(file, System.IO.Compression.CompressionMode.Compress);
            zstd.Write(System.Text.Encoding.UTF8.GetBytes(jsonl));
        }
        Compress("""{"timestamp": "2000-01-01T00:00:00Z", "payload": {"type": "task_started"}}""" + "\n" + """{"timestamp": "2000-01-01T00:01:00Z", "payload": {"type": "task_complete"}}""" + "\n");
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), CodexSchema + $"INSERT INTO threads VALUES('packed',{Sqlite.Q(log)},'workspace',0,'vscode');");
        Assert.Equal("idle", Activity()["codex"]?["status"]?.ToString());
        Compress("""{"timestamp": "2000-01-01T00:00:00Z", "payload": {"type": "task_started"}}""" + "\n");
        Assert.Equal("working", Activity()["codex"]?["status"]?.ToString());
    }

    [Fact]
    public void Codex_long_running_turn_remains_busy_until_durable_completion()
    {
        string log = Path.Join(iso.Root, "rollout.jsonl");
        File.WriteAllText(log, """{"timestamp": "2000-01-01T00:00:00Z", "payload": {"type": "task_started"}}""" + "\n");
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddHours(-2));
        Sqlite.Run(Path.Join(iso.CodexHome, "state_5.sqlite"), CodexSchema + $"INSERT INTO threads(id,rollout_path,cwd,archived) VALUES('long',{Sqlite.Q(log)},'workspace',0);");
        Assert.Equal("working", Activity()["codex"]?["status"]?.ToString());
        File.AppendAllText(log, """{"timestamp": "2000-01-01T02:00:00Z", "payload": {"type": "task_complete"}}""" + "\n");
        Assert.Equal("idle", Activity()["codex"]?["status"]?.ToString());
        File.Delete(log);
        Assert.Equal("unknown", Activity()["codex"]?["status"]?.ToString());
    }

    [Fact]
    public void Antigravity_old_incomplete_transcript_remains_busy_and_missing_is_unknown()
    {
        string root = Path.Join(iso.Gemini, "antigravity");
        const string conversation = "12345678-1234-1234-1234-123456789abc";
        Sqlite.Run(Path.Join(root, "conversations", conversation + ".db"), "CREATE TABLE steps(idx INTEGER,step_type INTEGER,step_payload BLOB); INSERT INTO steps VALUES(1,1,X'616374697665');");
        string transcript = Path.Join(root, "brain", conversation, ".system_generated", "logs", "transcript.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllText(transcript, """{"created_at": "2000-01-01T00:00:00Z", "type": "GENERIC", "status": "RUNNING"}""" + "\n");
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddHours(-2));
        Assert.Equal("working", Activity()["antigravity"]?["status"]?.ToString());
        File.AppendAllText(transcript, """{"created_at": "2000-01-01T02:00:00Z", "type": "PLANNER_RESPONSE", "status": "DONE"}""" + "\n");
        Assert.Equal("idle", Activity()["antigravity"]?["status"]?.ToString());
        File.Delete(transcript);
        Assert.Equal("unknown", Activity()["antigravity"]?["status"]?.ToString());
    }

    [Fact]
    public void Antigravity_turn_stopped_on_a_finished_step_long_ago_is_not_an_agent_at_work()
    {
        // 11/11: conversations of 29/10 ending on a failed hook (GENERIC ERROR) or a system message (DONE) made
        // "an agent is working" true for good: 17 wakes of Antigravity postponed instead of restarting it.
        string root = Path.Join(iso.Gemini, "antigravity");
        const string conversation = "12345678-1234-1234-1234-123456789abd";
        Sqlite.Run(Path.Join(root, "conversations", conversation + ".db"), "CREATE TABLE steps(idx INTEGER,step_type INTEGER,step_payload BLOB); INSERT INTO steps VALUES(1,1,X'616374697665');");
        string transcript = Path.Join(root, "brain", conversation, ".system_generated", "logs", "transcript.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        string Step(string type, string status, DateTimeOffset at, string extra = "") => $$"""{"created_at": "{{at.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}}", "type": "{{type}}", "status": "{{status}}"{{extra}}}""" + "\n";
        File.WriteAllText(transcript, Step("GENERIC", "ERROR", DateTimeOffset.UtcNow.AddMinutes(-5)));
        Assert.Equal("working", Activity()["antigravity"]?["status"]?.ToString());
        File.WriteAllText(transcript, Step("GENERIC", "ERROR", DateTimeOffset.UtcNow.AddDays(-13)));
        Assert.Equal("idle", Activity()["antigravity"]?["status"]?.ToString());
        File.WriteAllText(transcript, Step("SYSTEM_MESSAGE", "DONE", DateTimeOffset.UtcNow.AddDays(-13)));
        Assert.Equal("idle", Activity()["antigravity"]?["status"]?.ToString());
        File.WriteAllText(transcript, Step("PLANNER_RESPONSE", "DONE", DateTimeOffset.UtcNow.AddDays(-13), """, "tool_calls": [{"name": "run_command"}]"""));
        Assert.Equal("working", Activity()["antigravity"]?["status"]?.ToString());
    }

    [Fact]
    public void Quota_reads_the_selected_family_and_observation_time()
    {
        string path = Path.Join(iso.Root, "quota.json");
        iso.Set("NEXUS_RELAY_KEYPAD_QUOTA", path);
        var observed = DateTimeOffset.UtcNow;
        var data = new JsonObject
        {
            ["lu"] = observed.ToString("O"), ["groupeSelectionne"] = "gemini",
            ["groupes"] = new JsonArray(
                new JsonObject { ["groupe"] = "gemini", ["cinq"] = true, ["utilise"] = 0.8, ["fin"] = observed.AddHours(1).ToString("O") },
                new JsonObject { ["groupe"] = "gemini", ["cinq"] = false, ["utilise"] = 0.3, ["fin"] = null },
                new JsonObject { ["groupe"] = "argon", ["cinq"] = false, ["utilise"] = 1.0, ["fin"] = null }),
        };
        JsonNode Read() { File.WriteAllText(path, data.ToJsonString()); return Native.Json("--quota-status"); }
        var result = Read();
        Assert.Null(result["blocked_reason"]);
        Assert.Equal("gemini", result["usage"]?["selected_family"]?.ToString());
        Assert.Equal(data["lu"]!.ToString(), result["usage"]?["read_at"]?.ToString());
        data["groupeSelectionne"] = "argon";
        result = Read();
        Assert.Contains("argon", result["blocked_reason"]!.ToString());
        data["groupeSelectionne"] = null;
        Assert.Null(Read()["blocked_reason"]);
        data["groupeSelectionne"] = "gemini";
        data["groupes"]![0]!["utilise"] = 1;
        data["groupes"]![0]!["fin"] = observed.AddSeconds(-1).ToString("O");
        Assert.Null(Read()["blocked_reason"]);
        data["lu"] = observed.AddHours(-7).ToString("O");
        data["groupeSelectionne"] = "argon";
        result = Read();
        Assert.Equal("unknown", result["usage"]?["status"]?.ToString());
        Assert.Null(result["blocked_reason"]);
    }

    [Fact]
    public void User_application_survives_caller_job_with_negative_control()
    {
        // Built and run in this test's own folder: the fixture keeps its state files next to itself, and a shared
        // folder (~\.nexus\build\nexusrelay\lifetime, with its obj) let two test runs at once (another session's test
        // gate) publish over and delete each other's files.
        string output = Path.Join(iso.Root, "lifetime");
        string build = Path.Join(iso.Root, "lifetime-build") + "/"; // not '\': before a closing quote, it would escape it
        var published = Native.RunFile("dotnet", ["publish", Path.Join(Paths.Repo(), "tests", "native_lifetime", "LifetimeFixture.csproj"), "-c", "Release", "-o", output, "-p:NexusRelayBuild=" + build, "--nologo", "-v", "q"], cwd: Paths.Repo(), timeoutS: 600);  // from the repository: global.json pins the SDK
        Assert.True(published.Code == 0, published.Out + published.Err);
        var result = Native.RunFile(Path.Join(output, "LifetimeFixture.exe"), ["--test"], timeoutS: 600);
        Assert.True(result.Code == 0, result.Out + result.Err);
        var lines = result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.Equal(2, lines.Count);
        foreach (var (line, broker) in lines.Zip(NotBrokerThenBroker))
        {
            Assert.True(line["ok"]!.GetValue<bool>());
            Assert.Equal(broker, line["broker"]!.GetValue<bool>());
            Assert.True(line["caller_in_job"]!.GetValue<bool>());
            Assert.Equal(!broker, line["child_in_caller_job"]!.GetValue<bool>());
            Assert.Equal(broker, line["survived_job_close"]!.GetValue<bool>());
            Assert.Equal(broker, line["child_normal_exit"]!.GetValue<bool>());
        }
        Assert.False(Directory.Exists(Path.Join(Paths.Repo(), "tests", "native_lifetime", "bin")));
        Assert.False(Directory.Exists(Path.Join(Paths.Repo(), "tests", "native_lifetime", "obj")));
    }

    /// <summary>
    /// No app is driven through a debugging port (16/12/2026): Codex through its official app server, Antigravity through
    /// its sidecar. The engine neither opens one (launch argument) nor reads one (DevTools list or WebSocket).
    /// </summary>
    [Fact]
    public void No_app_is_reached_through_a_debugging_port()
    {
        string[] forbidden = ["remote-debugging-port", "remote-debugging-address", "/json/list", "webSocketDebuggerUrl", "Runtime.evaluate", "Input.dispatch"];
        foreach (string file in Directory.EnumerateFiles(Path.Join(Paths.Repo(), "native"), "*.cs"))
        {
            string text = File.ReadAllText(file);
            foreach (string word in forbidden) Assert.False(text.Contains(word, StringComparison.Ordinal), $"{Path.GetFileName(file)} contains {word}");
        }
        Assert.Equal(2, Native.Run(["--recover-app", "codex"]).Code);
    }

    [Fact]
    public void Sidecar_wakes_on_new_message_and_skips_finished_claims_unread()
    {
        var box = iso.Box();
        using var changed = new AutoResetEvent(false);
        using var watcher = NativeSidecar.MessagesWatcher(box.Root, changed);
        Assert.NotNull(watcher);
        Assert.False(changed.WaitOne(200), "No message, no wake");
        var message = box.Post("claude", "antigravity", "Wake fixture", "native-wake");
        Assert.True(changed.WaitOne(2000), "A posted message wakes the sidecar loop at once");
        Assert.True(box.Claim(message.Id, 1, "sidecar"));
        Assert.Single(box.AllClaims());
        Assert.Empty(box.AllClaims((id, attempt) => id == message.Id && attempt == 1));
    }

    [Fact]
    public void Sidecar_delivers_by_official_adapter_and_reuses_topic()
    {
        var box = iso.Box();
        var info = box.Post("claude", "antigravity", "Context only", "native-delivery", info: true);
        var first = box.Post("claude", "antigravity", "Technical fixture", "native-delivery");
        string calls = Path.Join(iso.Root, "calls.jsonl");
        const string conversation = "12345678-1234-1234-1234-123456789abc";
        string folder = Path.Join(iso.Gemini, "antigravity", "conversations");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Join(folder, conversation + ".db"), "");
        string script = Path.Join(iso.Root, "fake_agentapi.ps1");
        File.WriteAllText(script, """
            $line = ConvertTo-Json -Compress -InputObject @($args)
            [IO.File]::AppendAllText($env:TEST_CALLS, $line + "`n", [Text.UTF8Encoding]::new($false))

            """ + "'" + new JsonObject { ["response"] = new JsonObject { ["newConversation"] = new JsonObject { ["conversationId"] = conversation } } }.ToJsonString() + "'\n", new UTF8Encoding(true));
        var start = Native.Start(Native.Exe, ["--sidecar"], env: new Dictionary<string, string?>
        {
            ["NEXUS_RELAY_AGENTAPI"] = new JsonArray("pwsh", "-NoProfile", "-NonInteractive", "-File", script).ToJsonString(),
            ["TEST_CALLS"] = calls,
        });
        using var sidecar = Process.Start(start)!;
        try
        {
            Wait.Until(() => box.HasEvent(first.Id, "livré"), 20, "first delivery");
            var second = box.Post("claude", "antigravity", "Next fixture", "native-delivery");
            Wait.Until(() => box.HasEvent(second.Id, "livré"), 20, "second delivery");
            var requests = File.ReadAllLines(calls).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!.AsArray().Select(n => n!.ToString()).ToList()).ToList();
            Assert.Equal(["new-conversation", "send-message"], requests.Select(r => r[0]));
            Assert.Contains(conversation, requests[1]);
            Assert.Contains(first.Id, requests[0][^1]);
            Assert.Contains(second.Id, requests[1][^1]);
            Assert.Contains($"Pour info (sans réponse) : read(id=\"{info.Id}\")", requests[0][^1]);
            Assert.True(box.HasEvent(info.Id, "livré"));
            Assert.Equal(conversation, box.TopicState("native-delivery", "agy")?["conversation"]?.ToString());
        }
        finally
        {
            if (!sidecar.HasExited) sidecar.Kill(true);
            sidecar.WaitForExit(10_000);
        }
    }
}
