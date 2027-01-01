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
    public static string WakeText(IEnumerable<RelayMessage> messages)
    {
        var all = messages.ToList();
        string text = WakeText(all.Select(m => m.Id)), answers = string.Join(", ", all.Where(m => m.IsAnswer).Select(m => m.Id));
        // The relay refuses a reply to an answer.
        return answers.Length == 0 ? text : text + RelayPaths.Tr($" Answer to a request of yours, not to be replied to: {answers}.", $" Réponse à une demande de ta part, à laquelle on ne répond pas : {answers}.");
    }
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
    /// <summary>When each thread last said anything, in awake time: a turn that works keeps talking, a sleeping PC does not count.</summary>
    private static readonly ConcurrentDictionary<string, double> CodexHeard = new();
    /// <summary>Commands and tools a turn is waiting for: they may say nothing until they end.</summary>
    private static readonly ConcurrentDictionary<string, string> CodexItems = new();
    public const double SilentToolSeconds = 2 * 3600;
    /// <summary>A turn silent for this long is over for the relay (as RelayRuntime.WatchCodex judges it from the journal).</summary>
    public const double SilentTurnSeconds = 1200;
    /// <summary>Interrupts the turns that stopped talking: one that never ends kept the engine running and its topic
    /// blocked until the relay restarted. Its requests are closed with that reason.</summary>
    public static int InterruptSilentTurns(double? now = null)
    {
        if (codexServer is not { Alive: true } server) return 0;
        int stopped = 0;
        foreach (var (turn, thread) in CodexTurns.ToArray())
        {
            double silent = (now ?? RelayClock.Awake()) - CodexHeard.GetValueOrDefault(thread, double.MaxValue);
            if (silent < (CodexItems.Values.Contains(thread) ? SilentToolSeconds : SilentTurnSeconds)) continue;
            try { server.Request("turn/interrupt", new() { ["threadId"] = thread, ["turnId"] = turn }, TimeSpan.FromSeconds(10)); }
            catch (RelayError e) { Console.Error.WriteLine($"codex silent turn: {e.Message}"); }
            CodexRunning.TryRemove(turn, out _);
            CodexEnded[turn] = $"Codex turn silent for {silent / 60:0} minutes: interrupted";
            foreach (var (item, owner) in CodexItems.ToArray()) if (owner == thread) CodexItems.TryRemove(item, out _);
            if (CodexTurns.TryRemove(turn, out _) && CodexTurns.IsEmpty) codexIdleSince = Reservations.Now();
            CodexLastEnd[thread] = Reservations.Now();
            stopped++;
        }
        // A sub-agent whose end was never heard must not hold its parent's thread for good.
        foreach (var (turn, thread) in CodexRunning.ToArray())
            if (!CodexTurns.ContainsKey(turn) && (now ?? RelayClock.Awake()) - CodexHeard.GetValueOrDefault(thread, double.MaxValue) >= (CodexItems.Values.Contains(thread) ? SilentToolSeconds : SilentTurnSeconds)) CodexRunning.TryRemove(turn, out _);
        return stopped;
    }
    /// <summary>Every turn the server said it started and has not ended, sub-agents' included: turn ID → thread ID.</summary>
    private static readonly ConcurrentDictionary<string, string> CodexRunning = new();
    /// <summary>The threads the relay opened and still holds: Codex lets nobody else write there.</summary>
    private static readonly ConcurrentDictionary<string, bool> CodexHeld = new();
    /// <summary>
    /// Lets go of the threads whose turn is over (<c>thread/unsubscribe</c>), so that the user can write there: held until
    /// the server stopped, they showed "Conversation open in another application" for ten minutes. An answer is a tool call
    /// inside its turn, hence sent before; a sub-agent runs in a thread of its own and is waited for. The next wake resumes
    /// the thread. Called by the worker that wakes Codex, never by the reader of notifications, which would wait for itself.
    /// </summary>
    public static int ReleaseCodexThreads()
    {
        if (codexServer is not { Alive: true } server || CodexHeld.IsEmpty || CodexRunning.Values.Any(t => !CodexHeld.ContainsKey(t)) || !AppTransport.Locks["codex"].Wait(0)) return 0;
        int released = 0;
        try
        {
            foreach (string thread in CodexHeld.Keys.Where(t => !CodexTurns.Values.Contains(t) && !CodexRunning.Values.Contains(t)))
            {
                CodexHeld.TryRemove(thread, out _); // Asked once: failing that, the idle server's stop frees it.
                try { server.Unsubscribe(thread, TimeSpan.FromSeconds(10)); released++; }
                catch (RelayError e) { Console.Error.WriteLine($"codex thread not released: {e.Message}"); }
            }
        }
        finally { AppTransport.Locks["codex"].Release(); }
        return released;
    }
    private static void ForgetCodex() { CodexTurns.Clear(); CodexEnded.Clear(); CodexTurnMessages.Clear(); CodexHeard.Clear(); CodexItems.Clear(); CodexRunning.Clear(); CodexHeld.Clear(); CodexLastEnd.Clear(); }
    /// <summary>When the last turn of each thread ended (wall clock, as a wake's "tried").</summary>
    private static readonly ConcurrentDictionary<string, double> CodexLastEnd = new();
    /// <summary>Whether a turn of this thread ended since then: a wake that waited for it has nothing left to wait for.</summary>
    public static bool CodexTurnEndedSince(string thread, double at) => CodexLastEnd.TryGetValue(thread, out double ended) && ended >= at;
    private static JsonObject StillWorking(string thread)
    {
        var wait = AppTransport.Result("deferred", "Topic chat is still working");
        wait["busy_thread"] = thread;
        return wait;
    }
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
            ForgetCodex();
            var server = CodexServerFactory?.Invoke() ?? CodexAppServer.Start(CodexAppServer.FindEngine()
                ?? throw new RelayError("Codex engine not found: the Codex app (Microsoft Store) is not installed"));
            server.Notified += (method, parameters) =>
            {
                // Any word is a sign of life for every running turn: a sub-agent speaks in its own thread, not its parent's.
                foreach (string running in CodexTurns.Values) CodexHeard[running] = RelayClock.Awake();
                if (parameters["threadId"]?.ToString() is { } speaking)
                {
                    CodexHeard[speaking] = RelayClock.Awake();
                    if (method == "turn/started" && parameters["turn"]?["id"]?.ToString() is { } begun) CodexRunning[begun] = speaking;
                }
                if (parameters["item"]?["id"]?.ToString() is { } item)
                {
                    if (method == "item/started" && parameters["item"]?["type"]?.ToString() is "commandExecution" or "mcpToolCall" or "collabAgentToolCall") CodexItems[item] = parameters["threadId"]?.ToString() ?? "";
                    else if (method == "item/completed") CodexItems.TryRemove(item, out _);
                }
                if (method != "turn/completed" || parameters["turn"]?["id"]?.ToString() is not string turn) return;
                CodexRunning.TryRemove(turn, out _);
                CodexEnded[turn] = parameters["turn"]!["status"]?.ToString() is "failed" or "interrupted"
                    ? $"Codex turn {parameters["turn"]!["status"]}" + (TurnError(parameters["turn"]!["error"]) is { Length: > 0 } why ? $": {why}" : "")
                    : null;
                if (CodexTurns.TryRemove(turn, out _) && CodexTurns.IsEmpty) codexIdleSince = Reservations.Now();
                if (parameters["threadId"]?.ToString() is { } over) CodexLastEnd[over] = Reservations.Now();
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
        if (!AppTransport.Locks["codex"].Wait(0)) return false; // A wake is using the server, its turn not noted yet.
        try
        {
            lock (CodexGate)
            {
                if (codexServer is null) return false;
                if (codexServer.Alive && (!CodexTurns.IsEmpty || !CodexRunning.IsEmpty || (now ?? Reservations.Now()) - codexIdleSince < CodexIdleSeconds)) return false;
                codexServer.Dispose(); codexServer = null; ForgetCodex();
                return true;
            }
        }
        finally { AppTransport.Locks["codex"].Release(); }
    }

    /// <summary>
    /// Wakes Codex in the topic's chat: the known, verified chat of this topic is resumed, otherwise a new thread is
    /// started in the request's project folder, else in the configured execution space (its creation by the relay is its proof of ownership); then the wake
    /// text is sent as a turn. A chat still working (a turn of the relay's server, or a journal without completion) is
    /// waited for, never doubled.
    /// </summary>
    public static JsonObject WakeCodex(RelayBox box, List<RelayMessage> messages, Action? beforeSubmit = null, Action<string?>? beforeQueue = null)
    {
        if (!AppTransport.Locks["codex"].Wait(0)) return AppTransport.Result("deferred", "Codex link already in use by Relay");
        bool submitted = false;
        // A queue that refused leaves the claim at "submitting": without this mark, a wait that follows would be uncertain.
        JsonObject Unsent(JsonObject result) { if (!submitted) result["not_sent"] = true; return result; }
        try
        {
            if (AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Emergency stop active");
            string? folder = messages.Count == 0 ? null : ProjectFolder.Place(box, messages[0]);
            // Before any thread is opened there: Codex itself could write its trust in the folder.
            string? workspace = null;
            if (folder is not null)
            {
                workspace = ProjectFolder.Workspace(box, messages[0], folder, out string? refusal);
                if (workspace is not null) refusal = ProjectFolder.CodexRefusal(CodexServer(), workspace, messages[0].ContextFolder ?? folder, folder);
                if (refusal is not null) { ProjectFolder.Leave(box, messages, refusal); folder = workspace = null; }
            }
            string? asker = messages.FirstOrDefault()?.OwedTo;
            void Queuing(string id)
            {
                if (beforeQueue is not null) beforeQueue(id); else beforeSubmit?.Invoke();
                submitted = true;
            }
            if (asker is not null && !CodexSpace.Started(box, asker)) return QueueCodex(box, asker, messages, () => Queuing(asker));
            if (messages.FirstOrDefault()?.Continuation is string previous && !box.HasEvent(messages[0].Id, "queue-fallback"))
            {
                if (workspace is not null && Continuity.Codex(messages[0], workspace) is not null)
                {
                    var queued = QueueCodex(box, previous, messages, () => Queuing(previous));
                    if (queued["not_sent"] is null) return queued;
                    submitted = false;
                }
                foreach (var m in messages) box.Event(m.Id, "queue-fallback", new());
            }
            if (folder is not null && messages[0].ContextFolder is not null)
            {
                string? target = ProjectFolder.Workspace(box, messages[0], folder, out _, preferTarget: true);
                if (target is not null && !ProjectFolder.SameFolder(target, workspace)
                    && ProjectFolder.CodexRefusal(CodexServer(), target, folder) is null) workspace = target;
            }
            string text = WakeText(messages);
            string? topic = messages.FirstOrDefault()?.Topic, thread;
            JsonObject? wait;
            try { (thread, wait) = asker is not null ? OpenCodexAsker(box, asker) : OpenCodexThread(box, topic, folder, workspace); }
            catch (RelayError e) when (folder is not null && e.Refused is string reason)
            {
                ProjectFolder.Leave(box, messages, ProjectFolder.CodexDenied(folder, reason)); // Nothing was sent there: the general room takes the message.
                (thread, wait) = OpenCodexThread(box, topic, null);
            }
            if (thread is null && wait?["active_writer"]?.ToString() is string held)
            {
                // Only reached after OpenCodexThread/OpenCodexAsker verified ownership. The app already
                // owns the writer. Queue there without stealing the thread or starting another one.
                var queued = QueueCodex(box, held, messages, () => Queuing(held), room: true);
                if (queued["not_sent"] is null) return queued;
                submitted = false;
            }
            if (thread is null) return Unsent(wait!);
            var server = CodexServer();
            if (AppTransport.EmergencyStop()) return Unsent(AppTransport.Result("deferred", "Emergency stop active"));
            if (asker is not null && messages.Any(m => AnswerReturn.Taken(box, m))) return Unsent(AppTransport.Result("skipped", "Answer taken meanwhile"));
            beforeSubmit?.Invoke();
            submitted = true;
            var turn = server.Request("turn/start", new() { ["threadId"] = thread, ["input"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) });
            string? turnId = turn["turn"]?["id"]?.ToString();
            if (turnId is not null)
            {
                CodexHeard[thread] = RelayClock.Awake();
                CodexTurnMessages[turnId] = (thread, messages.Select(m => m.Id).ToArray());
                CodexTurns[turnId] = thread;
                if (CodexEnded.ContainsKey(turnId)) CodexTurns.TryRemove(turnId, out _); // Ended before it was noted.
            }
            var result = AppTransport.Result("started");
            result["via"] = "app-server"; result["conversation"] = thread; result["turn"] = turnId;
            return result;
        }
        catch (RelayError e) { return Unsent(AppTransport.Result(submitted ? "uncertain" : "failed", e.Message)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { return Unsent(AppTransport.Result(submitted ? "uncertain" : "failed", e.Message)); }
        finally { AppTransport.Locks["codex"].Release(); }
    }

    /// <summary>The topic's thread in that folder (the general room without one), resumed or started; else why the wake must wait or fails.</summary>
    private static (string? Thread, JsonObject? Wait) OpenCodexThread(RelayBox box, string? topic, string? folder, string? project = null)
    {
        string workspace = project ?? folder ?? CodexSpace.Configured()["path"]!.ToString(), slot = "codex" + ProjectFolder.Suffix(folder);
        string? existing = topic is null ? null : box.TopicState(topic, slot)?["conversation"]?.ToString();
        if (existing is not null && CodexTurnRunning(existing)) return (null, StillWorking(existing));
        AppChat? known = existing is null ? null : AppSessions.CodexChats().FirstOrDefault(c => c.Id == existing && !c.Archived);
        if (known is not null && CodexSpace.Owns(known, box) && RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(workspace)) known = null; // Explicit execution-space migration: keep the verified old chat, start only in the chosen workspace.
        if (known is not null)
        {
            // A chat the relay opened but failed to remember is registered from its journal's proof (the relay wake
            // naming one of this mailbox's messages), never from the topic state alone.
            if (!CodexSpace.Owns(known, box)) CodexSpace.RegisterHistory(box);
            if (!CodexSpace.Owns(known, box) || RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(workspace)) return (null, AppTransport.Result("failed", "Stored topic chat has no verified ownership in the configured execution space; nothing sent"));
            if (!AppSessions.CodexTurn(AppSessions.CodexJournal(known.Path) ?? known.Path).Finished) return (null, StillWorking(known.Id));
        }
        if (known is not null) return ResumeCodexThread(known.Id);
        var server = CodexServer();
        if (folder is null) Directory.CreateDirectory(workspace);
        var started = server.Request("thread/start", new() { ["cwd"] = workspace });
        string thread = started["thread"]?["id"]?.ToString() ?? throw new RelayError("Codex started a thread without an ID");
        CodexHeld[thread] = true;
        if (topic is not null)
        {
            CodexSpace.RememberStarted(topic, thread, workspace, box);
            box.SetTopicState(topic, slot, new() { ["conversation"] = thread, ["folder"] = folder, ["created"] = RelayBox.NowIso() });
            string title = folder is null ? $"{topic} · NexusRelay" : $"{topic} · {Path.GetFileName(folder)}";
            try { server.Request("thread/name/set", new() { ["threadId"] = thread, ["name"] = title }); }
            catch (RelayError e) { Console.Error.WriteLine($"Codex thread title: {e.Message}"); }
        }
        return (thread, null);
    }

    private static (string? Thread, JsonObject? Wait) ResumeCodexThread(string id)
    {
        var server = CodexServer();
        CodexHeld[id] = true;
        string? wait = null;
        bool Resumed()
        {
            try { server.Request("thread/resume", new() { ["threadId"] = id, ["excludeTurns"] = true }); wait = null; return true; }
            catch (RelayError e) when (e.Refused?.Contains("is closing", StringComparison.Ordinal) == true) { wait = "Codex is still closing the topic chat"; return false; }
            catch (RelayError e) when (e.Refused?.Contains("already has an active writer", StringComparison.Ordinal) == true) { wait = e.Message; return true; } // Held by another program (the user writes there): free again later.
        }
        // Just let go of, a thread refuses to be resumed until it is closed (about 25 ms on 0.180.0-alpha.5.1).
        AppTransport.Wait(Resumed, 1);
        if (wait is null) return (id, null);
        var deferred = AppTransport.Result("deferred", wait);
        if (wait.Contains("already has an active writer", StringComparison.Ordinal))
        {
            CodexHeld.TryRemove(id, out _);
            deferred["active_writer"] = id;
        }
        return (null, deferred);
    }
    /// <summary>The relay's own thread that asked, whatever its topic or folder: resumed, never replaced by another.</summary>
    private static (string? Thread, JsonObject? Wait) OpenCodexAsker(RelayBox box, string asker)
    {
        var chats = AppSessions.CodexChats(); var chat = chats.FirstOrDefault(c => c.Id == asker);
        if (chats.Count == 0) return (null, Undelivered("Codex's list of chats is not there"));
        if (chat is null) return (null, Undelivered("the Codex chat that asked is no longer there", gone: true));
        if (chat.Archived) return (null, Undelivered("the Codex chat that asked is archived"));
        return CodexSpace.Owns(chat, box) ? ResumeCodexThread(asker) : (null, Undelivered("the Codex chat that asked has moved to another folder"));
    }

    // --- The user's own conversation: Codex's durable queue, and nothing else. The relay never resumes it nor starts a turn there.

    /// <summary>An answer that stays unread: said once, tried again later (<paramref name="retry"/> seconds, else the usual backoff).</summary>
    private static JsonObject Undelivered(string reason, bool gone = false, double? retry = null)
    {
        var result = AppTransport.Result("deferred", reason.Length > 200 ? reason[..200] + "…" : reason);
        result["not_sent"] = true;
        if (gone) result["gone"] = true;
        if (retry is not null) result["retry_s"] = retry;
        return result;
    }
    private static JsonArray Input(string text) => new(new JsonObject { ["type"] = "text", ["text"] = text }); // Not [...]: it calls Add<JsonObject>, which Native AOT refuses.
    private static bool Missing(RelayError e) => e.Refused?.Contains("no rollout found", StringComparison.Ordinal) == true;
    /// <summary>
    /// Queues the answers in the conversation that asked (<c>thread/queue/add</c>, what <c>codex queue</c> does): whichever
    /// program holds it starts the turn, at once when idle, after the user's next turn when they stopped the last one, when
    /// it is opened when it is closed. An entry still waiting there is completed rather than followed by another.
    /// </summary>
    private static JsonObject QueueCodex(RelayBox box, string asker, List<RelayMessage> messages, Action beforeSubmit, bool room = false)
    {
        AppChat? chat = null;
        try { chat = AppSessions.CodexChats().FirstOrDefault(c => c.Id == asker); } catch (RelayError) { /* The engine decides. */ }
        if (chat is { Archived: true }) return Undelivered("the Codex conversation that asked is archived");
        var server = CodexServer();
        bool follow = messages[0].Continuation is not null;
        var waiting = box.Unread("codex").Where(m => !room && !follow && m.OwedTo == asker && box.RingState(m.Id)?["status"]?.ToString() == "handed" && box.RingState(m.Id)?["entry"] is not null).ToList();
        string? entry = waiting.Count == 0 ? null : box.RingState(waiting[^1].Id)!["entry"]!.ToString();
        waiting.RemoveAll(m => box.RingState(m.Id)!["entry"]!.ToString() != entry);
        if (AppTransport.EmergencyStop()) return AppTransport.Result("deferred", "Emergency stop active");
        if (messages.Any(m => AnswerReturn.Taken(box, m))) return AppTransport.Result("skipped", "Answer taken meanwhile");
        beforeSubmit();
        try
        {
            if (entry is not null)
                try { server.Request("thread/queue/update", new() { ["threadId"] = asker, ["queuedSubmissionId"] = entry, ["input"] = Input(AnswerReturn.Text(waiting.Concat(messages))) }, TimeSpan.FromSeconds(30)); }
                catch (RelayError e) when (e.Refused is not null) { entry = null; } // Started, or removed by the user: this answer gets its own.
            entry ??= server.Request("thread/queue/add", new() { ["threadId"] = asker, ["input"] = Input(room ? WakeText(messages) : follow ? Continuity.Prompt(messages) : AnswerReturn.Text(messages)), ["clientUserMessageId"] = "nexus-relay-" + messages[0].Id }, TimeSpan.FromSeconds(30))["queuedSubmission"]?["id"]?.ToString();
        }
        catch (RelayError e) when (e.Refused is string refused)
        {
            bool unknown = refused.Contains("unknown ", StringComparison.Ordinal) || refused.Contains("experimentalApi", StringComparison.Ordinal);
            if (unknown) box.SetState(AnswerReturn.CodexUnavailable, new() { ["reason"] = "this Codex has no message queue", ["at"] = RelayBox.NowIso() });
            return Undelivered(unknown ? "this Codex has no message queue" : "Codex refused it: " + refused.ReplaceLineEndings(" "), Missing(e), retry: 3600); // Each try starts the engine.
        }
        if (box.State(AnswerReturn.CodexUnavailable)?["reason"] is not null) box.SetState(AnswerReturn.CodexUnavailable, new() { ["at"] = RelayBox.NowIso() });
        var result = AppTransport.Result("handed");
        result["via"] = "codex-queue"; result["conversation"] = asker; result["entry"] = entry;
        return result;
    }
    /// <summary>The queue entry that names this answer in that conversation: its id, null when Codex says there is none.
    /// Throws when Codex did not answer, which proves nothing.</summary>
    public static string? FindQueued(string asker, string answer)
        => WithCodex(server =>
        {
            string? cursor = null;
            do
            {
                var page = server.Request("thread/queue/list", new() { ["threadId"] = asker, ["limit"] = 100, ["cursor"] = cursor }, TimeSpan.FromSeconds(30));
                foreach (var item in (page["data"] as JsonArray ?? []).OfType<JsonObject>())
                    if ((item["input"] as JsonArray ?? []).Any(i => i?["text"]?.ToString().Contains($"read(id=\"{answer}\")", StringComparison.Ordinal) == true)) return item["id"]?.ToString();
                cursor = page["nextCursor"]?.ToString();
            } while (cursor is not null);
            return null;
        });
    /// <summary>Withdraws an entry whose answers were all read another way. Already started or removed: nothing to do.</summary>
    public static void Unqueue(string asker, string entry)
        => WithCodex<object?>(server =>
        {
            try { server.Request("thread/queue/delete", new() { ["threadId"] = asker, ["queuedSubmissionId"] = entry }, TimeSpan.FromSeconds(30)); }
            catch (RelayError e) when (e.Refused is not null) { /* Nothing left to withdraw. */ }
            return null;
        });
    private static T WithCodex<T>(Func<CodexAppServer, T> ask)
    {
        if (!AppTransport.Locks["codex"].Wait(0)) throw new RelayError("Codex link already in use by Relay");
        try { return ask(CodexServer()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { throw new RelayError(e.Message); }
        finally { AppTransport.Locks["codex"].Release(); }
    }

    /// <summary>How long a topic's chat is kept for something still to come: a request its peer read and never answered
    /// must not keep it for good.</summary>
    public const double ExpectingSeconds = 72 * 3600.0;
    /// <summary>The states that hold the topic's Codex chats: the general room's, then one per project folder.</summary>
    public static List<string> CodexSlots(RelayBox box, string topic) => [.. box.TopicStates(topic, "codex-*").Prepend("codex")];
    /// <summary>Whether the topic's chat in that slot still has a message to receive, or a request of its own without an answer: archived,
    /// the answer opened an empty chat that knew nothing of the question.</summary>
    private static bool CodexExpects(RelayBox box, string topic, string slot, double now)
        => box.TopicState(topic, slot)?["conversation"]?.ToString() is string chat && AnswerReturn.Expects(box, "codex", chat, now)
            || box.TopicMessages(topic).Any(m => !m.Info && m.OwedTo is null && slot == "codex" + ProjectFolder.Suffix(m.To == "codex" ? ProjectFolder.Meant(box, m) : null) && now - (AppSessions.Epoch(m.Created) ?? 0) < ExpectingSeconds && (m.To == "codex"
                ? !box.IsRead(m) && RelayRuntime.CanWake(m) && box.RingState(m.Id)?["incident"] is null
                : m.Sender == "codex" && m.AskedBy is null && AnswerReturn.Open(box, m)));

    /// <summary>Seconds a relay chat is kept after its last turn, whatever else its topic does. It only brought answers, now read: 10 s.
    /// It was asked something: an hour, so that a follow-up finds it with its memory. It sent a message, a note included, that may
    /// still be answered: 12 h, since that answer comes back to this very chat and an archived one could not take it.</summary>
    public static double KeptSeconds(RelayBox box, string agent, string topic, string chat, Func<bool> relayWroteLast, double now)
    {
        if (box.TopicClosed(topic)) return 10;
        if (box.SentBy(agent, now - RelayExpiry.MaxAgeSeconds).Any(m => m.ReplyTo is null && (m.AskedBy ?? (m.Topic == topic ? chat : null)) == chat && !box.Replies(m.Id).Any(r => r.Sender == m.To)))
            return RelayExpiry.MaxAgeSeconds;
        var brought = box.TopicMessages(topic).Where(m => m.To == agent && box.Events(m.Id).Any(e => e["conversation"]?.ToString() == chat)).ToList();
        return brought.Count > 0 && brought.All(m => m.IsAnswer && box.IsRead(m)) && relayWroteLast() ? 10 : 3600;
    }

    /// <summary>A chat Codex refused to archive is left alone that long; longer when trying would start the engine for it.</summary>
    private const double ArchiveRetrySeconds = 300, ArchiveStartSeconds = 3600;

    /// <summary>
    /// Archives the relay's finished Codex chats (<see cref="KeptSeconds"/> after their last completed turn) through the app server's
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
                string? topic = box.State("codex-owned")?["threads"]?[chat.Id]?["topic"]?.ToString() ?? box.All().Select(m => m.Topic).Distinct().FirstOrDefault(t => CodexSlots(box, t).Any(s => box.TopicState(t, s)?["conversation"]?.ToString() == chat.Id));
                if (topic is null) continue; // Only conversations owned by this mailbox may be archived.
                if (CodexTurnRunning(chat.Id)) continue;
                string journal = AppSessions.CodexJournal(chat.Path) ?? chat.Path;
                double now = Reservations.Now();
                if (AppSessions.CodexTurn(journal) is not { Finished: true, At: double at } || now - at < 10) continue; // The cheap test first.
                if (now - at < KeptSeconds(box, "codex", topic, chat.Id, () => AppSessions.RelayWroteLast(journal, "\"role\":\"user\""), now)) continue;
                if (CodexSlots(box, topic).Any(s => box.TopicState(topic, s)?["conversation"]?.ToString() == chat.Id && CodexExpects(box, topic, s, Reservations.Now()))) continue;
                // Replaced in its slot by another chat, it is still the one an answer goes back to: archived, it could not take it.
                if (AnswerReturn.Expects(box, "codex", chat.Id, now)) continue;
                due.Add(chat);
            }
            if (due.Count == 0) return AppTransport.Result("nothing");
            double Retry() => archive is not null || codexServer is { Alive: true } ? ArchiveRetrySeconds : ArchiveStartSeconds;
            Func<string, bool> put = archive ?? (id =>
            {
                CodexServer().Request("thread/archive", new() { ["threadId"] = id });
                return AppTransport.Wait(() => AppSessions.CodexChats().Any(c => c.Id == id && c.Archived), 8);
            });
            int archived = 0;
            var before = box.State("codex-archive-refused");
            var refused = new JsonObject(); // The chats Codex still refuses; those gone or no longer due drop out.
            foreach (var chat in due)
            {
                if (AppTransport.EmergencyStop()) break;
                var last = before?[chat.Id];
                if (last?["at"] is JsonValue at && at.TryGetValue(out double tried) && Reservations.Now() - tried < Retry()) { refused[chat.Id] = last.DeepClone(); continue; }
                try { if (put(chat.Id)) archived++; }
                catch (RelayError e) when (e.Refused is not null)
                {
                    // The Codex app keeps a chat open once it was shown there. It waits for its own turn: the first refusal ended the
                    // tidy-up, every 10 s, and no other chat was archived (28/12/2026).
                    if (last is null) Console.Error.WriteLine($"codex tidy-up: {e.Message}; tried again later, the other chats go on");
                    refused[chat.Id] = new JsonObject { ["at"] = Reservations.Now(), ["reason"] = e.Refused };
                }
            }
            if (refused.Count > 0 || before is { Count: > 0 }) box.SetState("codex-archive-refused", refused);
            return new() { ["status"] = archived > 0 ? "archived" : refused.Count > 0 ? "deferred" : "nothing", ["count"] = archived, ["refused"] = refused.Count };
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
    public static bool AntigravityTidyReady(RelayBox box, string topic, bool retired, AppTurn turn, double now, string chat)
    {
        if (retired) return turn.Finished || turn.At is null || now - turn.At >= 7200;
        if (turn.At is not double at || now - at < (turn.Finished ? 10 : 7200) || !box.TopicFinishedFor("antigravity", topic)) return false; // The cheap tests first.
        return now - at >= KeptSeconds(box, "antigravity", topic, chat, () => AppSessions.RelayWroteLast(RelayPaths.TranscriptPath(chat), "\"type\":\"USER_INPUT\""), now);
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
                // One conversation in the general room ("agy"), one per project folder ("agy-…").
                var current = box.TopicStates(topic, "agy-*").Prepend("agy")
                    .Select(n => (Suffix: n[3..], Id: box.TopicState(topic, n)?["conversation"]?.ToString())).ToList();
                var retired = box.TopicState(topic, "agy_retired")?["conversations"] as JsonArray ?? [];
                var left = new JsonArray();
                foreach (string old in retired.Select(n => n?.ToString()).OfType<string>().Distinct().Where(o => RelayPaths.IsConversationId(o) && RelayPaths.ConversationAlive(o)))
                {
                    if (current.Any(c => c.Id == old) || box.Unread("antigravity").Any(m => NativeSidecar.RefusedBy(box, m) == old) || AnswerReturn.Expects(box, "antigravity", old, Reservations.Now())) { left.Add((JsonNode?)old); continue; }
                    bool Ready() => AntigravityTidyReady(box, topic, true, AppSessions.AntigravityTurn(old), Reservations.Now(), old);
                    if (ArchiveAntigravity(old, Ready, archive) == "archived") archived++;
                    else left.Add((JsonNode?)old);
                }
                if (retired.Count > 0) box.SetTopicState(topic, "agy_retired", new() { ["conversations"] = left });
                foreach (var (suffix, id) in current)
                {
                    if (id is null || !RelayPaths.IsConversationId(id) || !RelayPaths.ConversationAlive(id)) continue;
                    if (box.TopicState(topic, "agy_archived" + suffix)?["conversation"]?.ToString() == id) continue;
                    bool Eligible() => AntigravityTidyReady(box, topic, false, AppSessions.AntigravityTurn(id), Reservations.Now(), id);
                    if (!Eligible() || AnswerReturn.Expects(box, "antigravity", id, Reservations.Now())) continue;
                    string outcome = ArchiveAntigravity(id, Eligible, archive);
                    if (outcome == "archived") { archived++; box.SetTopicState(topic, "agy_archived" + suffix, new() { ["conversation"] = id, ["at"] = RelayBox.NowIso(), ["status"] = "archived" }); }
                }
            }
            return new() { ["status"] = archived > 0 ? "archived" : "nothing", ["count"] = archived };
        }
        catch (Exception e) { Console.Error.WriteLine(e); return AppTransport.Result("failed", e.Message); } // Boundary: automation failures become a "failed" result.
        finally { AppTransport.Locks["antigravity"].Release(); }
    }
}
