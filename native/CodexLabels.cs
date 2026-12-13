using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>
/// The Codex interface labels the relay reads, in every language Codex ships (CodexLabels.json, written by
/// scripts/codex-labels.ps1 from the installed app). A label with a variable keeps it as <c>{name}</c>.
/// Until 1.18.0 only the French and English texts were known: with any other interface language the project's
/// "new chat" button was never found and a wake for a new topic timed out.
/// The table is a file beside the engine, never a resource inside it: the engines of 1.18.1 and 1.18.2, which
/// embedded it, were quarantined by Microsoft Defender (false positive). Without the file, or with one that cannot
/// be read, the French and English texts below still wake Codex.
/// </summary>
public static class CodexLabels
{
    public const string FileName = "CodexLabels.json";
    private static readonly string[] Keys = ["newChatIn", "newChat", "changeProject", "showSidebar", "hideSidebar", "archiveChat", "archive", "switchMode", "clearProject", "pinSidebar", "settingsBack", "openSettings", "openSettingsMenu"];
    private static readonly JsonObject Table = Load(Path.Join(AppContext.BaseDirectory, FileName));

    /// <summary>French and English only: what the relay knew until 1.18.0.</summary>
    public static JsonObject BuiltIn() => new()
    {
        ["newChatIn"] = new JsonArray("Démarrer un nouveau chat dans {name}", "Start new chat in {name}"),
        ["newChat"] = new JsonArray("Nouveau chat", "New chat"),
        ["changeProject"] = new JsonArray("Changer de projet : {name}", "Changer de projet : {name}", "Change project: {name}"),  // French: with or without a no-break space
        ["showSidebar"] = new JsonArray("Afficher la barre latérale", "Show sidebar"),
        ["hideSidebar"] = new JsonArray("Masquer la barre latérale", "Hide sidebar"),
        ["archiveChat"] = new JsonArray("Archiver le chat", "Archive chat"),
        ["archive"] = new JsonArray("Archiver", "Archive"),
        ["switchMode"] = new JsonArray("Changer de mode, mode actuel : {name}", "Switch mode, current mode: {name}"),
        ["clearProject"] = new JsonArray("Ne pas travailler dans un projet", "Don't work in a project"),
        ["pinSidebar"] = new JsonArray("Pin sidebar"),
        ["settingsBack"] = new JsonArray("Retour à l’application", "Back to app"),
        ["openSettings"] = new JsonArray("Paramètres", "Settings"),
        ["openSettingsMenu"] = new JsonArray("Paramètres…", "Settings…"),
    };

    /// <summary>The table of that file when it holds every label as a list of texts, else the built-in one.</summary>
    public static JsonObject Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject table
                && Keys.All(key => table[key] is JsonArray { Count: > 0 } texts && texts.All(text => text is JsonValue value && value.TryGetValue<string>(out _))))
                return table;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { /* built-in below */ }
        return BuiltIn();
    }
    /// <summary>Every translation of a label.</summary>
    public static string[] All(string key) => Table[key]!.AsArray().Select(text => text!.ToString()).ToArray();
    /// <summary>Every translation of a label that carries a name (a project, a mode).</summary>
    public static string[] For(string key, string name) => All(key).Select(text => text.Replace("{name}", name, StringComparison.Ordinal)).ToArray();
    /// <summary>The name a label carries, or null when the text is not that label in any language.</summary>
    public static string? Name(string key, string? label)
    {
        if (string.IsNullOrEmpty(label)) return null;
        string? name = null; int fixedLength = -1;
        foreach (var (before, after) in Parts(key))
        {
            // The most specific template wins: « X: "{name}" » over « X: {name} ».
            if (before.Length + after.Length <= fixedLength || label.Length <= before.Length + after.Length) continue;
            if (!label.StartsWith(before, StringComparison.Ordinal) || !label.EndsWith(after, StringComparison.Ordinal)) continue;
            name = label[before.Length..^after.Length]; fixedLength = before.Length + after.Length;
        }
        return name;
    }
    /// <summary>Every translation of a label, as a JavaScript array.</summary>
    public static string Js(string key) => System.Text.Json.JsonSerializer.Serialize(All(key), RelayJsonContext.Default.StringArray);
    /// <summary>JavaScript test of a text <c>s</c>: is it this label, in any language, with some name?</summary>
    public static string JsMatch(string key) =>
        "[" + string.Join(",", Parts(key).Select(part => $"[{AppTransport.Quote(part.Before)},{AppTransport.Quote(part.After)}]")) + "].some(([a,b])=>s.length>a.length+b.length&&s.startsWith(a)&&s.endsWith(b))";
    private static IEnumerable<(string Before, string After)> Parts(string key) =>
        All(key).Select(text => text.Split("{name}")).Where(parts => parts.Length == 2).Select(parts => (parts[0], parts[1]));
}
