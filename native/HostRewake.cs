using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

/// <summary>Claude Code `Stop` hook run with asyncRewake: once the host's turn is over, waits in the background for
/// the answers to the requests this conversation sent and still has open, then exits 2 so Claude Code wakes the
/// conversation with them (the host no longer blocks on wait_reply). The requests are read from the conversation's
/// transcript (results of the send tool); a newer turn end of the same conversation takes over the wait.
/// <para>Claude Code 2.1.333 and later end a turn after eight stop-hook continuations in a row, asyncRewake wakes
/// included whatever their delay; a tool call resets the count (code.claude.com/docs/en/hooks, Stop input;
/// CLAUDE_CODE_STOP_HOOK_BLOCK_CAP changes it). A wake past that cap would be dropped while its answers are already marked
/// read: the hook counts its own wakes of the conversation since the last tool call or user prompt, and one wake short of
/// the cap leaves the answers unread in the inbox instead (the next prompt's notice lists them), records it in the
/// "rewake-capped" state that status() shows, and journals it.</para></summary>
public static partial class HostRewake
{
    public const double MaxWaitSeconds = 12 * 3600;   // a request's life; the hook's timeout in hooks.json is 43800 s
    public const double PartialAfterSeconds = 10 * 60;
    public const double MaxAgeSeconds = 12 * 3600;
    /// <summary>A sub-agent asked: its own wait_reply calls may take the answer, one after the other, for this long.</summary>
    public const double SubAgentGraceSeconds = 60;
    private const int MaxShown = 6000;
    public const int DefaultBlockCap = 8;
    public const string CappedState = "rewake-capped";
    /// <summary>Claude Code's cap on stop-hook continuations in a row (its own variable, inherited by the hook).</summary>
    public static int BlockCap() => int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_CODE_STOP_HOOK_BLOCK_CAP"), out int cap) && cap >= 0 ? cap : DefaultBlockCap;
    /// <summary>Wakes allowed in a row: one less than the cap, which leaves room for any other Stop hook's continuation.</summary>
    public static int WakesInARow() => BlockCap() is var cap && cap == 0 ? int.MaxValue : Math.Max(1, cap - 1); // 0: Claude Code's "no cap".
    /// <summary>The user's prompt resets the count: the notice hook (UserPromptSubmit) leaves this mark.</summary>
    public static string PromptMark(RelayBox box, string session) => Path.Join(box.Root, "rewake", session + ".prompt");

