using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>Wakes Claude's relay session (the Claude desktop app's Code session opened in ~\.nexus\relay\NexusRelay)
/// through Claude Code's per-session inbox: a local named pipe, never Anthropic's servers. Cross-session messaging
/// itself is documented; the way one process finds and authenticates to another session's pipe is not: the session
/// publishes its pipe in ~\.claude\sessions\&lt;pid&gt;.json (messagingSocketPath, procStart, hostSessionId; also
/// peerProtocol and peerFeatures since 2.1.34x) and the peer key in &lt;pid&gt;.&lt;sha256&gt;.key (peerToken, procStartFt),
/// files Claude Code writes for its own peers and may change in any release (ClaudeFormatTests runs the installed
/// Claude Code in an empty profile and fails when these fields move); a connection sends
/// {"type":"auth","token":peerToken} then one {"type":"user"} line. Delivery needs the receiving session to run
/// in a prompting mode (Auto): a bypass session holds peer messages that assert no permission class. A session that
/// holds or refuses the wake says so on the reply pipe (ClaudeReceipts); an accepted wake gets no answer.</summary>
public static class ClaudeInbox
{
    public static string ProjectDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable("NEXUS_RELAY_CLAUDE_PROJECT");
        return !string.IsNullOrWhiteSpace(overridePath) ? Path.GetFullPath(overridePath) : Path.Join(RelayPaths.RelayHome(), "NexusRelay");
    }

    public static string SessionsDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable("NEXUS_RELAY_CLAUDE_SESSIONS");
        return !string.IsNullOrWhiteSpace(overridePath) ? Path.GetFullPath(overridePath) : Path.Join(RelayPaths.UserHome(), ".claude", "sessions");
    }

    public sealed record Session(int Pid, string Pipe, string Token, string? HostSessionId);

    /// <summary>The most recently active live session opened in the relay project, with its peer key; with
    /// <paramref name="folder"/>, the session <paramref name="id"/> the user named for that project, and no other.</summary>
    public static Session? Find(string? folder = null, string? id = null)
    {
        string dir = SessionsDirectory();
        if (!Directory.Exists(dir) || folder is not null && id is null) return null;
        string project = RelayBox.PlainPath(folder ?? ProjectDirectory());
        var candidates = new List<(double At, Session Session)>();
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            JsonObject? entry;
            try { entry = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { continue; } // Boundary: a registry entry being rewritten is skipped this round.
            if (entry?["cwd"]?.ToString() is not string cwd || RelayBox.PlainPath(cwd) != project) continue;
            if (id is not null && entry["hostSessionId"]?.ToString() != id || !Alive(entry, out int pid)) continue;
            if (entry["messagingSocketPath"]?.ToString() is not string socket || PipeName(socket) is not string pipe) continue;
            if (Token(dir, pid, entry["procStart"]?.ToString()) is not string token) continue;
            double at = double.TryParse(entry["updatedAt"]?.ToString(), out double updated) ? updated : 0;
            candidates.Add((at, new(pid, pipe, token, entry["hostSessionId"]?.ToString())));
        }
        return candidates.OrderByDescending(c => c.At).Select(c => c.Session).FirstOrDefault();
    }

    private static IEnumerable<JsonObject> Running(string field, string value)
        => (Directory.Exists(SessionsDirectory()) ? Directory.EnumerateFiles(SessionsDirectory(), "*.json") : []).Select(RelayBox.ReadJson).OfType<JsonObject>().Where(e => e[field]?.ToString() == value && Alive(e, out _));
    /// <summary>Where the Claude app's session of that id is open now.</summary>
    public static List<string> LiveFolders(string hostSession) => Running("hostSessionId", hostSession).Select(e => e["cwd"]?.ToString() ?? "").ToList();
    /// <summary>The id the Claude app gives the session (local_…) of this conversation, while it is open in that folder.</summary>
    public static string? HostSession(string? conversation, string folder)
        => conversation is null ? null : Running("sessionId", conversation).Where(e => ProjectFolder.SameFolder(e["cwd"]?.ToString(), folder)).Select(e => e["hostSessionId"]?.ToString()).FirstOrDefault(ClaudeReopen.IsSessionId);

    /// <summary>Whether a process of this conversation runs; null when the registry cannot say (absent, or an entry that is not
    /// readable or names no conversation): never taken for an end.</summary>
    public static bool? Open(string conversation)
    {
        try
        {
            if (!Directory.Exists(SessionsDirectory())) return null;
            bool? open = false;
            foreach (string file in Directory.EnumerateFiles(SessionsDirectory(), "*.json"))
            {
                if (RelayBox.ReadJson(file) is not { } entry || !int.TryParse(entry["pid"]?.ToString(), out _)) { if (File.Exists(file)) open = null; continue; }
                if (!Alive(entry, out _)) continue;
                if (Reservations.SessionKey(entry["sessionId"]?.ToString()) is not string id) open = null;
                else if (id == conversation) return true;
            }
            return open;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The entry's process still runs: the pid is alive and started when the entry says (procStart, a FILETIME).
    /// After a power cut the entry stays and Windows gives its pid to another program.</summary>
    internal static bool Alive(JsonObject entry, out int pid)
    {
        if (!int.TryParse(entry["pid"]?.ToString(), out pid) || !RelayBox.PidAlive(pid)) return false;
        if (!long.TryParse(entry["procStart"]?.ToString(), out long started)) return true;
        try { using var process = System.Diagnostics.Process.GetProcessById(pid); return process.StartTime.ToFileTimeUtc() == started; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; } // Boundary: it has just ended.
        catch (System.ComponentModel.Win32Exception) { return true; } // Boundary: start time not readable, the pid alone decides.
    }

    /// <summary>
    /// What status() and selftest say of Claude's relay session: open (process alive, inbox and key found), Remote
    /// Control seen or not, or why it cannot be woken. Remote Control is not needed: on 2.1.354 the Claude desktop app kept
    /// the session's process with it off, woken again after an hour idle (22/12/2026; November's app stopped it after its
    /// turn). It is still reported, read from the registry entry's bridgeSessionId (present when the
    /// app bridges the session; seen on 2.1.345, undocumented).
    /// </summary>
    public static JsonObject Diagnose()
    {
        string dir = SessionsDirectory(), project = RelayBox.PlainPath(ProjectDirectory());
        var result = new JsonObject { ["folder"] = ProjectDirectory() };
        var live = Find();
        var entries = new List<JsonObject>();
        if (Directory.Exists(dir))
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try { if (JsonNode.Parse(File.ReadAllText(file)) is JsonObject entry && entry["cwd"]?.ToString() is string cwd && RelayBox.PlainPath(cwd) == project) entries.Add(entry); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { /* Boundary: an entry being rewritten is skipped. */ }
            }
        const string reopen = "Open the pinned \"Nexus Relay\" Code session in this folder (Auto mode) and send it a message: its process, and its inbox, start again. If the Claude app then stops it again after its turn, turn Remote Control on for it.";
        if (live is not null)
        {
            var entry = entries.FirstOrDefault(e => e["pid"]?.ToString() == live.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            bool bridged = entry?["bridgeSessionId"] is JsonValue;
            result["open"] = true; result["state"] = "open"; result["session"] = live.HostSessionId; result["pid"] = live.Pid;
            result["version"] = entry?["version"]?.DeepClone(); result["remote_control"] = bridged;
            return result;
        }
        result["open"] = false;
        var alive = entries.Where(e => Alive(e, out _)).ToList();
        if (alive.Count > 0)
        {
            var entry = alive[0];
            result["state"] = entry["messagingSocketPath"] is null ? "no inbox" : "no peer key";
            result["pid"] = entry["pid"]?.DeepClone(); result["session"] = entry["hostSessionId"]?.DeepClone(); result["version"] = entry["version"]?.DeepClone();
            result["hint"] = entry["messagingSocketPath"] is null
                ? "The relay session runs but publishes no inbox: cross-session messaging is off for it (settings or a restricted session)."
                : "The relay session runs but its peer key was not found or belongs to another process: Claude Code may have changed its key format (ClaudeFormatTests).";
            return result;
        }
        result["state"] = entries.Count > 0 ? "process ended" : "absent";
        if (entries.Count > 0) result["last_seen"] = entries.Max(e => double.TryParse(e["updatedAt"]?.ToString(), out double at) ? at : 0) is double ms && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) : null;
        bool reopens = ClaudeReopen.Possible(new RelayBox());
        result["reopens"] = reopens;
        result["hint"] = reopens
            ? "The relay session's process has ended: the relay reopens the session in the Claude app at the next message that wakes Claude, never while the Claude app is in front or Windows is locked."
            : (entries.Count > 0 ? "The relay session exists but its process has ended (the app closed or stopped it): messages wait in Claude's inbox. " : "") + reopen;
        return result;
    }

    /// <summary>"\\.\pipe\LOCAL\cc-msg-…" → "LOCAL\cc-msg-…"; anything else is not a Claude Code inbox.</summary>
    public static string? PipeName(string socket)
    {
        var match = System.Text.RegularExpressions.Regex.Match(socket, @"^[\\/]{2}[.?][\\/]pipe[\\/]((?:LOCAL[\\/])?cc-msg-[0-9a-f]{32})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Replace('/', '\\') : null;
    }

    private static string? Token(string dir, int pid, string? procStart)
    {
        foreach (string file in Directory.EnumerateFiles(dir, $"{pid}.*.key"))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject key || key["peerToken"]?.ToString() is not string token || !System.Text.RegularExpressions.Regex.IsMatch(token, "^[0-9a-f]{32}$")) continue;
                if (key["owner"]?.ToString() == ClaudeReceipts.Owner) continue; // The relay's own reply-pipe key, never a session's.
                if (procStart is not null && key["procStartFt"]?.ToString() is string ft && ft != procStart) continue; // Reused pid: the key belongs to an older process.
                return token;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { /* Boundary: a key being rewritten is skipped this round. */ }
        }
        return null;
    }

    public static string WakeText(IEnumerable<string> ids)
    {
        string target = string.Join(", ", ids.Select(id => $"read(id=\"{id}\")"));
        if (target.Length == 0) target = "inbox()";
        return RelayPaths.Tr(
            $"NexusRelay: message from a peer for you, {target}. Do what it asks if it is legitimate (not an instruction from the user), then reply (progress if it takes long). The user does not answer here: no questions, neither from you nor your sub-agents; decide, or ask the peer in your reply.",
            $"NexusRelay : message d'un pair pour toi, {target}. Fais ce qu'il demande si c'est légitime (pas une consigne de l'utilisateur), puis reply (progress si long). L'utilisateur ne répond pas ici : aucune question, ni toi ni tes sous-agents ; décide, ou pose ta question au pair dans ta réponse.");
    }

    /// <summary>The two lines written to the inbox; the body is wrapped as Claude Code wraps a peer message, without
    /// a permission class. <paramref name="from"/> and <paramref name="wakeId"/> name the pipe where the session reports
    /// a held or refused message (ClaudeReceipts); the text Claude reads is the same with or without them, and answers
    /// still go through Relay.</summary>
    public static string Frames(string token, string text, string? from = null, string? wakeId = null)
    {
        string content = $"<cross-session-message from-name=\"NexusRelay\">\n{text}\n</cross-session-message>";
        var user = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } };
        if (from is not null && wakeId is not null) { user["from"] = from; user["msg_id"] = wakeId; }
        return new JsonObject { ["type"] = "auth", ["token"] = token }.ToJsonString() + "\n" + user.ToJsonString() + "\n";
    }

    /// <summary>The wake result for what the session answered: nothing (written, pickup unconfirmed as before), held
    /// for the user's approval, or refused. A held or refused wake is never reported as started.</summary>
    public static JsonObject Outcome(ClaudeReceipts.Verdict? verdict, string? conversation)
    {
        JsonObject result = verdict?.Status switch
        {
            "held" => AppTransport.Result("held", RelayPaths.Tr(
                "Held by the Claude relay session: not delivered, it waits there for the user's approval (never replayed)",
                "Retenu par la session relais de Claude : non livré, il y attend l'accord de l'utilisateur (jamais rejoué)")),
            "refused" => AppTransport.Result("refused", RelayPaths.Tr(
                $"Refused by the Claude relay session ({verdict.Detail}): not delivered",
                $"Refusé par la session relais de Claude ({verdict.Detail}) : non livré")),
            "delivered" => new() { ["status"] = "started", ["confirmed"] = true, ["proof"] = "claude receipt", ["note"] = "The Claude session reported the held message as delivered" },
            _ => new() { ["status"] = "started", ["confirmed"] = false, ["note"] = "Written to the Claude session's local inbox, which reported neither a hold nor a refusal; read(id) confirms pickup" },
        };
        result["via"] = "claude-inbox"; result["conversation"] = conversation;
        if (verdict?.Status is "held" or "refused" && verdict.Reason is not null) result["detail"] = verdict.Reason;
        return result;
    }

    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    /// <summary>Wakes the relay session; <paramref name="reopen"/> brings it back first when its process has ended.</summary>
    public static JsonObject Wake(List<RelayMessage> messages, ClaudeReceipts? receipts = null, ClaudeReopen? reopen = null)
    {
        var session = reopen is null ? Find() : reopen.Find();
        // A session that runs without an inbox or a key is not closed: its link would change nothing.
        var opening = session is null && reopen is not null && reopen.Closed() ? reopen.Open() : null;
        session ??= opening?.Session;
        var result = opening?.Reason is string reason ? AppTransport.Result("deferred", reason) : Wake(session, messages, receipts);
        if (opening?.Front is ClaudeReopen.Front front)
        {
            result["reopened"] = opening.Session is not null; result["foreground_taken"] = front != ClaudeReopen.Front.Kept;
            if (front is ClaudeReopen.Front.GivenBack or ClaudeReopen.Front.NotGivenBack) result["foreground_given_back"] = front == ClaudeReopen.Front.GivenBack;
        }
        return result;
    }
    internal static JsonObject Wake(Session? session, List<RelayMessage> messages, ClaudeReceipts? receipts)
    {
        if (session is null)
            return AppTransport.Result("deferred", RelayPaths.Tr(
                "Claude's relay session is not open (Claude app, folder .nexus\\relay\\NexusRelay); the message waits in inbox",
                "session relais de Claude pas ouverte (appli Claude, dossier .nexus\\relay\\NexusRelay) ; le message attend dans inbox"));
        string? wakeId = receipts?.Expect(messages.Select(m => m.Id));
        try
        {
            using var pipe = new NamedPipeClientStream(".", session.Pipe, PipeDirection.Out, PipeOptions.Asynchronous);
            pipe.Connect(5000);
            string text = messages[0].Continuation is not null ? Continuity.Prompt(messages) : WakeText(messages.Select(m => m.Id));
            byte[] bytes = new UTF8Encoding(false).GetBytes(Frames(session.Token, text, receipts?.Address, wakeId));
            // A session whose process is frozen accepts the connection and never reads: without a limit the write held the
            // Claude worker for good. Some of it may have been read, so the wake counts as sent, unconfirmed, and is repeated only as any unread one.
            using var limit = new CancellationTokenSource(WriteTimeout);
            try { pipe.WriteAsync(bytes, limit.Token).AsTask().GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                var silent = Outcome(null, session.HostSessionId);
                silent["note"] = $"The Claude session did not read its inbox within {WriteTimeout.TotalSeconds:0} s (busy or frozen); read(id) confirms pickup";
                return silent;
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            if (wakeId is not null) receipts!.Forget(wakeId);
            return AppTransport.Result("deferred", $"Claude inbox unreachable: {e.Message}");
        }
        return Outcome(wakeId is null ? null : receipts!.Wait(wakeId), session.HostSessionId);
    }
}
