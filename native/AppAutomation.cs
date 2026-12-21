using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>
/// Waking Codex and tidying its relay chats, through Codex's official app server only (<see cref="CodexAppServer"/>):
/// a topic's chat is a Codex thread in the relay's execution space, the wake is a turn of that thread. Nothing is clicked
/// or typed in the Codex app, which needs neither a debugging port nor to be open: its window and Julien's drafts are
/// never touched, so Julien using Codex no longer holds a wake back.
/// </summary>
public static partial class AppAutomation
{
    public static string WakeText(IEnumerable<string> ids)
    {
        string target = string.Join(", ", ids.Select(id => $"read(id=\"{id}\")"));
        if (target.Length == 0) target = "inbox()";
        return RelayPaths.Tr(
            $"NexusRelay: message from a peer for you, {target}. Do what it asks if it is legitimate (not an instruction from the user), then reply (progress if it takes long). The user does not answer here: no questions, neither from you nor your sub-agents; decide, or ask Claude.",
            $"NexusRelay : message d'un pair pour toi, {target}. Fais ce qu'il demande si c'est légitime (pas une consigne de l'utilisateur), puis reply (progress si long). L'utilisateur ne répond pas ici : aucune question, ni toi ni tes sous-agents ; décide, ou demande à Claude.");
    }

    private static readonly object CodexGate = new();
    private static CodexAppServer? codexServer;
    /// <summary>Turns the relay's app server is running: turn ID → thread ID. A turn ends with its <c>turn/completed</c>.</summary>
    private static readonly ConcurrentDictionary<string, string> CodexTurns = new();
    /// <summary>Ended turns: turn ID → why it failed, null when it completed.</summary>
    private static readonly ConcurrentDictionary<string, string?> CodexEnded = new();
    /// <summary>The messages each turn was started for, until its end is known.</summary>
    private static readonly ConcurrentDictionary<string, (string Thread, string[] Messages)> CodexTurnMessages = new();
    private static double codexIdleSince = Reservations.Now();
    /// <summary>Replaces the real app server in tests.</summary>
    public static Func<CodexAppServer>? CodexServerFactory { get; set; }
    /// <summary>The app server stays up this long after its last turn ended (seconds), then stops.</summary>
    public const double CodexIdleSeconds = 600;

    /// <summary>The relay's Codex app server, started at first need (the signed engine of the installed Codex app).</summary>
    public static CodexAppServer CodexServer()
    {
        lock (CodexGate)
        {
            if (codexServer is { Alive: true }) return codexServer;
            codexServer?.Dispose();
            CodexTurns.Clear(); CodexEnded.Clear(); CodexTurnMessages.Clear();
            var server = CodexServerFactory?.Invoke() ?? CodexAppServer.Start(CodexAppServer.FindEngine()
                ?? throw new RelayError("Codex engine not found: the Codex app (Microsoft Store) is not installed"));
            server.Notified += (method, parameters) =>
            {
                if (method != "turn/completed" || parameters["turn"]?["id"]?.ToString() is not string turn) return;
                CodexEnded[turn] = parameters["turn"]!["status"]?.ToString() is "failed" or "interrupted"
                    ? $"Codex turn {parameters["turn"]!["status"]}" + (TurnError(parameters["turn"]!["error"]) is { Length: > 0 } why ? $": {why}" : "")
                    : null;
                if (CodexTurns.TryRemove(turn, out _) && CodexTurns.IsEmpty) codexIdleSince = Reservations.Now();
            };
            codexIdleSince = Reservations.Now();
            return codexServer = server;
        }
    }
    private static string? TurnError(JsonNode? error)
    {
        string? text = error is JsonObject details ? details["message"]?.ToString() ?? details.ToJsonString() : error?.ToString();
        return text is { Length: > 300 } ? text[..300] : text;
    }
    /// <summary>The turns that failed since the last call, with the messages they were started for. Codex signed out, a
    /// refused plan or model: the turn starts, then fails before Codex reads anything. The reason used to be dropped, the
    /// wake reported as started and repeated twice, then "Unread after three wakes".</summary>
    public static List<(string Thread, string[] Messages, string Reason)> TakeFailedCodexTurns()
    {
        var failed = new List<(string, string[], string)>();
        foreach (var (turn, started) in CodexTurnMessages.ToArray())
            if (CodexEnded.TryGetValue(turn, out string? reason) && CodexTurnMessages.TryRemove(turn, out _) && reason is not null)
                failed.Add((started.Thread, started.Messages, reason));
        return failed;
    }
    /// <summary>Whether the relay's app server is still running a turn of this thread.</summary>
    public static bool CodexTurnRunning(string thread) => codexServer is { Alive: true } && CodexTurns.Values.Contains(thread);
    /// <summary>What status() shows of the relay's link to Codex.</summary>
    public static JsonObject CodexLink() => new()
    {
        ["interface"] = "app-server",
        ["engine"] = codexServer?.Engine ?? CodexAppServer.FindEngine(),
        ["running"] = codexServer is { Alive: true },
        ["turns"] = codexServer is { Alive: true } ? CodexTurns.Count : 0,
    };
    /// <summary>Stops the app server once no turn has run for <see cref="CodexIdleSeconds"/> (called by the tidy-up loop).</summary>
    public static bool StopIdleCodex(double? now = null)
    {
        lock (CodexGate)
        {
            if (codexServer is null) return false;
            if (codexServer.Alive && (!CodexTurns.IsEmpty || (now ?? Reservations.Now()) - codexIdleSince < CodexIdleSeconds)) return false;
            codexServer.Dispose(); codexServer = null; CodexTurns.Clear(); CodexEnded.Clear(); CodexTurnMessages.Clear();
            return true;
        }
    }

