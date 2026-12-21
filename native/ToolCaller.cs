using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

/// <summary>
/// Which conversation calls a reservation tool. MCP gives the server no conversation, so every reservation of Claude
/// looked like one holder's: 21/12/2026, four Claude conversations each held one, any of them could edit the others'
/// files, and a release() without an id ended all four. Claude's PreToolUse hook knows both the conversation and the call
/// (tool_use_id): it notes them here, and the server reads the note with the call id Claude Code sends in the request's
/// _meta ("claudecode/toolUseId"). The call itself is not modified (a hook's updatedInput can be denied in auto mode).
/// The _meta key is not documented: ClaudeFormatTests checks it against the installed Claude Code; without it, a
/// reservation simply names no conversation, as before.
/// </summary>
public static partial class ToolCaller
{
    public const string MetaKey = "claudecode/toolUseId";
    private const double KeepSeconds = 24 * 3600;

    [GeneratedRegex(@"(?:^|__)(?:reserve|release|file_reservation_paths|release_file_reservations)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReservationTool();
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex CallId();

    public static bool IsReservationTool(string? tool) => tool is not null && ReservationTool().IsMatch(tool);

    private static string Folder(RelayBox box) => Path.Join(box.Root, "tool-calls");

    /// <summary>The hook's note: this call comes from this conversation. Notes older than a day are removed.</summary>
    public static void Remember(RelayBox box, string? call, string? session)
    {
        if (call is null || !CallId().IsMatch(call) || Reservations.SessionKey(session) is not { } key) return;
        string folder = Folder(box);
        if (Directory.Exists(folder))
            foreach (string old in Directory.EnumerateFiles(folder).Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromSeconds(KeepSeconds)))
                try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Removed on a later call. */ }
        RelayBox.WriteState(Path.Join(folder, call + ".json"), new JsonObject { ["session"] = key, ["at"] = RelayBox.NowIso() });
    }

    /// <summary>The conversation of a tools/call request, when its hook noted it.</summary>
    public static string? SessionOf(RelayBox box, JsonNode? meta)
        => (meta as JsonObject)?[MetaKey] is JsonValue value && value.TryGetValue<string>(out var call) && CallId().IsMatch(call)
            ? RelayBox.ReadJson(Path.Join(Folder(box), call + ".json"))?["session"]?.ToString()
            : null;
}
