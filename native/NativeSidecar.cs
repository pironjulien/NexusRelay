using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

public sealed class AgentApiFailure(string message, bool uncertain = false) : Exception(message)
{
    public bool Uncertain { get; } = uncertain;
}

public sealed class NativeAgentApi
{
    private readonly List<string> command;
    public NativeAgentApi(List<string>? command = null) { this.command = command ?? Resolve(); }
    public static List<string> Resolve()
    {
        if (Environment.GetEnvironmentVariable("NEXUS_RELAY_AGENTAPI") is string configured)
        {
            var parts = JsonNode.Parse(configured) as JsonArray ?? throw new AgentApiFailure("NEXUS_RELAY_AGENTAPI must be a JSON array");
            if (parts.Count == 0 || parts.Any(p => p is not JsonValue v || !v.TryGetValue<string>(out _))) throw new AgentApiFailure("Invalid agentapi command");
            return parts.Select(p => p!.GetValue<string>()).ToList();
        }
        string? candidate = Environment.GetEnvironmentVariable("ANTIGRAVITY_AGENTAPI_EXE");
        if (candidate is null)
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
            {
                candidate = Lists.AgentApiNames.Select(name => System.IO.Path.Join(dir, name)).FirstOrDefault(File.Exists);
                if (candidate is not null) break;
            }
        if (candidate is null) throw new AgentApiFailure("agentapi not found: run as Antigravity's registered sidecar");
        if (System.IO.Path.GetExtension(candidate).Equals(".bat", StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetExtension(candidate).Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string line in File.ReadLines(candidate))
            {
                var match = Regex.Match(line, "^\\s*\"([^\"]+\\.exe)\"\\s+([A-Za-z0-9_-]+)\\s+%\\*\\s*$", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                if (match.Success) return [match.Groups[1].Value, match.Groups[2].Value];
            }
            throw new AgentApiFailure("agentapi wrapper executable not recognized; shell wrappers are never executed");
        }
        return System.IO.Path.GetFileName(candidate).Equals("language_server.exe", StringComparison.OrdinalIgnoreCase) ? [candidate, "agentapi"] : [candidate];
    }
    public JsonObject Run(params string[] arguments)
    {
        var start = new ProcessStartInfo(command[0]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (string part in command.Skip(1).Concat(arguments)) start.ArgumentList.Add(part);
        Process process;
        try { process = Process.Start(start) ?? throw new IOException("agentapi process not created"); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or ArgumentException) { throw new AgentApiFailure(e.Message); }
        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(), errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* Already exited. */ }
                throw new AgentApiFailure("agentapi timed out; delivery may have been accepted", uncertain: true);
            }
            if (!Task.WaitAll([output, errors], 10_000)) throw new AgentApiFailure("agentapi response pipe did not close", uncertain: true);
            if (process.ExitCode != 0) throw new AgentApiFailure($"agentapi {arguments[0]} failed ({process.ExitCode}): {Short(errors.Result)}");
            string raw = output.Result; int begin = raw.IndexOf('{');
            JsonObject result;
            try { result = begin >= 0 ? JsonNode.Parse(raw[begin..]) as JsonObject ?? throw new System.Text.Json.JsonException() : throw new System.Text.Json.JsonException(); }
            catch (System.Text.Json.JsonException) { throw new AgentApiFailure("agentapi response unreadable; delivery may have been accepted", uncertain: true); }
            if (result["error"] is JsonNode error) throw new AgentApiFailure(Short(error.ToString()));
            return result;
        }
    }
    public string Create(string prompt, string title)
    {
        var response = Run("new-conversation", $"--title={Short(title, 80)}", "--", prompt);
        string? conversation = response["response"]?["newConversation"]?["conversationId"]?.ToString();
        if (!RelayPaths.IsConversationId(conversation)) throw new AgentApiFailure("agentapi did not return a conversation identifier", uncertain: true);
        return conversation!;
    }
    public void Send(string conversation, string prompt, string title)
    {
        if (!RelayPaths.IsConversationId(conversation)) throw new AgentApiFailure("Invalid Antigravity conversation identifier");
        Run("send-message", $"--title={Short(title, 144)}", conversation, prompt);
    }
    private static string Short(string text, int max = 618) => new(text.Select(c => char.IsControl(c) ? ' ' : c).Take(max).ToArray());
}