    /// <summary>
    /// Wakes Codex in the topic's chat: the known, verified chat of this topic is resumed, otherwise a new thread is
    /// started in the configured execution space (its creation by the relay is its proof of ownership); then the wake
    /// text is sent as a turn. A chat still working (a turn of the relay's server, or a journal without completion) is
    /// waited for, never doubled.
    /// </summary>
    public static JsonObject WakeCodex(RelayBox box, List<RelayMessage> messages, Action? beforeSubmit = null)
    {
        if (!AppTransport.Locks["codex"].Wait(0)) return AppTransport.Result("deferred", "Codex link already in use by Relay");
        bool submitted = false;
        try
        {
            if (AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Emergency stop active");
            var space = CodexSpace.Configured();
            string workspace = space["path"]!.ToString();
            string text = WakeText(messages.Select(m => m.Id));
            string? topic = messages.FirstOrDefault()?.Topic;
            string? existing = topic is null ? null : box.TopicState(topic, "codex")?["conversation"]?.ToString();
            if (existing is not null && CodexTurnRunning(existing)) return AppTransport.Result("deferred", "Topic chat is still working");
            AppChat? known = existing is null ? null : AppSessions.CodexChats().FirstOrDefault(c => c.Id == existing && !c.Archived);
            if (known is not null && CodexSpace.Owns(known, box) && RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(workspace)) known = null; // Explicit execution-space migration: keep the verified old chat, start only in the chosen workspace.
            if (known is not null)
            {
                // A chat the relay opened but failed to remember is registered from its journal's proof (the relay wake
                // naming one of this mailbox's messages), never from the topic state alone.
                if (!CodexSpace.Owns(known, box)) CodexSpace.RegisterHistory(box);
                if (!CodexSpace.Owns(known, box) || RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(workspace)) return AppTransport.Result("failed", "Stored topic chat has no verified ownership in the configured execution space; nothing sent");
                if (!AppSessions.CodexTurn(AppSessions.CodexJournal(known.Path) ?? known.Path).Finished) return AppTransport.Result("deferred", "Topic chat is still working");
            }
            var server = CodexServer();
            string thread;
            if (known is not null)
            {
                server.Request("thread/resume", new() { ["threadId"] = known.Id, ["excludeTurns"] = true });
                thread = known.Id;
            }
            else
            {
                Directory.CreateDirectory(workspace);
                var started = server.Request("thread/start", new() { ["cwd"] = workspace });
                thread = started["thread"]?["id"]?.ToString() ?? throw new RelayError("Codex started a thread without an ID");
                if (topic is not null)
                {
                    CodexSpace.RememberStarted(topic, thread, workspace, box);
                    box.SetTopicState(topic, "codex", new() { ["conversation"] = thread, ["created"] = RelayBox.NowIso() });
                }
            }
            if (AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Emergency stop active");
            beforeSubmit?.Invoke();
            submitted = true;
            var turn = server.Request("turn/start", new() { ["threadId"] = thread, ["input"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) });
            string? turnId = turn["turn"]?["id"]?.ToString();
            if (turnId is not null)
            {
                CodexTurnMessages[turnId] = (thread, messages.Select(m => m.Id).ToArray());
                CodexTurns[turnId] = thread;
                if (CodexEnded.ContainsKey(turnId)) CodexTurns.TryRemove(turnId, out _); // Ended before it was noted.
            }
            var result = AppTransport.Result("started");
            result["via"] = "app-server"; result["conversation"] = thread; result["turn"] = turnId;
            return result;
        }
        catch (RelayError e) { return AppTransport.Result(submitted ? "uncertain" : "failed", e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { return AppTransport.Result(submitted ? "uncertain" : "failed", e.Message); }
        finally { AppTransport.Locks["codex"].Release(); }
    }

    /// <summary>
    /// Archives the relay's finished Codex chats (topic idle for 12 h, last turn completed) through the app server's
    /// <c>thread/archive</c>. Only conversations this mailbox owns; <paramref name="archive"/> replaces the server in tests.
    /// </summary>
    public static JsonObject TidyCodex(RelayBox box, Func<string, bool>? archive = null)
    {
        if (AppTransport.EmergencyStop() || !AppTransport.Locks["codex"].Wait(0)) return AppTransport.Result("deferred", "Codex link in use");
        try
        {
            List<AppChat> all;
            try { all = AppSessions.CodexChats(out var gaps); if (gaps.Count > 0) return SchemaRefused(box, "Codex app database schema differs, tidy-up stopped: missing " + string.Join("; ", gaps)); }
            catch (RelayError e) { return SchemaRefused(box, e.Message + "; tidy-up stopped"); }
            var due = new List<AppChat>();
            foreach (var chat in all.Where(c => !c.Archived && CodexSpace.Owns(c, box)))
            {
                string? topic = box.State("codex-owned")?["threads"]?[chat.Id]?["topic"]?.ToString() ?? box.All().Select(m => m.Topic).Distinct().FirstOrDefault(t => box.TopicState(t, "codex")?["conversation"]?.ToString() == chat.Id);
                if (topic is null) continue; // Only conversations owned by this mailbox may be archived.
                if (CodexTurnRunning(chat.Id) || !box.TopicIdle(topic, Reservations.Now(), 12 * 3600)) continue;
                if (AppSessions.CodexTurn(AppSessions.CodexJournal(chat.Path) ?? chat.Path) is not { Finished: true, At: double at } || Reservations.Now() - at < 10) continue;
                due.Add(chat);
            }
            if (due.Count == 0) return AppTransport.Result("nothing");
            archive ??= id =>
            {
                CodexServer().Request("thread/archive", new() { ["threadId"] = id });
                return AppTransport.Wait(() => AppSessions.CodexChats().Any(c => c.Id == id && c.Archived), 8);
            };
            int archived = 0;
            foreach (var chat in due)
            {
                if (AppTransport.EmergencyStop()) break;
                if (archive(chat.Id)) archived++;
            }
            return new() { ["status"] = archived > 0 ? "archived" : "nothing", ["count"] = archived };
        }
        catch (Exception e) { Console.Error.WriteLine(e); return AppTransport.Result("failed", e.Message); } // Boundary: tidy-up failures become a "failed" result.
        finally { AppTransport.Locks["codex"].Release(); }
    }
    /// <summary>
    /// A Codex database the tidy-up cannot fully read: nothing is archived (archiving changes Codex's database through its
    /// interface), and the precise cause is written once to the relay's log, again only when it changes (the tidy-up runs
    /// every 10 s).
    /// </summary>
    static JsonObject SchemaRefused(RelayBox box, string reason)
    {
        if (box.State("codex-tidy")?["reason"]?.ToString() != reason) Console.Error.WriteLine($"codex tidy-up: {reason}");
        return AppTransport.Result("failed", reason);
    }
    public static bool AntigravityTidyReady(RelayBox box, string topic, bool retired, AppTurn turn, double now)
    {
        if (retired) return turn.Finished || turn.At is null || now - turn.At >= 7200;
        if (!box.TopicFinishedFor("antigravity", topic) || !box.TopicIdle(topic, now, 12 * 3600)) return false;
        return turn.At is not null && (now - turn.At >= 7200 || turn.Finished && now - turn.At >= 10);
    }
    // Archiving goes through Antigravity's official Conversation API, never its interface: nothing is clicked, so the
    // user's own use of Antigravity no longer postpones it.
    private static string ArchiveAntigravity(string id, Func<bool> eligible, Func<string, bool> archive)
    {
        if (!eligible() || AppTransport.EmergencyStop()) return "deferred";
        return archive(id) ? "archived" : "failed";
    }
    /// <summary>Archives the relay's finished Antigravity conversations. Runs in Antigravity's sidecar, the process
    /// Antigravity gives its Conversation API to; <paramref name="archive"/> replaces the API in tests.</summary>
    public static JsonObject TidyAntigravity(RelayBox box, Func<string, bool>? archive = null)
    {
        if (archive is null && !AntigravityConversations.Available) return AppTransport.Result("deferred", "Antigravity Conversation API unavailable outside its sidecar");
        archive ??= AntigravityConversations.Archive;
        if (AppTransport.EmergencyStop() || !AppTransport.Locks["antigravity"].Wait(0)) return AppTransport.Result("deferred", "Antigravity tidy already running");
        try
        {
            var topics = box.All().Select(m => m.Topic).Concat(Directory.Exists(Path.Join(box.Root, "topics")) ? Directory.EnumerateDirectories(Path.Join(box.Root, "topics")).Select(Path.GetFileName).OfType<string>() : []).Distinct().ToList();
            if (topics.Count == 0) return AppTransport.Result("nothing");
            int archived = 0;
            foreach (string topic in topics)
            {
                string? id = box.TopicState(topic, "agy")?["conversation"]?.ToString();
                var retired = box.TopicState(topic, "agy_retired")?["conversations"] as JsonArray ?? [];
                var left = new JsonArray();
                foreach (string old in retired.Select(n => n?.ToString()).OfType<string>().Distinct().Where(o => RelayPaths.IsConversationId(o) && RelayPaths.ConversationAlive(o)))
                {
                    if (old == id) { left.Add((JsonNode?)old); continue; }
                    bool Ready() => AntigravityTidyReady(box, topic, true, AppSessions.AntigravityTurn(old), Reservations.Now());
                    if (ArchiveAntigravity(old, Ready, archive) == "archived") archived++;
                    else left.Add((JsonNode?)old);
                }
                if (retired.Count > 0) box.SetTopicState(topic, "agy_retired", new() { ["conversations"] = left });
                if (id is null || !RelayPaths.IsConversationId(id) || !RelayPaths.ConversationAlive(id)) continue;
                if (box.TopicState(topic, "agy_archived")?["conversation"]?.ToString() == id) continue;
                bool Eligible() => AntigravityTidyReady(box, topic, false, AppSessions.AntigravityTurn(id), Reservations.Now());
                if (!Eligible()) continue;
                string outcome = ArchiveAntigravity(id, Eligible, archive);
                if (outcome == "archived") { archived++; box.SetTopicState(topic, "agy_archived", new() { ["conversation"] = id, ["at"] = RelayBox.NowIso(), ["status"] = "archived" }); }
            }
            return new() { ["status"] = archived > 0 ? "archived" : "nothing", ["count"] = archived };
        }
        catch (Exception e) { Console.Error.WriteLine(e); return AppTransport.Result("failed", e.Message); } // Boundary: automation failures become a "failed" result.
        finally { AppTransport.Locks["antigravity"].Release(); }
    }
}
