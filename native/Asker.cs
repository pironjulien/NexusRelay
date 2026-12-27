using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

/// <summary>
/// Which conversation makes a call, hence which one an answer belongs to. <c>send</c> keeps it with the request
/// (<c>extra.asked_by</c>) and the answer carries it: only that conversation is given the answer, marks it read or holds back
/// its return. Codex sends its ids with every call (measured on 0.180.0-alpha.5.1: a sub-agent's <c>sessionId</c> is the
/// conversation it works for, a fork has its own); Claude's hook notes its session (<see cref="ToolCaller"/>); Antigravity
/// sends its root conversation (seen from the app on 27/12/2026; <c>status()</c> says whether it arrives).
/// </summary>
public static partial class Asker
{
    public const string Seen = "asker-ids";

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdShape();

    /// <summary>The calling conversation's ids, the one an answer returns to first; empty when its app says none.</summary>
    public static string[] Of(RelayBox box, string agent, JsonNode? meta)
    {
        string?[] ids = agent switch
        {
            "claude" => [ToolCaller.SessionOf(box, meta)],
            "codex" => [Text(meta, "sessionId"), Text(meta, "threadId")],
            "antigravity" => [Text(meta, ProjectFolder.AntigravityConversation) is string root && RelayPaths.IsConversationId(root) ? root : null],
            _ => [],
        };
        return [.. ids.OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    private static string? Text(JsonNode? meta, string key) => (meta as JsonObject)?[key] is JsonValue v && v.TryGetValue(out string? id) && IdShape().IsMatch(id) ? id : null;

    /// <summary>A sub-agent calls: it carries its conversation's id, and reads or waits for an answer by its id, but is handed none
    /// it did not name: the answer would end in its context, marked read, and the conversation would never get it. Antigravity
    /// says nothing of it.</summary>
    public static bool IsSubAgent(RelayBox box, string agent, JsonNode? meta) => agent switch
    {
        "claude" => ToolCaller.IsSubAgent(box, meta),
        "codex" => Text(meta, "threadId") is string thread && Text(meta, "sessionId") is string root && thread != root,
        _ => false,
    };

    /// <summary>Keeps for status() whether the app says which conversation calls: written only when that changes.</summary>
    public static void Remember(RelayBox box, string agent, bool arrives)
    {
        if (box.State($"{Seen}-{agent}")?["arrives"]?.GetValue<bool>() != arrives) box.SetState($"{Seen}-{agent}", new() { ["arrives"] = arrives, ["since"] = RelayBox.NowIso() });
    }

    /// <summary>Whether this conversation may be given the answer: it asked, the asker is unknown, or the asker is gone.</summary>
    public static bool MayTake(RelayBox box, RelayMessage message, IEnumerable<string> caller)
        => message.OwedTo is not string owner || caller.Contains(owner, StringComparer.Ordinal) || Gone(box, message);

    /// <summary>The conversation that asked was deleted: Codex or Antigravity said so when the answer was brought, or Claude Code
    /// no longer has its transcript. Without this, nobody could ever take the answer.</summary>
    public static bool Gone(RelayBox box, RelayMessage message)
    {
        if (message.OwedTo is not string owner) return false;
        if (message.To != "claude") return AppTransport.Truth(box.RingState(message.Id)?["gone"]);
        string projects = Path.Join(Path.GetDirectoryName(ClaudeInbox.SessionsDirectory()), "projects");
        return Directory.Exists(ClaudeInbox.SessionsDirectory()) && Directory.Exists(projects) && Reservations.Now() - (AppSessions.Epoch(message.Created) ?? 0) > 600
            && !Directory.EnumerateDirectories(projects).Any(p => File.Exists(Path.Join(p, owner + ".jsonl")));
    }
}