public sealed class NativeSidecar(RelayBox box, NativeAgentApi api)
{
    private readonly Dictionary<string, (double At, int Count)> failures = new();
    public RelayBox Box => box;
    private bool recovered;
    private double loopBeat;
    public static string Prompt(IReadOnlyList<RelayMessage> messages)
    {
        string asks = AppAutomation.WakeText(messages.Where(m => !m.Info));
        string infos = string.Join(", ", messages.Where(m => m.Info).Select(m => $"read(id=\"{m.Id}\")"));
        return asks + (infos.Length == 0 ? "" : RelayPaths.Tr($" For information (no reply): {infos}.", $" Pour info (sans réponse) : {infos}.")) + Calls(messages);
    }
    /// <summary>The calls as Antigravity makes them (its docs: mcp.md, plugins.md). It names a plugin's server
    /// "&lt;plugin&gt;_&lt;server&gt;", and one declared in its global mcp_config.json by its name alone: under the wrong name it looks
    /// for the tools' schemas in a folder that is not there.</summary>
    public static string Calls(IReadOnlyList<RelayMessage> messages)
    {
        string Call(string tool, JsonObject arguments) => $"call_mcp_tool(ServerName=\"{ServerName()}\", ToolName=\"{tool}\", Arguments={arguments.ToJsonString(RelayJsonContext.Relaxed.Options)})";
        var calls = messages.Select(m => Call("read", new() { ["id"] = m.Id })).ToList();
        foreach (var request in messages.Where(m => !m.Info && !m.IsAnswer))
            calls.AddRange([Call("reply", new() { ["id"] = request.Id, ["text"] = "…", ["state"] = "done" }), Call("progress", new() { ["id"] = request.Id, ["note"] = "…" })]);
        return RelayPaths.Tr(" Exact calls: ", " Appels exacts : ") + string.Join(" ; ", calls) + ".";
    }
    private static string ServerName()
    {
        string config = Path.Join(RelayPaths.GeminiHome(), "config");
        static bool Declares(string folder) => (RelayBox.ReadJson(Path.Join(folder, "mcp_config.json"))?["mcpServers"] as JsonObject)?[Registration.Name] is JsonObject;
        return Declares(config) && !Declares(Path.Join(config, "plugins", Registration.Name)) ? Registration.Name : $"{Registration.Name}_{Registration.Name}";
    }
    public static int Attempt(RelayBox box, RelayMessage message) => Math.Max(1, box.RingState(message.Id)?["attempt"]?.GetValue<int>() ?? 0);
    /// <summary>The conversation that refused this answer, while it is there: the answer waits for it, never handed to another.</summary>
    public static string? RefusedBy(RelayBox box, RelayMessage message)
        => message.IsAnswer && LastFailure(box, message)?["refused_by"]?.ToString() is string conversation && RelayPaths.ConversationAlive(conversation) ? conversation : null;
    private static JsonObject? LastFailure(RelayBox box, RelayMessage message) => box.Events(message.Id).LastOrDefault(e => e["kind"]?.ToString() == "livraison ratée");
    /// <summary>A failed delivery is tried again after 20 s; an answer, which never expires, waits longer each time, up to five minutes.</summary>
    private bool TooSoon(RelayMessage message)
        => failures.TryGetValue(message.Id, out var failed) && Reservations.Now() - failed.At < (message.IsAnswer ? Math.Min(300, 20 * Math.Pow(1.618, failed.Count - 1)) : 20);
    /// <summary>Antigravity signed out of Google: it still accepts a message, then the turn ends at once for lack of a model
    /// (28/12/2026). Its Conversation API says nothing of it beforehand, and answers as usual meanwhile.</summary>
    public const string SignedOutKind = "déconnecté de Google";
    private const string NoModel = "plan model not specified";
    /// <summary>True while the last delivery of this message met a signed-out Antigravity: nothing of it was done.</summary>
    public static bool SignedOut(RelayBox box, RelayMessage message)
        => message.To == "antigravity" && box.Events(message.Id).LastOrDefault(e => e["kind"]?.ToString() is "livré" or SignedOutKind)?["kind"]?.ToString() == SignedOutKind;
    public static string SignedOutText => RelayPaths.Tr("Antigravity is signed out of Google: tried again until it is signed in", "Antigravity est déconnecté de Google : nouvel essai jusqu'à sa connexion");
    /// <summary>Each try leaves a dead conversation to archive: after 20 s, then twice as long each time, up to a quarter
    /// of an hour: a night signed out must not hold the request for hours once the user is back.</summary>
    private static bool WaitsForSignIn(RelayBox box, RelayMessage message)
    {
        var tries = box.Events(message.Id).Where(e => e["kind"]?.ToString() == SignedOutKind).ToList();
        return Reservations.Now() - (AppSessions.Epoch(tries[^1]["at"]?.ToString()) ?? 0) < Math.Min(900, 20 * Math.Pow(2, tries.Count - 1));
    }
    public List<JsonObject> Step()
    {
        if (!recovered)
        {
            foreach (var (id, attempt, claim) in box.AllClaims())
                if (claim["owner"]?.ToString() == "sidecar" && claim["phase"]?.ToString() == "submitting" && RelayBox.ClaimLabel(claim) == "uncertain") // Once: a claim already recorded as uncertain is not reported again at each start.
                { box.SetClaim(id, attempt, "sidecar", "uncertain", new() { ["reason"] = "Previous sidecar stopped during submission" }); box.Event(id, "livraison incertaine", new() { ["via"] = "sidecar", ["attempt"] = attempt }); }
            recovered = true;
        }
        // Health accepts a loop up to 300 s old: a durable write every 30 s is enough.
        if (Reservations.Now() - loopBeat >= 30)
        {
            box.SetState("sidecar-loop", new() { ["at"] = RelayBox.NowIso(), ["pid"] = Environment.ProcessId, ["runtime"] = "native" });
            loopBeat = Reservations.Now();
        }
        if (AppTransport.EmergencyStop() || InstalledApps.Absent().Contains("antigravity")) return [];
        if (AppSessions.AntigravityQuota(box) is string reason) { box.SetState("sidecar-paused", new() { ["at"] = RelayBox.NowIso(), ["reason"] = reason }); return []; }
        var waiting = box.Unread("antigravity").Where(m =>
        {
            if ((RelayPaths.RelayHost() != "all" && m.Sender != RelayPaths.RelayHost()) || !CodexSpace.AcceptsCreated(m.Created)) return false;
            foreach (var (attempt, claim) in box.Claims(m.Id))
            {
                if (RelayBox.ClaimLabel(claim) is "uncertain" or "submitting") return false;
                box.RecoverDeadClaim(m.Id, attempt);
            }
            if (RelayRuntime.BeingWaitedFor(box, m) || box.IsRead(m)) return false; // A wait_reply takes it, or has just taken it.
            // A stale request is expired, never delivered late into a new conversation.
            if (RelayExpiry.Reason(m, Reservations.Now()) is not null) { RelayExpiry.Expire(box, m); return false; }
            if (m.IsAnswer && TooSoon(m)) return false; // Its longer wait holds back no request of its topic.
            bool signedOut = SignedOut(box, m), given = !signedOut && box.HasEvent(m.Id, "livré");
            if (signedOut && WaitsForSignIn(box, m)) return false;
            if (m.Continuation is string prior && (given || AnswerReturn.NotYet(box, "antigravity", prior, Reservations.Now()) is not null)) return false;
            return box.ClaimOf(m.Id, Attempt(box, m)) is null && !(Attempt(box, m) == 1 && given);
        }).ToList();
        // What belongs to a known conversation never goes to a room; an information note about its request waits in its inbox.
        var pending = waiting.Where(m => m.OwedTo is null).GroupBy(m => (m.Topic, Folder: ProjectFolder.Place(box, m), RefusedBy: RefusedBy(box, m), m.Continuation, m.ContextFolder));
        var results = new List<JsonObject>();
        foreach (var owed in waiting.Where(m => m.OwedTo is not null && m.IsAnswer && !Asker.Gone(box, m)).GroupBy(m => m.OwedTo!))
            if (Return(owed.Key, owed.ToList()) is JsonObject result) results.Add(result);
        foreach (var topic in pending.Where(t => !(!t.Any(m => !m.Info) || t.Any(TooSoon))))
        {
            results.Add(Deliver(topic.Key.Topic, topic.ToList(), topic.Key.Folder));
        }
        WatchErrors();
        return results;
    }
    private readonly Dictionary<string, double> busy = new();
    /// <summary>
    /// Brings answers back to the conversation that asked, and to no other: once its turn is over, by its id, with nothing
    /// read of it but its metadata. Archived, unknown or without an answer from Antigravity, they stay unread and are tried
    /// again; null when it is not the moment.
    /// </summary>
    private JsonObject? Return(string asker, List<RelayMessage> answers)
    {
        double now = Reservations.Now();
        if (answers.Any(TooSoon) || now - busy.GetValueOrDefault(asker) < 20 || !AnswerReturn.Available(box, "antigravity", asker)
            || AnswerReturn.Stopped(box, asker) || AnswerReturn.NotYet(box, "antigravity", asker, now) is not null) return null;
        try
        {
            var (archived, run) = AntigravityConversations.Look(asker);
            if (archived) return Kept("the Antigravity conversation that asked is archived");
            if (run is "RUN_STATE_RUNNING" or "RUN_STATE_CANCELLING") { busy[asker] = now; return null; }
            // Another name would read as busy for good, without a word.
            if (run != "RUN_STATE_IDLE") return Kept($"Antigravity gives this conversation a state the relay does not know ({run ?? "none"})");
        }
        catch (AntigravityRefusal e) when (e.Absent)
        {
            foreach (var answer in answers) { var ring = box.RingState(answer.Id) ?? new(); ring["agent"] = "antigravity"; ring["gone"] = true; ring["incident"] = "the Antigravity conversation that asked is no longer there"; ring["incident_at"] = RelayBox.NowIso(); box.SetRingState(answer.Id, ring); }
            return Kept("the Antigravity conversation that asked is no longer there");
        }
        catch (Exception e) when (e is AntigravityRefusal or RelayError or HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException) { return Kept(e.Message); } // Only asked: nothing was sent.
        if (answers.Any(m => AnswerReturn.Taken(box, m))) return null;
        return Deliver(answers[0].Topic, answers, exact: asker);
        JsonObject Kept(string reason) { foreach (var answer in answers) Refused(answer, 1, reason, null); return AppTransport.Result("failed", reason); }
    }
    /// <summary>Notes a delivery that did not take place, to be tried again; false when it says again what was already said.</summary>
    private bool Refused(RelayMessage message, int attempt, string reason, string? refusedBy)
    {
        failures[message.Id] = (Reservations.Now(), failures.GetValueOrDefault(message.Id).Count + 1);
        // The same refusal of an answer, every five minutes for as long as it lasts, is said once.
        if (message.IsAnswer && LastFailure(box, message) is { } last && last["reason"]?.ToString() == reason && last["refused_by"]?.ToString() == refusedBy) return false;
        var told = new JsonObject { ["via"] = "sidecar", ["attempt"] = attempt, ["reason"] = reason };
        if (refusedBy is not null && message.IsAnswer) told["refused_by"] = refusedBy;
        box.Event(message.Id, "livraison ratée", told);
        return true;
    }
    /// <summary>Hands the prompt to the topic's conversation in that folder's project (the general room without a folder),
    /// or to a new one when it has none that still works; returns that conversation. An answer goes back to the one that
    /// refused it, and a refusal leaves its name in <paramref name="refusedBy"/>.</summary>
    private string Hand(string topic, string? folder, List<RelayMessage> messages, string prompt, string title, ref string? refusedBy)
    {
        string slot = "agy" + ProjectFolder.Suffix(folder);
        if (folder is not null && messages[0].Continuation is string prior && AnswerReturn.AntigravityEnabled()
            && !AnswerReturn.Stopped(box, prior))
        {
            bool idle;
            try { idle = AntigravityConversations.Look(prior) == (false, "RUN_STATE_IDLE"); }
            catch (Exception e) when (e is AntigravityRefusal or RelayError or HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException) { idle = false; }
            if (idle)
            {
                try
                {
                    api.Send(prior, Continuity.Prompt(messages), "NexusRelay");
                    AnswerReturn.Count(box, "antigravity", prior, Reservations.Now());
                    return prior;
                }
                catch (AgentApiFailure e)
                {
                    if (e.Uncertain) { AnswerReturn.Count(box, "antigravity", prior, Reservations.Now()); throw; }
                    // Definitely refused, so not counted as a return: use the project's room.
                }
            }
        }
        var previous = box.TopicState(topic, slot);
        string? old = previous?["conversation"]?.ToString();
        string? context = folder is null ? null : ProjectFolder.Workspace(box, messages[0], folder, out _, preferTarget: true) ?? folder;
        string? conversation = RefusedBy(box, messages[0]) is string refusing && Usable(refusing) ? refusing : old;
        if (conversation is not null && (!Usable(conversation) || context is not null &&
            !ProjectFolder.SameFolder(previous?["context_folder"]?.ToString() ?? folder, context))) conversation = null;
        if (conversation is not null)
        {
            try { api.Send(conversation, prompt, title); }
            catch (AgentApiFailure e) when (!e.Uncertain)
            {
                // A request may start again in a new conversation; an answer means nothing to one that asked nothing.
                if (messages.Any(m => m.IsAnswer)) { refusedBy = conversation; throw; }
                conversation = null;
            }
        }
        if (conversation is null)
        {
            conversation = folder is null ? api.Create(prompt, $"NexusRelay · {topic}")
                : AntigravityConversations.Create(ProjectFolder.AntigravityProject(context!, out string? gone) ?? throw new AntigravityRefusal("no project", gone!), $"NexusRelay · {topic}", prompt);
            box.SetTopicState(topic, slot, new() { ["conversation"] = conversation, ["folder"] = folder, ["context_folder"] = context, ["created"] = RelayBox.NowIso() });
            if (old is not null && old != conversation)
            {
                var retired = box.TopicState(topic, "agy_retired")?["conversations"] as JsonArray ?? [];
                retired.Add((JsonNode?)old); box.SetTopicState(topic, "agy_retired", new() { ["conversations"] = retired.DeepClone() });
            }
        }
        return conversation;
    }
    public JsonObject Deliver(string topic, List<RelayMessage> messages, string? folder = null, string? exact = null)
    {
        double started = Reservations.Now();
        var owned = messages.Select(m => (Message: m, Attempt: Attempt(box, m))).Where(item => box.Claim(item.Message.Id, item.Attempt, "sidecar")).ToList();
        if (!owned.Any(item => !item.Message.Info))
        {
            foreach (var item in owned) box.Release(item.Message.Id, item.Attempt, "sidecar");
            return AppTransport.Result("skipped", "Delivery already owned");
        }
        if (owned.Any(item => box.Claims(item.Message.Id).Any(c => c.Attempt != item.Attempt && RelayBox.ClaimLabel(c.Claim) is "uncertain" or "submitting")))
        {
            foreach (var item in owned) box.Release(item.Message.Id, item.Attempt, "sidecar");
            return AppTransport.Result("skipped", "A previous delivery is uncertain");
        }
        string? refusedBy = null;
        try
        {
            foreach (var item in owned) box.SetClaim(item.Message.Id, item.Attempt, "sidecar", "submitting", new() { ["submitted"] = RelayBox.NowIso() });
            var asked = owned.Select(item => item.Message).ToList();
            string prompt = Prompt(asked);
            string title = $"{messages[0].Sender} : {messages[0].Text.Split('\n')[0]}";
            string conversation;
            if (exact is not null)
            {
                conversation = exact;
                if (AnswerReturn.AntigravityOwned(box, exact)) api.Send(exact, prompt, title);
                else api.Send(exact, AnswerReturn.Text(asked) + Calls(asked), "NexusRelay");
            }
            else try { conversation = Hand(topic, folder, asked, prompt, title, ref refusedBy); }
            catch (AntigravityRefusal e) when (folder is not null) // Nothing was created there: the general room takes the message.
            {
                ProjectFolder.Leave(box, messages, ProjectFolder.AntigravityDenied(folder, e.Code));
                conversation = Hand(topic, null, asked, prompt, title, ref refusedBy);
            }
            if (exact is not null) AnswerReturn.Count(box, "antigravity", exact, started);
            foreach (var item in owned)
            {
                box.SetClaim(item.Message.Id, item.Attempt, "sidecar", "delivered", new() { ["conversation"] = conversation });
                box.Event(item.Message.Id, "livré", new() { ["conversation"] = conversation, ["via"] = "sidecar", ["attempt"] = item.Attempt }); failures.Remove(item.Message.Id);
            }
            Journal.Note(messages[0].Sender, "livraison", "antigravity", "✓", (Reservations.Now() - started) * 1000, null, messages[0].Id, "sidecar");
            return new() { ["status"] = "delivered", ["conversation"] = conversation };
        }
        catch (Exception exception)
        {
            // Boundary: every failure after the claim is recorded on the claim, never lost.
            // Only a known API rejection is replayable. Unexpected failures after the claim remain uncertain.
            bool uncertain = exception is not AgentApiFailure failure || failure.Uncertain, news = uncertain;
            if (uncertain && exact is not null) AnswerReturn.Count(box, "antigravity", exact, started);
            foreach (var item in owned)
            {
                if (uncertain)
                {
                    box.SetClaim(item.Message.Id, item.Attempt, "sidecar", "uncertain", new() { ["reason"] = exception.Message });
                    box.Event(item.Message.Id, "livraison incertaine", new() { ["via"] = "sidecar", ["attempt"] = item.Attempt, ["reason"] = exception.Message });
                }
                else { box.Release(item.Message.Id, item.Attempt, "sidecar"); news |= Refused(item.Message, item.Attempt, exception.Message, refusedBy); }
            }
            if (news) Journal.Note(messages[0].Sender, "livraison", "antigravity", uncertain ? "~" : "✗", (Reservations.Now() - started) * 1000, exception.Message, messages[0].Id, "sidecar");
            return AppTransport.Result(uncertain ? "uncertain" : "failed", exception.Message);
        }
    }
    /// <summary>A conversation that can still work: there, not archived, its last turn neither failed nor stopped for half an hour.</summary>
    private static bool Usable(string conversation)
        => RelayPaths.ConversationAlive(conversation) && AppSessions.AntigravityError(conversation) is null && AppSessions.AntigravityTurn(conversation) is var turn && turn.Error is null
            && !(turn is { Finished: false, At: double at } && Reservations.Now() - at > 30 * 60);
    // Deliveries whose watch is over (answered, stopped on error, too old): never read again.
    // The loop runs every second, so re-reading the whole delivery history kept a core busy.
    private readonly HashSet<(string Id, int Attempt)> watched = new();
    private void WatchErrors()
    {
        foreach (var (id, attempt, claim) in box.AllClaims((id, attempt) => watched.Contains((id, attempt))))
        {
            if (RelayBox.ClaimLabel(claim) != "delivered") continue;
            // A delivered claim is final: another owner's never becomes the sidecar's.
            if (claim["owner"]?.ToString() != "sidecar" || claim["conversation"]?.ToString() is not string conversation) { watched.Add((id, attempt)); continue; }
            double since = AppSessions.Epoch(claim["submitted"]?.ToString()) ?? 0;
            if (Reservations.Now() - since > 6 * 3600 || box.HasEvent(id, "arrêt sur erreur") || box.Replies(id).Any(m => m.Sender == "antigravity")) { watched.Add((id, attempt)); continue; }
            var message = box.Get(id);
            if (message?.IsAnswer == true || message?.Continuation == conversation) { watched.Add((id, attempt)); continue; } // Never inspect the user's conversation.
            if (message is null || !CodexSpace.AcceptsCreated(message.Created) || RelayPaths.RelayHost() != "all" && message.Sender != RelayPaths.RelayHost()) continue;
            var turn = AppSessions.AntigravityError(conversation) ?? AppSessions.AntigravityTurn(conversation);
            if (turn.Error is null || turn.At < since - 5) continue;
            if (turn.Error.Contains(NoModel, StringComparison.Ordinal))
            {
                // Said before the claim is freed, and once: a message already delivered is given again only for this reason.
                if (!SignedOut(box, message))
                {
                    box.Event(id, SignedOutKind, new() { ["conversation"] = conversation, ["reason"] = turn.Error, ["via"] = "sidecar" });
                    Journal.Note(message.Sender, "tour", "antigravity", "✗", null, turn.Error, id, "sidecar");
                }
                box.Release(id, attempt, "sidecar");
            }
            else { box.Event(id, "arrêt sur erreur", new() { ["conversation"] = conversation, ["reason"] = turn.Error, ["via"] = "sidecar" }); Journal.Note(message.Sender, "tour", "antigravity", "✗", null, turn.Error, id, "sidecar"); watched.Add((id, attempt)); }
        }
    }
    public static readonly TimeSpan IdleStep = TimeSpan.FromSeconds(5);
    // Messages are written as a temporary file then renamed: both raise the event, a missed one waits for the timeout.
    public static FileSystemWatcher? MessagesWatcher(string root, EventWaitHandle changed)
    {
        try
        {
            string folder = Path.Join(root, "messages");
            Directory.CreateDirectory(folder);
            var watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, InternalBufferSize = 64 * 1024 };
            watcher.Created += (_, _) => changed.Set();
            watcher.Renamed += (_, _) => changed.Set();
            watcher.Error += (_, _) => changed.Set();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"sidecar: messages watcher unavailable, polling every second ({e.Message})");
            return null;
        }
    }
    public static int Run()
    {
        using var instance = DaemonSupervisor.AcquireLock(Path.Join(RelayPaths.RelayHome(), "sidecar-native.lock"));
        if (instance is null) return 0;
        var sidecar = new NativeSidecar(new(), new());
        RelayPaths.MarkRestartable("sidecar");
        string loaded = RelayPaths.CodeFingerprint();
        int? hostPid = Reservations.AncestorPid("antigravity.exe");
        using Process? appHost = hostPid is int parent ? Process.GetProcessById(parent) : null;
        using var cancelled = new CancellationTokenSource();
        var beat = Task.Run(async () =>
        {
            while (!cancelled.IsCancellationRequested)
            {
                try { new RelayBox().SetState("sidecar", new() { ["at"] = RelayBox.NowIso(), ["pid"] = Environment.ProcessId, ["runtime"] = "native", ["projects"] = 1 }); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"sidecar heartbeat: {e.Message}"); }
                try { await Task.Delay(TimeSpan.FromSeconds(5), cancelled.Token); } catch (OperationCanceledException) { /* Stopping: the loop condition ends the heartbeat. */ }
            }
        });
        // A new message wakes the loop at once; the timeout still runs retries, error watch and restart checks.
        using var changed = new AutoResetEvent(false);
        using var watcher = MessagesWatcher(new RelayBox().Root, changed);
        double tidied = 0; string stopped = "stopped by an error";
        try
        {
            while (true)
            {
                try { sidecar.Step(); } catch (Exception e) { Console.Error.WriteLine($"sidecar: {e.Message}"); } // Boundary: one failed step never stops the sidecar loop.
                // Finished relay conversations are archived here, the only relay process Antigravity gives its Conversation API to.
                if (Reservations.Now() - tidied >= 60)
                {
                    tidied = Reservations.Now();
                    try { var tidy = AppAutomation.TidyAntigravity(sidecar.Box); tidy["at"] = RelayBox.NowIso(); sidecar.Box.SetState("agy-tidy", tidy); }
                    catch (Exception e) { Console.Error.WriteLine($"sidecar tidy: {e.Message}"); } // Boundary: a failed tidy never stops deliveries.
                }
                if (RelayPaths.RestartWanted(Path.Join(RelayPaths.RelayHome(), "sidecar-restart.request"), loaded)) { stopped = "restart requested for a new engine"; return 0; }
                if (appHost?.HasExited == true) { stopped = StoppedWithAntigravity; return 0; }
                changed.WaitOne(watcher is null ? IdleStep / 5 : IdleStep);
            }
        }
        finally
        {
            cancelled.Cancel(); beat.GetAwaiter().GetResult();
            // Why it stopped, for status() and selftest: a dead heartbeat alone does not say whether Antigravity was closed.
            try { new RelayBox().SetState("sidecar-stopped", new() { ["at"] = RelayBox.NowIso(), ["pid"] = Environment.ProcessId, ["reason"] = stopped }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(e.Message); }
        }
    }
    public const string StoppedWithAntigravity = "Antigravity closed";
}
