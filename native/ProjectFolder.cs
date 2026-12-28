using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Tomlyn.Model;

namespace NexusRelay;

/// <summary>
/// The agent called wakes in the folder of the one who asks. A request carries that folder (<c>extra.folder</c>: its
/// <c>repo</c>, else the asking conversation's own folder, read from what its app says of it, never guessed), and each app
/// keeps one relay conversation per topic and folder. When an app cannot work in that folder, the message takes the
/// general room as any message without a folder, and both sides read why (<see cref="Note"/>): never refused, never held.
/// </summary>
public static class ProjectFolder
{
    /// <summary>The event of a message that could not be handled in its project.</summary>
    public const string Kind = "hors projet";
    public const string AntigravityFolders = "antigravity.google/workspace_paths", AntigravityConversation = "antigravity.google/root_conversation_id";

    /// <summary>What a folder adds to the general room's state names ("codex", "agy", "claude-session"); nothing without a folder.</summary>
    public static string Suffix(string? folder) => folder is null ? "" : "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(RelayBox.PlainPath(folder))))[..8];
    public static string Slot(string topic, string? folder) => folder is null ? topic : $"{topic} | {folder}";

    // --- Whose folder

    /// <summary>The folder of the conversation making this call, from what its app sends with it; null when it says nothing
    /// sure or when that folder is no project.</summary>
    public static string? OfAsker(RelayBox box, string agent, JsonNode? meta)
    {
        switch (agent)
        {
            case "claude": return Usable(ToolCaller.FolderOf(box, meta));
            case "codex":
                if ((meta as JsonObject)?["threadId"] is not JsonValue v || !v.TryGetValue(out string? thread)) return null;
                string? cwd = box.State("codex-owned")?["threads"]?[thread]?["workspace"]?.ToString();
                try { cwd ??= AppSessions.CodexChats().FirstOrDefault(c => c.Id == thread)?.Cwd; } catch (RelayError) { return null; }
                // A chat without a project works in a folder Codex made for it (Documents\Codex\<date>\<name>, seen on 26.1218).
                return Usable(cwd) is string folder && !Inside(folder, Path.Join(RelayPaths.UserHome(), "Documents", "Codex")) ? folder : null;
            case "antigravity":
                var paths = (meta as JsonObject)?[AntigravityFolders];
                return Usable(PathOf((paths is JsonArray list ? list.Count == 1 ? list[0] : null : paths)?.ToString()));
            default: return null;
        }
    }

