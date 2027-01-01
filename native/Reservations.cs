using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexusRelay;

public static partial class Reservations
{
    public const int MaxPaths = 32;
    public const int TtlMin = 1;
    public const int TtlMax = 24 * 60;
    public const double KeepEndedSeconds = 24 * 3600;
    /// <summary>Where ended edit leases go: which agent and conversation edited which file, and when.</summary>
    public const string EndedFolder = "ended";
    public const string AutoReason = "modification en cours (réservation automatique)";

    private static readonly Lock SyncLock = new();
    private const string Blanks = " \t\r\n\f\v";

    public static double Now()
        => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    public static string Iso(double epochSeconds)
        => DateTimeOffset.FromUnixTimeMilliseconds((long)(epochSeconds * 1000)).UtcDateTime
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static (string Drive, List<string> Parts, bool KeepExtended) Split(string rawPath)
    {
        var path = rawPath.TrimStart(Blanks.ToCharArray()).Replace('/', '\\');
        bool extended = path.StartsWith(@"\\?\", StringComparison.Ordinal);
        if (!extended)
            path = path.TrimEnd(Blanks.ToCharArray());

        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            path = @"\\" + path[8..];
        }
        else if (extended || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            path = path[4..];
        }

        if (path.Any(c => c < ' ') ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new RelayError(RelayPaths.Tr(
                $"reservation: absolute path expected ({rawPath})",
                $"réservation : chemin absolu attendu ({rawPath})"));
        }

        string drive;
        string rest;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // UNC path \\server\share\...
            var withoutPrefix = path[2..];
            var slash1 = withoutPrefix.IndexOf('\\');
            if (slash1 <= 0)
            {
                throw new RelayError(RelayPaths.Tr(
                    $"reservation: network path without server and share ({rawPath})",
                    $"réservation : chemin réseau sans serveur ni partage ({rawPath})"));
            }
            var afterServer = withoutPrefix[(slash1 + 1)..];
            var slash2 = afterServer.IndexOf('\\');
            var server = withoutPrefix[..slash1];
            var share = slash2 >= 0 ? afterServer[..slash2] : afterServer;
            if (string.IsNullOrEmpty(server.Trim('.', ' ')) || string.IsNullOrEmpty(share.Trim('.', ' ')))
            {
                throw new RelayError(RelayPaths.Tr(
                    $"reservation: network path without server and share ({rawPath})",
                    $"réservation : chemin réseau sans serveur ni partage ({rawPath})"));
            }
            drive = $@"\\{server}\{share}";
            rest = slash2 >= 0 ? afterServer[(slash2 + 1)..] : "";
        }
        else if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
        {
            drive = path[..2];
            rest = path[3..];
        }
        else
        {
            throw new RelayError(RelayPaths.Tr(
                $"reservation: absolute path expected ({rawPath})",
                $"réservation : chemin absolu attendu ({rawPath})"));
        }

        var rawParts = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var normalizedParts = new List<string>();
        foreach (var seg in rawParts.Where(s => s != "."))
        {
            if (seg == "..")
            {
                if (normalizedParts.Count > 0)
                    normalizedParts.RemoveAt(normalizedParts.Count - 1);
                continue;
            }
            normalizedParts.Add(seg);
        }

        bool keep = false;
        if (!extended)
        {
            for (int i = 0; i < normalizedParts.Count; i++)
            {
                normalizedParts[i] = normalizedParts[i].TrimEnd('.', ' ');
                if (string.IsNullOrEmpty(normalizedParts[i]))
                {
                    throw new RelayError(RelayPaths.Tr(
                        $"reservation: empty name in the path ({rawPath})",
                        $"réservation : nom vide dans le chemin ({rawPath})"));
                }
            }
        }
        else
        {
            keep = normalizedParts.Any(p => p != p.TrimEnd('.', ' '));
        }