    /// <summary>Whether the Claude Code process that started this hook has ended (CLAUDE_PID, which it gives its hooks,
    /// checked by ClaudeFormatTests too). The hook outlives it and its output then reaches nobody, without an error.
    /// Without the variable, never.</summary>
    private static Func<bool> ClaudeClosed()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_PID"), out int pid)) return () => false;
        var claude = new JsonObject { ["pid"] = pid };
        try { using var process = System.Diagnostics.Process.GetProcessById(pid); claude["procStart"] = process.StartTime.ToFileTimeUtc(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { /* Already ended, or its start is not readable: the pid alone decides. */ }
        return () => !ClaudeInbox.Alive(claude, out _);
    }

    [GeneratedRegex(@"\d{8}T\d{9}-[0-9a-f]{6}", RegexOptions.Compiled)]
    private static partial Regex IdRegex();

    // A message shown to the conversation (wait_reply, read, inbox render it as "id": "…"; a wake names "reply …"),
    // not one only listed by its id (track's "replies": ["…"]).
    [GeneratedRegex(@"(?:(?<![A-Za-z_])id(?:\x5C*""|\x5Cu0022)\s*:\s*(?:\x5C*""|\x5Cu0022)|\breply )(\d{8}T\d{9}-[0-9a-f]{6})", RegexOptions.Compiled)]
    private static partial Regex ShownRegex();

    public static int Run(string[] args)
    {
        string? agent = null;
        try
        {
            int idx = Array.IndexOf(args, "--await-replies");
            string me = agent = RelayPaths.NormalizeAgent(idx + 1 < args.Length ? args[idx + 1] : "claude");
            var host = RelayPaths.RelayHost();
            if (host != "all" && me != host)
                return 0;
            var entry = JsonNode.Parse(Console.In.ReadToEnd()) as JsonObject ?? new JsonObject();
            string session = new((entry["session_id"]?.ToString() ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(80).ToArray());
            string? transcript = entry["transcript_path"]?.ToString();
            if (session.Length == 0 || string.IsNullOrEmpty(transcript))
                return 0;
            var box = new RelayBox();
            // Nothing posted recently: nothing to wait for. The transcript (up to 85 MB) was read eleven times at the end
            // of every turn, almost always for no request. The send tool writes its message before the turn ends.
            if (!box.PostedSince(me, Reservations.Now() - MaxAgeSeconds) && !box.Unread(me).Any(m => m.IsAnswer && m.OwedTo == session)) return 0;
            var claudeClosed = ClaudeClosed();
            string turn = RelayBox.RandomHex(6);
            string lease = Path.Join(box.Root, "rewake", session + ".json");
            // Answers already brought to this conversation by an earlier wake, in case its transcript does not keep them.
            var previous = RelayBox.ReadJson(lease);
            var delivered = (previous?["delivered"] as JsonArray ?? []).Select(n => n?.ToString() ?? "").ToHashSet(StringComparer.Ordinal);
            // Wakes in a row of this conversation: the transcript's length at the last wake, and when it was.
            int streak = previous?["streak"]?.GetValue<int>() ?? 0;
            long offset = previous?["offset"]?.GetValue<long>() ?? 0;
            double wokenAt = previous?["woken_at"]?.GetValue<double>() ?? 0;
            JsonObject Lease(JsonObject fields)
            {
                fields["turn"] = turn; fields["at"] = RelayBox.NowIso(); fields["delivered"] = new JsonArray(delivered.Order().TakeLast(200).Select(d => (JsonNode)d).ToArray());
                fields["streak"] = streak; fields["offset"] = offset; fields["woken_at"] = wokenAt;
                return fields;
            }
            RelayBox.WriteState(lease, Lease(new JsonObject { ["pid"] = Environment.ProcessId }));
            // A lease another program holds is not a newer turn's: the wait goes on, or its answers would wake nobody.
            bool Superseded() => RelayBox.ReadJson(lease) is { } current ? current["turn"]?.ToString() != turn : !File.Exists(lease);

            // The transcript is written asynchronously: the last sends of the turn may land a moment after Stop.
            // Read again for a while, unless this very turn shows that there is nothing more to come (Settled): always so for
            // a conversation alone on 2.1.358, not promised by older versions.
            bool settled = Settled(entry, transcript);
            var (sent, seen) = Conversation(transcript);
            seen.UnionWith(delivered);
            var pending = Pending(box, me, sent, seen, session);
            // Absent from the transcript: sent in the last moments, or by a sub-agent, which has its own.
            bool Own(RelayMessage ask) => sent.Contains(ask.Id);
            for (int i = 0; i < 10 && !settled && !pending.Any(Own) && box.PostedSince(me, Reservations.Now() - 60); i++)
            {
                Thread.Sleep(1000);
                (sent, seen) = Conversation(transcript);
                seen.UnionWith(delivered);
                pending = Pending(box, me, sent, seen, session);
            }
            // A sub-agent's answer counts once it had the time to take it.
            List<RelayMessage> Arrived(RelayMessage ask)
                => RepliesTo(box, ask) is var replies && (Own(ask) || !replies.Any(r => !r.Info && !box.IsRead(r) && (RelayRuntime.BeingWaitedFor(box, r) || Reservations.Now() - ParseEpoch(r.Created) < SubAgentGraceSeconds))) ? replies : [];
            if (pending.Count == 0)
                return 0;

            double started = Reservations.Now();
            double? firstAnswer = null;
            while (true)
            {
                if (Superseded() || claudeClosed())
                    return 0;
                var replies = pending.ToDictionary(m => m, Arrived);
                var answered = pending.Where(m => replies[m].Count > 0).ToList();
                // Read once: what is brought, marked read and noted below is the same list.
                var answers = answered.SelectMany(m => replies[m].Where(r => !r.Info).Select(r => (Ask: m, Answer: r))).ToList();
                var closed = pending.Where(m => !answered.Contains(m) && (box.HasEvent(m.Id, McpServer.CancelledKind) || box.HasEvent(m.Id, RelayExpiry.Kind) || McpServer.GivenUpReason(box, m) is not null)).ToList();
                if (answers.Count > 0)
                    firstAnswer ??= Reservations.Now();   // an info answer closes its request silently: no partial wake
                double now = Reservations.Now();
                bool all = answered.Count + closed.Count == pending.Count;
                bool partial = firstAnswer is double first && now - first >= PartialAfterSeconds;
                bool timeout = now - started >= MaxWaitSeconds;
                if (all || partial || timeout)
                {
                    var known = Conversation(transcript).Seen;
                    known.UnionWith(delivered);
                    known.UnionWith(answers.Where(a => !Own(a.Ask) && box.IsRead(a.Answer)).Select(a => a.Answer.Id)); // Taken by the sub-agent.
                    if (Superseded() || claudeClosed())
                        return 0;   // a newer turn end took the wait over while the transcript was read, or nobody is left to wake: the answers stay unread
                    if (ToolCallSince(transcript, offset) || PromptSince(box, session, wokenAt))
                        streak = 0;
                    if (streak >= WakesInARow() && WouldWake(answers, closed, timeout, known))
                    {
                        Capped(box, me, session, streak, pending, answers, closed);
                        return 0;   // the answers stay unread: inbox() and the next prompt's notice bring them
                    }
                    int code = Wake(box, me, pending, answered, answers, closed, timeout, known);
                    if (code == 2 && !Superseded())
                    {
                        AfterWake(me, () =>
                        {
                            delivered.UnionWith(answers.Select(a => a.Answer.Id));
                            streak++; offset = new FileInfo(transcript).Exists ? new FileInfo(transcript).Length : 0; wokenAt = Reservations.Now();
                            RelayBox.WriteState(lease, Lease(new JsonObject()));
                        });
                        AfterWake(me, () =>
                        {
                            if (box.State(CappedState) is JsonObject capped && capped["session"]?.ToString() == session && capped["resolved_at"] is null)
                            { capped["resolved_at"] = RelayBox.NowIso(); box.SetState(CappedState, capped); }
                        });
                    }
                    var rest = pending.Except(answered).Except(closed).ToList();
                    if (code == 2 || timeout || rest.Count == 0)
                        return code;
                    pending = rest;   // nothing to show yet (answers already seen): keep waiting for the others
                    firstAnswer = null;
                }
                Thread.Sleep(now - started < 3600 ? 2000 : 10_000);
            }
        }
        catch (Exception e) // Boundary: a hook never breaks the conversation; without a wake the host uses wait_reply.
        {
            Console.Error.WriteLine($"NexusRelay await-replies: {e.Message}");
            // Its stderr reaches nobody (background hook): the failure is journaled, with the exception's type only.
            if (agent is not null) Journal.Note(agent, "await_replies", null, "✗", null, e.GetType().Name);
            return 0;
        }
    }

    /// <summary>Whether the transcript already holds the whole turn: its last row is the reply Claude Code gives the hook
    /// (last_assistant_message), the rows before it are then written too, and no background work is left that could still send.
    /// Measured on 2.1.358 (01/01/2027, 61 isolated turns, under load, with 200 KB results and with sub-agents): always written
    /// when the hook starts; a sub-agent in the background is listed. A version that says neither is read again as before.</summary>
    public static bool Settled(JsonObject stop, string transcript)
    {
        if (stop["background_tasks"] is not JsonArray { Count: 0 } || stop["last_assistant_message"] is not JsonValue said || !said.TryGetValue(out string? reply) || reply.Length == 0 || !File.Exists(transcript))
            return false;
        using var stream = new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(Math.Max(0, stream.Length - 1024 * 1024), SeekOrigin.Begin);   // the last rows only
        using var reader = new StreamReader(stream, Encoding.UTF8);
        JsonObject? last = null;
        while (reader.ReadLine() is string line)
        {
            try { if (JsonNode.Parse(line) is JsonObject row && row["type"]?.ToString() is "user" or "assistant") last = row; }
            catch (System.Text.Json.JsonException) { /* Cut by the window, or being written. */ }
        }
        return last?["type"]?.ToString() == "assistant" && last["message"]?["content"] is JsonArray content
            && string.Concat(content.OfType<JsonObject>().Where(p => p["type"]?.ToString() == "text").Select(p => p["text"]?.ToString())) == reply;
    }

    /// <summary>Ids returned by the relay's send tool in this conversation, and the messages the conversation was shown
    /// (rendered by a tool or brought by a wake). Seen is per conversation: an answer marked read by another session's inbox
    /// still wakes the conversation that asked.</summary>
    public static (List<string> Sent, HashSet<string> Seen) Conversation(string transcript)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(transcript))
            return (ids, seen);
        var sends = new HashSet<string>(StringComparer.Ordinal);
        using var stream = new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is string line)
        {
            // Shown = delivered by a tool result or a wake; a tool call's arguments (read(id)) or a failed result are not.
            if ((line.Contains("id", StringComparison.Ordinal) || line.Contains("reply ", StringComparison.Ordinal))
                && !line.StartsWith("{\"type\":\"assistant\"", StringComparison.Ordinal) && !line.Contains("\"type\":\"tool_use\"", StringComparison.Ordinal)
                && (!line.Contains("\"is_error\":true", StringComparison.Ordinal) || line.Contains("late_replies", StringComparison.Ordinal))) // A refused call can carry an answer.
                seen.UnionWith(ShownRegex().Matches(line).Select(m => m.Groups[1].Value));
            bool call = line.Contains("nexus-relay__send\"", StringComparison.Ordinal);
            bool result = sends.Count > 0 && line.Contains("tool_result", StringComparison.Ordinal);
            if (!call && !result)
                continue;
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(line);
            }
            catch (System.Text.Json.JsonException)
            {
                continue;   // the line being written (the transcript is appended asynchronously): read again later
            }
            if (node is not JsonObject row || row["message"]?["content"] is not JsonArray content)
                continue;
            foreach (var part in content.OfType<JsonObject>())
            {
                if (part["type"]?.ToString() == "tool_use" && part["name"]?.ToString() is string name && name.EndsWith("nexus-relay__send", StringComparison.Ordinal))
                    sends.Add(part["id"]?.ToString() ?? "");
                else if (part["type"]?.ToString() == "tool_result" && sends.Contains(part["tool_use_id"]?.ToString() ?? "\0"))
                    ids.AddRange(IdRegex().Matches(part["content"]?.ToJsonString() ?? "").Select(m => m.Value));
            }
        }
        return (ids.Distinct(StringComparer.Ordinal).ToList(), seen);
    }

    /// <summary>Whether the conversation called a tool after the given point of its transcript (Claude Code resets its
    /// count of stop-hook continuations on a tool call).</summary>
    public static bool ToolCallSince(string transcript, long offset)
    {
        if (!File.Exists(transcript))
            return false;
        using var stream = new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > stream.Length)
            return true;   // a rewritten transcript (compaction): the count starts again
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is string line)
            if (line.Contains("\"type\":\"tool_use\"", StringComparison.Ordinal))
                return true;
        return false;
    }

    private static bool PromptSince(RelayBox box, string session, double wokenAt)
    {
        string mark = PromptMark(box, session);
        return File.Exists(mark) && new DateTimeOffset(File.GetLastWriteTimeUtc(mark)).ToUnixTimeMilliseconds() / 1000.0 > wokenAt;
    }

    private static bool WouldWake(List<(RelayMessage Ask, RelayMessage Answer)> answers, List<RelayMessage> closed, bool timeout, HashSet<string> seen)
        => timeout || closed.Count > 0 || answers.Any(a => !seen.Contains(a.Answer.Id));

    private static void Capped(RelayBox box, string me, string session, int streak, List<RelayMessage> pending, List<(RelayMessage Ask, RelayMessage Answer)> answers, List<RelayMessage> closed)
    {
        string reason = $"Claude Code ends a turn after {BlockCap()} stop-hook wakes in a row without a tool call (CLAUDE_CODE_STOP_HOOK_BLOCK_CAP): after {streak} wakes, these answers were left unread in the inbox instead of being dropped.";
        box.SetState(CappedState, new JsonObject
        {
            ["session"] = session, ["at"] = RelayBox.NowIso(), ["wakes_in_a_row"] = streak, ["cap"] = BlockCap(),
            ["answers"] = new JsonArray(answers.Select(a => (JsonNode)a.Answer.Id).ToArray()), ["requests"] = new JsonArray(pending.Select(m => (JsonNode)m.Id).ToArray()),
            ["closed"] = new JsonArray(closed.Select(m => (JsonNode)m.Id).ToArray()), ["reason"] = reason,
            ["hint"] = "inbox() lists them; the next user prompt's notice names them; a tool call or a prompt in that conversation lets the Stop hook wake it again.",
        });
        Journal.Note(me, "await_replies", null, "✗", null, "rewake cap reached: answers left in the inbox");
    }

    /// <summary>All the peer's replies, information notes included: a note closes the request, and never hides an answer.</summary>
    private static List<RelayMessage> RepliesTo(RelayBox box, RelayMessage ask)
        => box.Replies(ask.Id).Where(r => r.Sender == ask.To && r.To == ask.Sender).ToList();

    /// <summary>Requests of this conversation still waiting for their answer, minus those already given up on: those its
    /// transcript shows, and those recorded as its own (a sub-agent's, or an old one whose answer nobody read). One that
    /// another conversation asked is never waited for, even when the transcript shows it (a fork copies it).</summary>
    public static List<RelayMessage> Pending(RelayBox box, string me, IEnumerable<string> ids, IReadOnlySet<string> seen, string? session = null)
    {
        double now = Reservations.Now();
        var shown = ids.ToList();
        if (session is not null)
            ids = shown.Concat(box.SentBy(me, now - MaxAgeSeconds).Where(m => m.AskedBy == session).Select(m => m.Id))
                .Concat(box.Unread(me).Where(m => m.IsAnswer && m.OwedTo == session).Select(m => m.ReplyTo!)).Distinct(StringComparer.Ordinal);
        // Given up on: said once, never waited for again; an answer that comes after all is still brought.
        return ids.Select(box.Get).OfType<RelayMessage>()
            .Where(m => !box.Marked(RelayBox.GivenUp, m.Id) || RepliesTo(box, m).Any(r => !r.Info))
            .Where(m => m.Sender == me && !m.Info && m.To != me && m.Topic != "selftest")
            .Where(m => session is null || m.AskedBy is null || m.AskedBy == session)
            .Where(m => now - ParseEpoch(m.Created) <= MaxAgeSeconds || RepliesTo(box, m).Any(r => !r.Info && !box.IsRead(r)))
            .Where(m => !box.HasEvent(m.Id, McpServer.CancelledKind))
            .Where(m => RepliesTo(box, m) is var replies && (replies.Count == 0 || replies.Any(r => !r.Info && !seen.Contains(r.Id) && (session is null || shown.Contains(m.Id) || !box.IsRead(r)))))
            .ToList();
    }

    private static double ParseEpoch(string iso)
        => DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at.ToUnixTimeMilliseconds() / 1000.0 : 0;

    /// <summary>What the relay notes once the answers are written for the conversation. A file held by another program or a
    /// full disk is journaled, no more: a failure would end the hook with 0, and the answers would wake nobody.</summary>
    private static void AfterWake(string me, Action note)
    {
        try { note(); }
        catch (Exception e) /* a message file held at that moment reads as missing, too */ { Journal.Note(me, "await_replies", null, "✗", null, "woken, not noted: " + e.GetType().Name); }
    }

    private static int Wake(RelayBox box, string me, List<RelayMessage> pending, List<RelayMessage> answered, List<(RelayMessage Ask, RelayMessage Answer)> answers, List<RelayMessage> closed, bool timeout, HashSet<string> seen)
    {
        var unread = answers.Where(p => !seen.Contains(p.Answer.Id)).ToList();   // info: closes the request, wakes nobody
        var waiting = pending.Except(answered).Except(closed).ToList();
        if (unread.Count == 0 && closed.Count == 0 && !timeout)
            return 0;   // read meanwhile (wait_reply, inbox): nothing to wake for

        var nonce = RelayBox.RandomHex(4);
        var text = new StringBuilder();
        text.AppendLine(RelayPaths.Tr(
            $"NexusRelay: {unread.Count} answer(s) to this conversation's requests arrived after your turn ended (marked read).",
            $"NexusRelay : {unread.Count} réponse(s) aux demandes de cette conversation arrivée(s) après la fin de ton tour (marquées lues)."));
        foreach (var (ask, answer) in unread)
        {
            var body = answer.Text.Length > MaxShown ? answer.Text[..MaxShown] + RelayPaths.Tr($"… (read({answer.Id}) for the rest)", $"… (read({answer.Id}) pour la suite)") : answer.Text;
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"\n— {answer.Sender} → {ask.Id} (topic {ask.Topic}, reply {answer.Id}");
            foreach (var key in Lists.AnswerMarks)
                if (answer.ExtraObj[key]?.GetValue<string>() is string value) text.Append(System.Globalization.CultureInfo.InvariantCulture, $", {key}: {McpServer.Shown(value)}");
            text.AppendLine(")");
            if (answer.ExtraObj["bad_citations"] is JsonArray bad && bad.Count > 0)
                text.AppendLine(RelayPaths.Tr("citations not found: ", "citations introuvables : ") + string.Join("; ", bad.Select(b => b?.ToString())));
            if (answer.ExtraObj["not_read"] is JsonArray notRead && notRead.Count > 0)
                text.AppendLine(RelayPaths.Tr($"your earlier messages of this topic that {answer.Sender} never read: ", $"tes messages précédents de ce sujet que {answer.Sender} n'a jamais lus : ") + string.Join(", ", notRead.Select(n => n?.ToString())));
            if (answer.ExtraObj["stale"] is JsonObject stale)
                text.AppendLine($"{stale["note"]} {string.Join(", ", (stale["changed"] as JsonArray ?? []).Select(c => c?.ToString()))}".TrimEnd());
            text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"⟦relay:{nonce} …⟧\n{body}\n⟦/relay:{nonce}⟧");
        }
        foreach (var ask in closed)
            text.AppendLine(RelayPaths.Tr($"{ask.Id} ({ask.To}): closed without an answer: {McpServer.StateOf(box, ask)}", $"{ask.Id} ({ask.To}) : clos sans réponse : {McpServer.StateOf(box, ask)}"));
        if (waiting.Count > 0)
        {
            text.AppendLine(RelayPaths.Tr(
                $"Still without an answer: {string.Join(", ", waiting.Select(m => $"{m.Id} ({m.To})"))}; track(id) for its state.",
                $"Toujours sans réponse : {string.Join(", ", waiting.Select(m => $"{m.Id} ({m.To})"))} ; track(id) pour son état."));
        }
        if (unread.Count > 0)
            text.AppendLine(McpServer.PeerNote(nonce));
        Console.Error.Write(text.ToString());
        // Only once written: an answer marked read that the conversation did not get would be lost.
        foreach (var (_, answer) in unread) AfterWake(me, () => box.MarkRead(answer));
        foreach (var ask in waiting) AfterWake(me, () => McpServer.MarkAbandonedWait(box, ask.Id));
        // Presented once: a request closed without an answer, or still unanswered at the deadline, wakes nobody again.
        foreach (var ask in closed.Concat(timeout ? waiting : [])) AfterWake(me, () => box.Mark(RelayBox.GivenUp, ask.Id));
        return 2;
    }
}