    /// <summary>The folder Windows really opens (junctions and mapped drives resolved); null when it is not there.</summary>
    public static string? RealFolder(string path)
    {
        try { return Directory.Exists(path) ? Path.TrimEndingDirectorySeparator(InstallNative.PhysicalPath(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
    public static bool SameFolder(string? left, string? right)
    {
        try { return !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) && RelayBox.PlainPath(left) == RelayBox.PlainPath(right); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return false; }
    }
    /// <summary>The real folder when it can be a project: not a drive, a network share, the user profile, the relay's own
    /// folders nor a vault.</summary>
    public static string? Usable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || RealFolder(path) is not string real || real.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        if (SameFolder(Path.GetPathRoot(real), real) || SameFolder(RealFolder(RelayPaths.UserHome()), real) || Inside(real, RelayPaths.RelayHome())) return null;
        // The daemon gets the vaults from its environment; a hook reads them in the settings.
        var vaults = RelayBox.Vaults().Concat((RelaySettings.Load(RelaySettings.Files(Environment.GetEnvironmentVariable("NEXUS_RELAY_SOURCE_ROOT")))["vaults"] as JsonArray ?? []).Select(v => v?.ToString()).OfType<string>());
        return vaults.Any(vault => Inside(real, vault)) ? null : real;
    }
    private static bool Inside(string real, string folder)
        => RelayBox.PlainPath(RealFolder(folder) ?? folder) is var f && RelayBox.PlainPath(real) is var p && (p == f || p.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    private static string? PathOf(string? text)
        => text is not null && text.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(text[8..]).Replace('/', '\\') : text;

    // --- Where a message is handled

    /// <summary>The project folder a message is handled in now; null for the general room. A message once said to be outside
    /// its project stays there, so that no other conversation gets it too.</summary>
    public static string? Place(RelayBox box, RelayMessage message)
    {
        if (Meant(box, message) is not string folder) return null;
        if (Workspace(box, message, folder, out string? why) is not null) return folder;
        Leave(box, [message], why!);
        return null;
    }
    /// <summary>The same place read from the message alone, whether its agent can still work there or not: decides nothing.</summary>
    public static string? Meant(RelayBox box, RelayMessage message)
    {
        // An answer goes back to the conversation that asked (AnswerReturn); when nobody knows which one, to the general room.
        string? folder = message.ReplyTo is null ? message.ExtraObj["folder"]?.ToString() : null;
        return folder is null || Outside(box, message) is not null || message.Continuation is null && GeneralRoomIsThere(message.To, folder) ? null : folder;
    }
    /// <summary>Why the message is not handled in its project, as both sides read it; null when it is, or has none.</summary>
    public static string? Outside(RelayBox box, RelayMessage message)
        => message.ExtraObj["outside"]?.ToString() ?? box.Events(message.Id).FirstOrDefault(e => e["kind"]?.ToString() == Kind)?["reason"]?.ToString();
    public static void Leave(RelayBox box, IEnumerable<RelayMessage> messages, string why)
    {
        foreach (var message in messages.Where(m => !m.Info && Outside(box, m) is null)) box.Event(message.Id, Kind, new() { ["reason"] = why });
    }
    public static string Note(string folder, string en, string fr) => RelayPaths.Tr(
        $"Not in the project {folder}: {en} Handled in the general room.", $"Hors du projet {folder} : {fr} Traité dans le salon général.");

    /// <summary>The Codex workspace of the settings may be a real project: nothing more to do then.</summary>
    private static bool GeneralRoomIsThere(string agent, string folder) => agent == "codex" && SameFolder(folder, CodexSpace.Configured()["path"]!.ToString());

    /// <summary>What a <c>repo</c> that is no project (<see cref="Usable"/>) tells both sides.</summary>
    public static string Unusable(string repo) => Note(repo, "a drive, a network share, the user profile, the relay's own folder and a vault are not projects. Give the project's own folder.", "un disque, un partage réseau, le profil, le dossier du relais et un coffre ne sont pas des projets. Donner le dossier du projet.");

    /// <summary>Why this agent cannot work in this folder, from this PC's files only; null when it can.</summary>
    public static string? Refusal(RelayBox box, string agent, string folder)
        => GeneralRoomIsThere(agent, folder) ? null : RealFolder(folder) is null ? Note(folder, "this folder is no longer there. Send again from the right one.", "ce dossier n'existe plus. Renvoyer depuis le bon.")
        : agent switch { "codex" => CodexRefusal(folder), "antigravity" => AntigravityRefusal(box, folder), _ => ClaudeRefusal(box, folder) };

    // --- Codex: a folder the user trusted. Read, never granted.

    private static string CodexUntrusted(string folder) => Note(folder, "Codex does not trust this folder. Open it once in Codex and approve it.", "Codex n'a pas approuvé ce dossier. L'ouvrir une fois dans Codex et l'approuver.");
    private static string CodexUnreadable(string folder) => Note(folder, "Codex's settings cannot be read. Restart Codex, then send again.", "les réglages de Codex sont illisibles. Redémarrer Codex, puis renvoyer.");
    /// <summary>Codex refused to open a thread in a trusted folder (a required MCP server that does not start...), in its own words.</summary>
    public static string CodexDenied(string folder, string reason)
    {
        string said = reason.ReplaceLineEndings(" ").Trim().TrimEnd('.');
        if (said.Length > 200) said = said[..200] + "…";
        return Note(folder, $"Codex refused to open a chat there ({said}). Open this folder in Codex and fix what it reports.", $"Codex a refusé d'y ouvrir une conversation ({said}). Ouvrir ce dossier dans Codex et corriger ce qu'il signale.");
    }
    private static string? CodexRefusal(string folder) => CodexRefusal(folder, out _, out _);
    private static string? CodexRefusal(string folder, out string? parent, out bool undecided)
    {
        parent = null;
        undecided = false;
        string file = Path.Join(AppSessions.CodexHome, "config.toml");
        TomlTable? config = null;
        if (!AppTransport.Wait(() =>
        {
            try { config = File.Exists(file) ? Registration.ReadToml(File.ReadAllText(file)) : new(); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; } // Codex may be writing it.
        }, 0.3)) return CodexUnreadable(folder);
        var decisions = config!.TryGetValue("projects", out var listed) && listed is TomlTable projects
            ? projects.Select(p => (p.Key, (p.Value as TomlTable)?.TryGetValue("trust_level", out var level) == true ? level?.ToString() : null)) : [];
        var known = decisions.ToList();
        if (Trusts(known, folder)) return null;
        string? repository = GitRoot(folder, main: true);
        undecided = !known.Any(d => SameFolder(d.Key, repository));
        foreach (string at in Ancestors(folder))
        {
            var decision = known.FirstOrDefault(d => SameFolder(d.Key, at));
            if (decision.Key is null) continue;
            undecided = false;
            if (decision.Item2 == "trusted" && !SameFolder(at, folder)) parent = at;
            break;
        }
        return CodexUntrusted(folder);
    }
    /// <summary>The same question to the engine that is about to open the folder: <c>thread/start</c> in a folder without a
    /// decision could write the trust itself.</summary>
    public static string? CodexRefusal(CodexAppServer server, string folder, string? scope = null, string? requested = null)
    {
        JsonObject answer;
        try { answer = server.Request("config/read", new() { ["cwd"] = folder, ["includeLayers"] = true }); }
        catch (RelayError) when (server.Alive) { return CodexUnreadable(folder); }
        var known = (answer["config"]?["projects"] as JsonObject ?? []).Select(p => (p.Key, Level: (p.Value as JsonObject)?["trust_level"]?.ToString())).ToList();
        if (requested is not null && !SameFolder(requested, folder))
        {
            string? repository = GitRoot(requested, main: true);
            if (known.Any(d => d.Level != "trusted" && (SameFolder(d.Key, requested) || SameFolder(d.Key, repository))))
                return CodexUntrusted(requested);
        }
        if (scope is not null && !SameFolder(folder, scope))
        {
            string? nearest = Ancestors(scope).FirstOrDefault(at => known.Any(d => SameFolder(d.Key, at)));
            if (!SameFolder(nearest, folder)) return CodexUntrusted(scope);
        }
        return Trusts(known, folder) ? null : CodexUntrusted(folder);
    }
    /// <summary>The user's decision is kept for the folder itself, or for the main root of its Git repository.</summary>
    private static bool Trusts(IEnumerable<(string Folder, string? Level)> decisions, string folder)
    {
        var known = decisions.ToList();
        string? Decision(string? at) => at is null ? null : known.FirstOrDefault(d => SameFolder(d.Folder, at)).Level;
        return (Decision(folder) ?? Decision(GitRoot(folder, main: true))) == "trusted";
    }
    /// <summary>The root of the Git work tree holding the folder; with <paramref name="main"/>, a worktree's main repository.</summary>
    private static string? GitRoot(string folder, bool main = false)
    {
        for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
        {
            string git = Path.Join(at.FullName, ".git");
            if (Directory.Exists(git)) return at.FullName;
            if (!File.Exists(git)) continue;
            if (!main) return at.FullName;
            // "gitdir: <main>/.git/worktrees/<name>": Codex keeps the decision for the main repository.
            string text;
            try { text = File.ReadAllText(git).Trim(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return at.FullName; }
            int cut = text.Replace('\\', '/').IndexOf("/.git/worktrees/", StringComparison.Ordinal);
            return text.StartsWith("gitdir: ", StringComparison.Ordinal) && cut > 8 ? text[8..cut] : at.FullName;
        }
        return null;
    }

    // --- Antigravity: the user's project on that folder (~\.gemini\config\projects, read only).

    private static string? AntigravityRefusal(RelayBox box, string folder)
        => AppTransport.Truth(RelayRuntime.SidecarHealth(box, () => false)["alive"]) && box.State("sidecar")?["projects"] is null
            ? Note(folder, "Antigravity still runs the previous relay. Restart Antigravity.", "Antigravity utilise encore l'ancien relais. Redémarrer Antigravity.")
            : AntigravityProject(folder, out string? why) is null ? why : null;
    /// <summary>The only project holding the folder, or else its Git root; the relay's and other sidecars' own projects do not count.</summary>
    public static string? AntigravityProject(string folder, out string? refusal)
    {
        refusal = null;
        string projects = Path.Join(RelayPaths.GeminiHome(), "config", "projects");
        var known = (Directory.Exists(projects) ? Directory.EnumerateFiles(projects, "*.json") : []).Select(RelayBox.ReadJson).OfType<JsonObject>().Where(p => p["sidecar"] is null && p["id"] is JsonValue)
            .Select(p => (Id: p["id"]!.ToString(), Folders: ((p["projectResources"] as JsonObject)?["resources"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(r => PathOf(r["folderUri"]?.ToString() ?? (r["gitFolder"] as JsonObject)?["folderUri"]?.ToString())).OfType<string>().Select(f => RealFolder(f) ?? f).ToList())).ToList();
        foreach (string at in Ancestors(folder))
        {
            var holding = known.Where(p => p.Folders.Any(f => SameFolder(f, at))).ToList();
            if (holding.Count == 1) return holding[0].Id;
            if (holding.Count == 0) continue;
            refusal = Note(folder, "several Antigravity projects hold this folder. Keep only one.", "plusieurs projets Antigravity contiennent ce dossier. N'en garder qu'un.");
            return null;
        }
        refusal = Note(folder, "no Antigravity project holds this folder. Create one on it in Antigravity.", "aucun projet Antigravity ne contient ce dossier. En créer un dessus dans Antigravity.");
        return null;
    }
    public static string AntigravityDenied(string folder, string code) => Note(folder,
        $"Antigravity refused a conversation in this project ({code}). Update Antigravity.", $"Antigravity a refusé une conversation dans ce projet ({code}). Mettre Antigravity à jour.");

    // Keep the requested folder as the topic key and project_root, even when the app must open its parent.
    internal static IEnumerable<string> Ancestors(string folder)
    {
        string? root = GitRoot(folder);
        for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
        {
            if (!SameFolder(at.FullName, Usable(at.FullName))) yield break;
            yield return at.FullName;
            if (SameFolder(at.FullName, root)) yield break;
        }
    }

    internal static string? Workspace(RelayBox box, RelayMessage message, string folder, out string? refusal, bool preferTarget = false)
    {
        refusal = null;
        if (!SameFolder(folder, Usable(folder))) { refusal = Unusable(folder); return null; }
        if (message.ContextFolder is string context && !SameFolder(context, folder))
        {
            bool ancestor = message.To == "codex" && Inside(folder, context);
            if (preferTarget || ancestor)
            {
                var direct = message with { Extra = new() { ["folder"] = folder } };
                string? target = Workspace(box, direct, folder, out refusal);
                if (target is not null || ancestor) return target;
            }
            if (message.To == "codex" && CodexRefusal(folder, out string? parent, out bool undecided) is string denied && !undecided && parent is null)
            {
                refusal = denied;
                return null;
            }
            if (!SameFolder(context, Usable(context))) { refusal = Unusable(context); return null; }
            folder = context;
        }
        if (message.To == "codex")
        {
            refusal = CodexRefusal(folder, out string? parent, out _);
            if (parent is null) return refusal is null ? folder : null;
            refusal = null;
            return parent;
        }
        if (message.To == "claude")
        {
            if (Continuity.Claude(message, folder) is { } live) return live.Folder;
            foreach (string at in Ancestors(folder))
                if (box.State(ClaudeReopen.State + Suffix(at)) is not null && ClaudeRefusal(box, at) is null) return at;
        }
        refusal = Refusal(box, message.To, folder);
        return refusal is null ? folder : null;
    }

    // --- Claude: a session designated for a folder can also take its subfolders.

    private static readonly string[] Designations = ["relais ici", "relay here"];
    private static string? ClaudeRefusal(RelayBox box, string folder)
    {
        string? id = box.State(ClaudeReopen.State + Suffix(folder))?["id"]?.ToString();
        var open = id is null ? [] : ClaudeInbox.LiveFolders(id);
        if (id is null || open.Count > 0 && !open.Any(f => SameFolder(f, folder)))
            return Note(folder, "no Claude session serves the relay here. Open one in this folder, in Auto mode, and type: relay here.", "aucune session Claude ne sert au relais ici. En ouvrir une dans ce dossier, en mode Auto, et taper : relais ici.");
        return open.Count > 0 ? ClaudeInbox.Find(folder, id) is null ? ClaudeClosed(folder) : null : ClaudeReopen.Possible(box, folder) ? null : ClaudeClosed(folder);
    }
    public static string ClaudeRefused(string folder) => Note(folder, "its Claude session refused this follow-up.", "sa session Claude a refusé cette suite.");
    public static string ClaudeClosed(string folder) => Note(folder, "its Claude session is closed and cannot be reopened now. Open it once.", "sa session Claude est fermée et ne peut pas être rouverte maintenant. L'ouvrir une fois.");

    /// <summary>
    /// The user's whole prompt is "relay here": this session receives the relay's messages for its folder. Returns what to
    /// tell the user, null for any other prompt. A message from another session comes wrapped by its sender, so it is never
    /// that whole prompt; nothing in the hook's input tells a prompt a local program wrote to the session unwrapped.
    /// </summary>
    public static string? Designate(RelayBox box, JsonObject prompt)
    {
        if (prompt["hook_event_name"]?.ToString() != "UserPromptSubmit" || !Designations.Contains(prompt["prompt"]?.ToString().Trim().TrimEnd('.'), StringComparer.OrdinalIgnoreCase)) return null;
        if (Usable(Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR")) is not string folder)
            return RelayPaths.Tr("This folder cannot serve as a project for the relay.", "Ce dossier ne peut pas servir de projet au relais.");
        if (prompt["permission_mode"]?.ToString() == "bypassPermissions")
            return RelayPaths.Tr("Not recorded: a session in Bypass holds the relay's messages. Switch it to Auto, then type again: relay here", "Rien d'enregistré : une session en Bypass retient les messages du relais. La passer en Auto, puis retaper : relais ici");
        if (ClaudeInbox.HostSession(prompt["session_id"]?.ToString(), folder) is not string id)
            return RelayPaths.Tr("Not recorded: the relay can only use a session of the Claude app opened in this folder (not in a worktree nor a terminal).", "Rien d'enregistré : le relais ne peut utiliser qu'une session de l'appli Claude ouverte dans ce dossier (ni worktree, ni terminal).");
        box.SetState(ClaudeReopen.State + Suffix(folder), new() { ["id"] = id, ["folder"] = folder, ["failures"] = 0, ["seen_at"] = RelayBox.NowIso() });
        return RelayPaths.Tr($"This session now receives the relay's messages for {folder}.", $"Cette session reçoit désormais les messages du relais pour {folder}.");
    }
}