        return (drive, normalizedParts, keep);
    }

    public static string Clean(string path)
    {
        var (drive, parts, keep) = Split(path);
        var body = drive + @"\" + string.Join(@"\", parts);
        if (!keep)
            return body;
        return body.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + body[2..]
            : @"\\?\" + body;
    }

    public static string Norm(string path)
        => Clean(path).ToLowerInvariant();

    private static List<string> Segments(string path)
    {
        var (drive, parts, _) = Split(path);
        var list = new List<string>(parts.Count + 1) { drive.ToLowerInvariant() };
        foreach (var p in parts)
            list.Add(p.ToLowerInvariant());
        return list;
    }

    private static bool HasWildcard(string segment)
        => segment.IndexOfAny(['*', '?']) >= 0; // Brackets are ordinary characters of a name (Next.js: app\[id]\page.tsx).

    private static bool WildcardMatch(string text, string pattern)
    {
        // Convert fnmatch pattern to regex
        var sb = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '*') sb.Append(".*");
            else if (c == '?') sb.Append('.');
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }
        sb.Append('$');
        try
        {
            return Regex.IsMatch(text, sb.ToString(), RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static bool Meet(string a, string b)
    {
        bool wa = HasWildcard(a);
        bool wb = HasWildcard(b);
        if (!wa && !wb)
            return a == b;
        if (!wa || !wb)
            return wb ? WildcardMatch(a, b) : WildcardMatch(b, a);

        int firstWildA = a.IndexOfAny(['*', '?']);
        int firstWildB = b.IndexOfAny(['*', '?']);
        var headA = firstWildA >= 0 ? a[..firstWildA] : a;
        var headB = firstWildB >= 0 ? b[..firstWildB] : b;

        int lastWildA = a.LastIndexOfAny(['*', '?']);
        int lastWildB = b.LastIndexOfAny(['*', '?']);
        var tailA = lastWildA >= 0 ? a[(lastWildA + 1)..] : a;
        var tailB = lastWildB >= 0 ? b[(lastWildB + 1)..] : b;

        return (headA.StartsWith(headB, StringComparison.Ordinal) || headB.StartsWith(headA, StringComparison.Ordinal)) &&
               (tailA.EndsWith(tailB, StringComparison.Ordinal) || tailB.EndsWith(tailA, StringComparison.Ordinal));
    }

    public static bool Overlap(string a, string b)
    {
        var sa = Segments(a);
        var sb = Segments(b);
        int count = Math.Min(sa.Count, sb.Count);
        for (int i = 0; i < count; i++)
        {
            var x = sa[i];
            var y = sb[i];
            if (x == "**" || y == "**")
                return true;
            if (!Meet(x, y))
                return false;
        }
        return true;
    }

    private static string Folder(RelayBox box) => Path.Join(box.Root, "reservations");

    private static FileLockHandle BetweenProcesses(RelayBox box, double waitSeconds = 10.0)
    {
        var folder = Folder(box);
        Directory.CreateDirectory(folder);
        var lockFile = Path.Join(folder, ".lock");
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var fs = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
                try
                {
                    fs.Lock(0, 1);
                    return new FileLockHandle(fs);
                }
                catch
                {
                    fs.Dispose();
                    throw;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (sw.Elapsed.TotalSeconds > waitSeconds)
                {
                    throw new RelayError(RelayPaths.Tr(
                        "reservations busy, try again",
                        "réservations occupées, réessayer"));
                }
                Thread.Sleep(25);
            }
        }
    }

    private sealed class FileLockHandle(FileStream stream) : IDisposable
    {
        public void Dispose()
        {
            try { stream.Unlock(0, 1); } catch (Exception e) when (e is IOException or ObjectDisposedException) { /* Already unlocked: closing the stream releases it anyway. */ }
            stream.Dispose();
        }
    }

    public static List<JsonObject> Active(RelayBox box, double? at = null)
    {
        double checkAt = at ?? Now();
        var folder = Folder(box);
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.json").OrderBy(Path.GetFileName, StringComparer.Ordinal).Select(p => RelayBox.ReadJson(p)).OfType<JsonObject>()
            .Where(r => r["released"] is null && (r["expires_at"]?.GetValue<double>() ?? 0.0) > checkAt)
            .Where(r => r["owner_pid"] is not JsonValue pv || !pv.TryGetValue<int>(out int pid) || RelayBox.PidAlive(pid))];
    }

    public static bool OtherHolder(JsonObject held, string agent, string? session)
    {
        var heldAgent = held["agent"]?.GetValue<string>() ?? "";
        if (heldAgent != agent)
            return true;
        var theirs = held["session"]?.GetValue<string>();
        return !string.IsNullOrEmpty(session) && !string.IsNullOrEmpty(theirs) && theirs != session;
    }

    /// <summary>A conversation's name as reservations store it (trimmed, 120 characters at most), or null.</summary>
    public static string? SessionKey(string? session)
        => string.IsNullOrWhiteSpace(session) ? null : session.Trim()[..Math.Min(120, session.Trim().Length)];

    /// <summary>What to do about a reservation held by another conversation of the same agent: that conversation cannot be
    /// asked through the relay, and may be over (a cleared or restarted conversation has a new id).</summary>
    public static string SameAgentHint(string? id) => RelayPaths.Tr(
        $"held by another conversation of yours: leave these files to it; only if that conversation is over, release(id=\"{id}\")",
        $"tenue par une autre de tes conversations : laisse-lui ces fichiers ; seulement si cette conversation est finie, release(id=\"{id}\")");

    /// <summary>What to do about a reservation whose conversation is closed but whose files hold work that is not committed.</summary>
    public static string EndedHint(string? id, bool sameAgent)
    {
        string release = sameAgent ? $"release(id=\"{id}\")" : $"release(id=\"{id}\", force=true)";
        return RelayPaths.Tr(
            $"that conversation is closed, but the reserved files are not all as in the last commit (or that cannot be checked): look at that work first, then {release}{(sameAgent ? "" : " on the user's request")}",
            $"cette conversation est fermée, mais les fichiers réservés ne sont pas tous identiques au dernier commit (ou c'est invérifiable) : regarde d'abord ce travail, puis {release}{(sameAgent ? "" : ", à la demande de l'utilisateur")}");
    }

    /// <summary>Whether the conversation that made this explicit reservation is over. Claude: it has no process left; only one
    /// seen in Claude Code's registry when it reserved can be missed there. Codex: it is archived, as the relay does with its own
    /// finished chats. Otherwise, and for Antigravity, the reservation keeps its duration.</summary>
    private static bool Ended(JsonObject held)
        => !IsAutomatic(held) && held["session"]?.ToString() is string session && held["agent"]?.ToString() switch
        {
            "claude" => AppTransport.Truth(held["registered"]) && ClaudeInbox.Open(session) == false,
            "codex" => CodexArchived(session),
            _ => false,
        };
    private static bool CodexArchived(string session)
    {
        try { return AppSessions.CodexChats().Any(c => c.Id == session && c.Archived); }
        catch (RelayError) { return false; } // Not readable: nothing says it is over.
    }

    /// <summary>What the checks of one conflict may take in all: the edit hooks are cut after 15 s, and the edit would pass.</summary>
    private const double EndedCheckSeconds = 4;

    /// <summary>Gives back the reservations a closed conversation forgot, when somebody needs their files and nothing of its work is
    /// left uncommitted there. Not at SessionEnd: the Claude app stops an idle conversation's process and starts it again later.
    /// Any doubt leaves the reservation as it is.</summary>
    private static void ReleaseEnded(RelayBox box, IEnumerable<JsonObject> reservations)
    {
        var clock = Stopwatch.StartNew();
        var changes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var held in reservations.Where(Ended))
        {
            try
            {
                if (!AsCommitted(held, clock, changes)) continue;
                string file = Path.Join(Folder(box), $"{held["id"]}.json");
                lock (SyncLock)
                {
                    using var _ = BetweenProcesses(box, Math.Max(0, EndedCheckSeconds - clock.Elapsed.TotalSeconds));
                    // Extended, released or its conversation open again meanwhile: left alone.
                    if (RelayBox.ReadJson(file) is not { } now || !JsonNode.DeepEquals(now, held) || !Ended(now)) continue;
                    now["released"] = Iso(Now()); now["released_by"] = "conversation-ended";
                    RelayBox.WriteState(file, now);
                }
            }
            catch (Exception e) when (e is RelayError or IOException or UnauthorizedAccessException) { /* Not checked: the reservation stands. */ }
        }
    }

    /// <summary>Whether every reserved path is in a Git repository and exactly as in its last commit: nothing modified, staged
    /// nor untracked there, and not itself ignored. Ignored files inside a reserved folder do not count: nearly every repository has
    /// some for good (builds, local settings). The whole state is read, then compared as Windows does: a Git path filter minds the case.</summary>
    private static bool AsCommitted(JsonObject held, Stopwatch clock, Dictionary<string, string?> changes)
    {
        string? Ask(string directory, params string[] args)
            => EndedCheckSeconds - clock.Elapsed.TotalSeconds is > 0 and var left ? Git(directory, (int)(left * 1000), ownRepository: true, args) : null;
        var paths = (held["paths"] as JsonArray)?.Select(p => p?.ToString() ?? "").ToList() ?? [];
        foreach (string path in paths)
        {
            if (path.Length == 0 || HasWildcard(path) || new FileInfo(path).LinkTarget is not null && !Directory.Exists(path)) return false;
            string? folder = path; string inside = "";
            while (folder is not null && !Directory.Exists(folder)) { inside = Path.Join(Path.GetFileName(folder), inside); folder = Path.GetDirectoryName(folder); }
            if (folder is null || Ask(folder, "rev-parse", "--show-toplevel", "--show-prefix")?.Split('\n') is not [var top, var prefix, ..]) return false;
            if (!changes.TryGetValue(top, out string? state))
            {
                // These two modes name a folder that holds only ignored files by itself, whatever pattern ignores them.
                changes[top] = state = Ask(top, "status", "--porcelain", "-z", "--no-renames", "--untracked-files=normal", "--ignored=traditional", "--ignore-submodules=none");
            }
            if (state is null) return false;
            string mine = @"R:\" + Path.Join(prefix, inside);
            bool Left(string line) => line.Length < 4 || Overlap(mine, @"R:\" + line[3..])
                && (!line.StartsWith("!!", StringComparison.Ordinal) || Segments(@"R:\" + line[3..]).Count <= Segments(mine).Count);
            if (state.Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(Left)) return false;
        }
        return paths.Count > 0;
    }

    public static string Holder(JsonObject record, string agent)
    {
        var recAgent = record["agent"]?.GetValue<string>() ?? "";
        bool same = recAgent == agent;
        return recAgent + (same ? RelayPaths.Tr(" (other conversation)", " (autre conversation)") : "");
    }

    private static List<(JsonObject Held, string Mine, string Theirs)> Conflicts(
        RelayBox box,
        string agent,
        IReadOnlyList<string> paths,
        bool exclusive,
        string? session = null)
    {
        var found = new List<(JsonObject, string, string)>();
        foreach (var held in Active(box))
        {
            bool heldExclusive = held["exclusive"]?.GetValue<bool>() ?? true;
            // An automatic lease is advisory: it never refuses an explicit reservation (the edit tools compare before writing).
            if (IsAutomatic(held) || !OtherHolder(held, agent, session) || !(exclusive || heldExclusive))
                continue;
            var theirPaths = (held["paths"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? [];
            foreach (var mine in paths)
            {
                foreach (var theirs in theirPaths.Where(t => Overlap(mine, t)))
                    found.Add((held, mine, theirs));
            }
        }
        return found;
    }

    public static JsonObject Reserve(
        RelayBox box,
        string agent,
        IReadOnlyList<string> paths,
        string reason,
        int ttlMin = 60,
        bool exclusive = true,
        string? session = null,
        bool automatic = false,
        string? tool = null,
        int? ownerPid = null)
    {
        agent = RelayPaths.NormalizeParty(agent);
        if (paths is null || paths.Count == 0 || paths.Count > MaxPaths)
        {
            throw new RelayError(RelayPaths.Tr(
                $"reservation: 1 to {MaxPaths} paths",
                $"réservation : de 1 à {MaxPaths} chemins"));
        }
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new RelayError(RelayPaths.Tr(
                "reservation: say why (reason)",
                "réservation : dis pourquoi (reason)"));
        }
        if (ttlMin < TtlMin || ttlMin > TtlMax)
        {
            throw new RelayError(RelayPaths.Tr(
                $"reservation: ttl_min from {TtlMin} to {TtlMax}",
                $"réservation : ttl_min de {TtlMin} à {TtlMax}"));
        }

        var dedup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in paths)
        {
            dedup[Norm(p)] = Clean(p);
        }
        var wanted = dedup.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList();
        session = SessionKey(session);
        ReleaseEnded(box, Conflicts(box, agent, wanted, exclusive, session).Select(c => c.Held).Distinct());

        lock (SyncLock)
        {
            using var _ = BetweenProcesses(box);
            return ReserveLocked(box, agent, wanted, reason, ttlMin, exclusive, session, automatic, tool, ownerPid);
        }
    }

    private static JsonObject ReserveLocked(
        RelayBox box,
        string agent,
        List<string> wanted,
        string reason,
        int ttlMin,
        bool exclusive,
        string? session,
        bool automatic,
        string? tool,
        int? ownerPid)
    {
        var clash = Conflicts(box, agent, wanted, exclusive, session);
        if (clash.Count > 0)
        {
            var lines = clash.Take(5).Select(c =>
            {
                var exp = c.Held["expires"]?.GetValue<string>() ?? "";
                var rsn = PeerText.OfHolder(c.Held["reason"]?.GetValue<string>() ?? "", c.Held["agent"]?.GetValue<string>(), agent);
                return RelayPaths.Tr(
                    $"{c.Mine} overlaps {c.Theirs}, reserved by {Holder(c.Held, agent)} ({rsn}) until {exp}",
                    $"{c.Mine} recouvre {c.Theirs}, réservé par {Holder(c.Held, agent)} ({rsn}) jusqu'à {exp}")
                    + (Ended(c.Held) ? " — " + EndedHint(c.Held["id"]?.GetValue<string>(), c.Held["agent"]?.GetValue<string>() == agent)
                        : c.Held["agent"]?.GetValue<string>() == agent ? " — " + SameAgentHint(c.Held["id"]?.GetValue<string>()) : "");
            });
            var sep = RelayPaths.Tr("; ", " ; ");
            throw new RelayError(RelayPaths.Tr("reservation refused: ", "réservation refusée : ") + string.Join(sep, lines));
        }

        double at = Now();
        var key = wanted.Select(Norm).ToList();
        var trimmedReason = reason.Trim();
        trimmedReason = trimmedReason[..Math.Min(300, trimmedReason.Length)];
        // Without a conversation to tell them apart, two explicit reservations of the same files are one only when they
        // give the same reason: another conversation's reservation is never taken over and renamed.
        JsonObject? same = Active(box, at)
            .Where(r => r["agent"]?.GetValue<string>() == agent
                && (r["session"]?.GetValue<string>() ?? null) == session
                && (r["automatic"]?.GetValue<bool>() ?? false) == automatic
                && ((r["reason"]?.GetValue<string>() ?? "") == AutoReason) == (reason == AutoReason)
                && (automatic || session is not null || r["reason"]?.GetValue<string>() == trimmedReason))
            .FirstOrDefault(r => ((r["paths"] as JsonArray)?.Select(x => Norm(x!.GetValue<string>())).OrderBy(x => x, StringComparer.Ordinal).ToList() ?? []).SequenceEqual(key, StringComparer.Ordinal));

        var id = same?["id"]?.GetValue<string>()
            ?? $"{DateTimeOffset.FromUnixTimeSeconds((long)at).UtcDateTime.ToString("yyyyMMddTHHmmss", CultureInfo.InvariantCulture)}-{RelayBox.RandomHex(3)}";
        var created = same?["created"]?.GetValue<string>() ?? Iso(at);
        double expiresAt = at + ttlMin * 60.0;

        var record = same is not null ? (JsonObject)same.DeepClone() : new JsonObject();
        record["id"] = id;
        record["agent"] = agent;
        if (session is not null)
            record["session"] = session;
        var pathsArray = new JsonArray();
        foreach (var w in wanted)
            pathsArray.Add((JsonNode?)w);
        record["paths"] = pathsArray;
        record["reason"] = trimmedReason;
        record["exclusive"] = exclusive;
        record["created"] = created;
        record["expires"] = Iso(expiresAt);
        record["expires_at"] = expiresAt;
        if (ownerPid is not null)
            record["owner_pid"] = ownerPid.Value;
        if (!automatic && agent == "claude" && session is not null && ClaudeInbox.Open(session) == true)
            record["registered"] = true; // What lets its absence from the registry mean, later, that the conversation is closed.
        else
            record.Remove("registered");

        if (automatic)
        {
            record["automatic"] = true;
            var pendingTools = new SortedSet<string>(StringComparer.Ordinal);
            if (same?["pending_tools"] is JsonArray existingPending)
            {
                foreach (var s in existingPending.Select(pt => pt?.GetValue<string>()).OfType<string>().Where(s => s.Length > 0))
                    pendingTools.Add(s);
            }
            if (!string.IsNullOrEmpty(tool))
                pendingTools.Add(tool);
            var pendingArr = new JsonArray();
            foreach (var pt in pendingTools)
                pendingArr.Add((JsonNode?)pt);
            record["pending_tools"] = pendingArr;
            if (string.IsNullOrEmpty(tool))
                record["pending_unknown"] = true;
        }

        RelayBox.WriteState(Path.Join(Folder(box), $"{id}.json"), record);
        Purge(box, at);
        return record;
    }

    private static void Purge(RelayBox box, double at)
    {
        var folder = Folder(box);
        if (!Directory.Exists(folder))
            return;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            var record = RelayBox.ReadJson(path);
            if (record is null)
                continue;
            double ended = record["expires_at"]?.GetValue<double>() ?? 0.0;
            if (record["released"] is not null)
            {
                try
                {
                    var mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds();
                    ended = Math.Min(ended, mtime);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
            }
            if (ended > 0 && (at - ended) > KeepEndedSeconds)
            {
                try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Purged on a later pass. */ }
            }
        }
    }

    /// <summary>Ends a reservation by its id, or without an id every one of this conversation. A caller whose conversation
    /// is unknown may end its only reservation that way, never several: they may belong to different conversations.</summary>
    public static List<string> Release(RelayBox box, string agent, string? reservation = null, bool force = false, string? session = null)
    {
        agent = RelayPaths.NormalizeParty(agent);
        // force: the host takes over, on the user's request, an absent agent's reservation; traced, files untouched.
        if (force && (string.IsNullOrEmpty(reservation) || RelayPaths.RelayHost() is var host && host != agent && host != "all"))
            throw new RelayError(RelayPaths.Tr("release force: host only, with the reservation id", "release force : réservé à l'hôte, avec l'id de la réservation"));
        lock (SyncLock)
        {
            using var _ = BetweenProcesses(box);
            return ReleaseLocked(box, agent, reservation, force, SessionKey(session));
        }
    }

    /// <summary>Several explicit reservations that name no conversation may be different conversations': never ended together.</summary>
    private static void RefuseMixed(string agent, IEnumerable<JsonObject> held)
    {
        var explicitOnes = held.Where(r => !IsAutomatic(r)).ToList();
        if (explicitOnes.Count < 2) return;
        string listed = string.Join(" ; ", explicitOnes.Select(r => $"{r["id"]} ({r["reason"]})"));
        throw new RelayError(RelayPaths.Tr(
            $"release: {explicitOnes.Count} reservations of {agent} do not say which conversation made them; release yours by its id: {listed}",
            $"release : {explicitOnes.Count} réservations de {agent} ne disent pas quelle conversation les a prises ; libère la tienne par son id : {listed}"));
    }

    private static List<string> ReleaseLocked(RelayBox box, string agent, string? reservation, bool force = false, string? session = null)
    {
        var held = Active(box);
        if (!string.IsNullOrEmpty(reservation))
        {
            var target = held.FirstOrDefault(r => r["id"]?.GetValue<string>() == reservation);
            if (target is null)
            {
                throw new RelayError(RelayPaths.Tr(
                    $"reservation {reservation} not found or already ended",
                    $"réservation {reservation} introuvable ou déjà finie"));
            }
            var targetAgent = target["agent"]?.GetValue<string>() ?? "";
            if (force && targetAgent != agent)
            {
                var taken = (JsonObject)target.DeepClone();
                taken["released"] = Iso(Now());
                taken["released_by"] = agent;
                RelayBox.WriteState(Path.Join(Folder(box), $"{reservation}.json"), taken);
                return [reservation];
            }
            if (targetAgent != agent)
            {
                throw new RelayError(RelayPaths.Tr(
                    $"reservation {reservation}: not yours ({targetAgent})",
                    $"réservation {reservation} : pas à toi ({targetAgent})"));
            }
            held = [target];
        }
        else
        {
            held = held.Where(r => r["agent"]?.GetValue<string>() == agent && r["session"]?.GetValue<string>() == session && !(session is not null && IsAutomatic(r))).ToList();
            if (session is null) RefuseMixed(agent, held);
        }

        var done = new List<string>();
        foreach (var record in held.Where(r => r["agent"]?.GetValue<string>() == agent))
        {
            var id = record["id"]!.GetValue<string>();
            var clone = (JsonObject)record.DeepClone();
            clone["released"] = Iso(Now());
            RelayBox.WriteState(Path.Join(Folder(box), $"{id}.json"), clone);
            done.Add(id);
        }
        return done;
    }

    public static bool IsAutomatic(JsonObject record)
        => (record["automatic"]?.GetValue<bool>() ?? false) && record["reason"]?.GetValue<string>() == AutoReason;

    /// <summary>Another holder's explicit exclusive reservations covering these files: those refuse the edit or commit.
    /// One that a closed conversation forgot is given back first (<see cref="ReleaseEnded"/>).</summary>
    public static List<JsonObject> Blocking(string agent, IReadOnlyList<string> files, RelayBox? box = null, string? session = null)
    {
        box ??= new RelayBox();
        var hits = Holding(agent, files, box, session, automatic: false);
        var ended = hits.Where(h => h["ended"]!.GetValue<bool>()).Select(h => h["id"]!.ToString()).ToHashSet(StringComparer.Ordinal);
        if (ended.Count == 0) return hits;
        ReleaseEnded(box, Active(box).Where(r => ended.Contains(r["id"]?.ToString() ?? "")));
        return Holding(agent, files, box, session, automatic: false);
    }

    /// <summary>Another holder's automatic leases covering these files: an edit tool of theirs is running right now.
    /// Advisory only, never a refusal: every agent's edit tool compares the expected text before writing.</summary>
    public static List<JsonObject> Editing(string agent, IReadOnlyList<string> files, RelayBox? box = null, string? session = null)
        => Holding(agent, files, box, session, automatic: true);

    private static List<JsonObject> Holding(string agent, IReadOnlyList<string> files, RelayBox? box, string? session, bool automatic)
    {
        box ??= new RelayBox();
        agent = RelayPaths.NormalizeParty(agent);
        var list = new List<JsonObject>();
        foreach (var r in Active(box))
        {
            bool exclusive = r["exclusive"]?.GetValue<bool>() ?? true;
            if (!OtherHolder(r, agent, session) || IsAutomatic(r) != automatic || (!automatic && !exclusive))
                continue;
            var theirPaths = (r["paths"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? [];
            var hit = files.Where(f => theirPaths.Any(theirs => Overlap(theirs, Path.GetFullPath(f)))).ToList();
            bool ended = hit.Count > 0 && Ended(r);
            foreach (var f in hit)
            {
                list.Add(new JsonObject
                {
                    ["id"] = r["id"]?.GetValue<string>() ?? "",
                    ["same_agent"] = r["agent"]?.GetValue<string>() == agent,
                    ["agent"] = Holder(r, agent),
                    ["reason"] = r["reason"]?.GetValue<string>() ?? "",
                    ["expires"] = r["expires"]?.GetValue<string>() ?? "",
                    ["file"] = f,
                    ["ended"] = ended,
                });
            }
        }
        return list;
    }

    public static string? Git(string directory, params string[] args) => Git(directory, GitTimeoutMs, ownRepository: false, args);

    /// <param name="ownRepository">The repository of <paramref name="directory"/>, not the one a commit hook names in its variables.</param>
    private static string? Git(string directory, int timeoutMs, bool ownRepository, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            if (ownRepository)
                foreach (string name in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
                    psi.Environment.Remove(name);
            psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            psi.ArgumentList.Add("--literal-pathspecs");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.fsmonitor=false");
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(directory);
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;
            // Both streams are drained while waiting: a warning per unreadable folder fills the pipe and git would wait for ever.
            var output = proc.StandardOutput.ReadToEndAsync(); var error = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs)) { proc.Kill(entireProcessTree: true); return null; }
            if (!Task.WaitAll([output, error], timeoutMs) || proc.ExitCode != 0)
                return null;
            return output.Result;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }
    private const int GitTimeoutMs = 15_000; // As the hooks: a large repository with a cold disk cache takes several seconds.

    /// <summary>Ends a conversation's automatic leases: the one of a finished tool call (PostToolUse, success or failure,
    /// whatever the Git state of the file), or all of them at the end of its turn or session. A lease only says
    /// "an edit tool is running now"; once the tool has returned, nothing is left to signal.</summary>
    public static List<string> FinishEdits(
        string agent,
        string? session,
        string? tool = null,
        bool sessionEnded = false,
        RelayBox? box = null)
    {
        if (string.IsNullOrWhiteSpace(session) || (!sessionEnded && string.IsNullOrEmpty(tool)))
            return [];
        box ??= new RelayBox();
        agent = RelayPaths.NormalizeParty(agent);
        session = session.Trim()[..Math.Min(120, session.Trim().Length)];
        var ended = new List<string>();

        lock (SyncLock)
        {
            using var _ = BetweenProcesses(box);
            foreach (var record in Active(box))
            {
                if (record["agent"]?.GetValue<string>() != agent || record["session"]?.GetValue<string>() != session || !IsAutomatic(record))
                    continue;

                var pending = (record["pending_tools"] as JsonArray)?
                    .Select(x => x?.GetValue<string>() ?? "")
                    .Where(s => s.Length > 0)
                    .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
                if (!sessionEnded && (tool is null || !pending.Remove(tool)))
                    continue;

                var pendingArr = new JsonArray();
                foreach (var pt in pending.OrderBy(x => x, StringComparer.Ordinal))
                    pendingArr.Add((JsonNode?)pt);
                record["pending_tools"] = pendingArr;

                var id = record["id"]!.GetValue<string>();
                // Parallel calls on the same file share one lease: it ends with the last of them.
                if (sessionEnded || (pending.Count == 0 && !(record["pending_unknown"]?.GetValue<bool>() ?? false)))
                {
                    ended.Add(id);
                    record["released"] = Iso(Now()); record["released_by"] = sessionEnded ? "turn-end" : "tool-end";
                    // Set aside: who edited which file stays readable for a week, but hundreds of ended leases are no longer
                    // read again at each edit.
                    RelayBox.WriteState(Path.Join(Folder(box), EndedFolder, $"{id}.json"), record);
                    try { File.Delete(Path.Join(Folder(box), $"{id}.json")); continue; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Marked released in place instead. */ }
                }
                RelayBox.WriteState(Path.Join(Folder(box), $"{id}.json"), record);
            }
        }
        return ended;
    }

    /// <summary>After a commit (post-commit hook), ends this conversation's automatic leases left on the committed files
    /// by a tool whose completion event never came.</summary>
    public static List<string> ReleaseCommitted(string agent, IReadOnlyList<string> paths, string? session, RelayBox? box = null)
    {
        if (string.IsNullOrWhiteSpace(session)) return [];
        box ??= new RelayBox();
        agent = RelayPaths.NormalizeParty(agent);
        var committed = paths.Select(Norm).ToHashSet(StringComparer.Ordinal);
        lock (SyncLock)
        {
            using var owned = BetweenProcesses(box);
            var finished = Active(box).Where(r => r["agent"]?.ToString() == agent && r["session"]?.ToString() == session && IsAutomatic(r) &&
                (r["paths"] as JsonArray ?? []).All(p => p is not null && committed.Contains(Norm(p.ToString())))).Select(r => r["id"]!.GetValue<string>()).ToList();
            return finished.SelectMany(id => ReleaseLocked(box, agent, id)).ToList();
        }
    }

    /// <summary>The variables each AI gives its shells for the conversation's id, the first one set wins.</summary>
    private static readonly (string Agent, string[] Names)[] SessionVariables =
        [("claude", ["CLAUDE_CODE_SESSION_ID"]), ("codex", Lists.CodexThreadVariables), ("antigravity", ["ANTIGRAVITY_CONVERSATION_ID"])];

    public static string? SessionFromEnv(string agent)
    {
        string[] names = ["NEXUS_RELAY_SESSION", .. SessionVariables.FirstOrDefault(v => v.Agent == agent).Names ?? []];
        return names.Select(Environment.GetEnvironmentVariable).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
    }

    #region WhoAmI (Parent process tree inspection)

    // Blittable PROCESSENTRY32W (fixed name buffer): marshalled by LibraryImport without runtime marshalling code.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);

    private static unsafe Dictionary<int, (int ParentPid, string Exe)> ProcessTable()
    {
        var table = new Dictionary<int, (int, string)>();
        if (!OperatingSystem.IsWindows())
            return table;
        IntPtr snap = CreateToolhelp32Snapshot(0x2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return table;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    table[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, new string(entry.szExeFile).ToLowerInvariant());
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return table;
    }

    public static string WhoAmI()
    {
        var named = (Environment.GetEnvironmentVariable("NEXUS_RELAY_AGENT") ?? "").Trim();
        if (!string.IsNullOrEmpty(named))
            return RelayPaths.NormalizeParty(named);

        var table = ProcessTable();
        int pid = Environment.ProcessId;
        var seen = new HashSet<int>();
        while (table.TryGetValue(pid, out var info) && seen.Add(pid))
        {
            pid = info.ParentPid;
            var exe = info.Exe;
            if (exe.StartsWith("claude", StringComparison.Ordinal))
                return "claude";
            if (exe.StartsWith("codex", StringComparison.Ordinal))
                return "codex";
            if (exe.StartsWith("antigravity", StringComparison.Ordinal))
                return "antigravity";
        }
        return FromSessionVariables() ?? RelayPaths.NormalizeParty("user");
    }

    /// <summary>The AI whose conversation id this process inherited, for a parent chain cut before its app (npm started from Git
    /// Bash leaves a parent that is gone). Only an id counts: an agent without a conversation passes for all of its own. The ids
    /// of two AIs (one started from the other's shell) do not say which one acts: nobody, so every reservation holds.</summary>
    private static string? FromSessionVariables()
    {
        var found = SessionVariables.Where(v => v.Names.Any(n => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(n)))).Select(v => v.Agent).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    public static int? AncestorPid(string executable)
    {
        var table = ProcessTable();
        var visited = new HashSet<int>();
        int pid = Environment.ProcessId;
        while (table.TryGetValue(pid, out var info) && visited.Add(pid))
        {
            if (info.Exe.Equals(executable, StringComparison.OrdinalIgnoreCase)) return pid;
            pid = info.ParentPid;
        }
        return null;
    }

    #endregion
}
