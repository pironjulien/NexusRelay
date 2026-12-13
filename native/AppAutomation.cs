using System.Text.Json.Nodes;

namespace NexusRelay;

public static partial class AppAutomation
{
    [System.Text.RegularExpressions.GeneratedRegex("read\\(id=\"([^\"]+)\"\\)")]
    private static partial System.Text.RegularExpressions.Regex WakeIds();
    /// <summary>A draft that is exactly a Relay wake text is Relay's own leftover (Enter that did not take), never Julien's.</summary>
    public static bool IsRelayDraft(string? draft)
    {
        if (string.IsNullOrWhiteSpace(draft)) return false;
        var ids = WakeIds().Matches(draft).Select(m => m.Groups[1].Value).ToList();
        return ids.Count > 0 && draft.Trim() == WakeText(ids).Trim();
    }
    private const string ClearComposer = "(()=>{const e=" + Composer + ";if(!e)return false;e.focus();document.execCommand('selectAll');document.execCommand('delete');return true})()";
    public const string Composer = "[...document.querySelectorAll('[contenteditable=true],textarea')].filter(e=>e.getClientRects().length).pop()";
    public const string ComposerText = "(()=>{const e=" + Composer + ";return e?(e.value??e.innerText):null})()";
    private const string View = "[...document.querySelectorAll('[aria-current=page]')].map(e=>(e.getAttribute('aria-label')||e.innerText).trim())";
    private const string Rows = """
        (()=>{const out=[];for(const r of document.querySelectorAll('[data-app-action-sidebar-thread-row]')){
        if(!r.getClientRects().length)continue;const key=Object.keys(r).find(k=>k.startsWith('__reactFiber'));
        let f=key?r[key]:null,id=null;for(let i=0;i<12&&f&&!id;i++){const p=f.memoizedProps||{};if(typeof p.conversationId==='string')id=p.conversationId;f=f.return;}
        if(id)out.push({row:r.getAttribute('data-app-action-sidebar-thread-id'),id,active:r.getAttribute('data-app-action-sidebar-thread-active')==='true',selected:r.getAttribute('data-app-action-sidebar-thread-selected')==='true'});}return out})()
        """;
    // Interface labels are matched in every language Codex ships (CodexLabels), never in French and English only.
    private static readonly string CurrentProject = "[...document.querySelectorAll('button,[role=button]')].filter(e=>e.getClientRects().length).map(e=>e.getAttribute('aria-label')||'').find(s=>" + CodexLabels.JsMatch("changeProject") + ")||''";
    private static readonly string ModeButton = "[...document.querySelectorAll('button[aria-haspopup=menu]')].find(e=>e.getClientRects().length&&(s=>/mode/i.test(s)||" + CodexLabels.JsMatch("switchMode") + ")(e.getAttribute('aria-label')||'')&&['ChatGPT','Codex'].includes((e.innerText||'').trim()))";
    /// <summary>The project named by the composer's project selector, "" when it names none.</summary>
    private static string ProjectName(string? selector) => CodexLabels.Name("changeProject", selector)?.Trim() ?? "";
    private static string? Selected(CdpPage page) => (page.Eval(Rows) as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r => AppTransport.Truth(r["active"]))?["id"]?.ToString();
    // Codex 26.10 shows a chat both under its project and in Chats: several rows are fine if they are the same chat.
    private static string ChatRow(string id) => $"(()=>{{const rows={Rows};const own=rows.filter(r=>r.id==={AppTransport.Quote(id)});if(!own.length||new Set(own.map(r=>r.row)).size!==1)return null;return [...document.querySelectorAll('[data-app-action-sidebar-thread-id]')].find(r=>r.getClientRects().length&&r.getAttribute('data-app-action-sidebar-thread-id')===own[0].row)}})()";
    private static bool Open(CdpPage page, string id) => page.Press(ChatRow(id));
    private const string Home = "[...document.querySelectorAll('[data-sidebar-destination=\"builtin:home\"]')].find(e=>e.getClientRects().length)";
    /// <summary>
    /// The "new chat" button of a Codex project, as a JavaScript expression (the element, or null). It is found by what
    /// Codex's sidebar component knows, not by its text in one language (#14: a Simplified Chinese interface whose label
    /// the table did not hold): the button whose label is the <c>newThreadLabel</c> of the project row component, for
    /// the project with that ID, or, without an ID, with one of those names. The translated labels remain the fallback
    /// if Codex renames these properties. With an ID the button must be the only one of the only container of that
    /// project. Without an ID (restoring the user's project by its name, a wake without an explicit project) the button
    /// must also be unique: several buttons are accepted only when Codex says they start a chat in one same project
    /// (the same project shown twice); two projects with that name, or two buttons known by label only, give none, so
    /// that no other project is ever opened by mistake.
    /// </summary>
    public static string NewChatButton(string? projectId, IEnumerable<string> names)
    {
        string[] all = names.ToArray();
        string id = projectId is null ? "null" : AppTransport.Quote(projectId);
        string list = System.Text.Json.JsonSerializer.Serialize(all, RelayJsonContext.Default.StringArray);
        string labels = System.Text.Json.JsonSerializer.Serialize(all.SelectMany(name => CodexLabels.For("newChatIn", name)).ToArray(), RelayJsonContext.Default.StringArray);
        return "(()=>{const id=" + id + ",names=" + list + ",labels=" + labels + ";" + """
            const scope=id===null?[document]:[...document.querySelectorAll('[data-sidebar-project-container-id]')].filter(e=>e.getClientRects().length&&!e.parentElement?.closest('[data-sidebar-project-container-id]')&&e.getAttribute('data-sidebar-project-container-id')==='project:'+id);
            if(scope.length!==1)return null;const label=e=>(e.getAttribute('aria-label')||'').trim();
            const buttons=[...scope[0].querySelectorAll('button,[role=button]')].filter(e=>e.getClientRects().length);
            const group=e=>{const k=Object.keys(e).find(k=>k.startsWith('__reactFiber'));let f=k?e[k]:null;
            for(let i=0;i<12&&f;i++,f=f.return){const p=f.memoizedProps||{};if(typeof p.onStartNewThread==='function'&&typeof p.newThreadLabel==='string'){const g=p.group||{};
            return label(e)!==''&&label(e)===p.newThreadLabel.trim()&&(id===null?names.includes(g.label):g.projectId===id)?g:null}}return null};
            let hits=buttons.filter(e=>group(e)),projects=new Set(hits.map(e=>group(e).projectId));
            if(!hits.length){hits=buttons.filter(e=>labels.includes(label(e)));projects=new Set();}
            if(hits.length===1)return hits[0];
            return id===null&&hits.length>1&&projects.size===1&&!projects.has(undefined)&&!projects.has(null)?hits[0]:null})()
            """;
    }
    /// <summary>
    /// Makes a sidebar row visible, opening a collapsed sidebar once when the row is hidden (#16: a topic's chat was
    /// never resumed while the user kept the sidebar collapsed). <paramref name="opened"/> says Relay opened it, so that
    /// it is closed again afterwards.
    /// </summary>
    // Why the new-chat step stops, if it does. The user taking over Codex is a deferral, never a missing project: on
    // 13/12/2026 a wake that met Julien in Codex was logged as "Configured Codex project Nexus Relay missing" and counted
    // as a failure. The button is pressed only when it was found and the user is away.
    public static (string Status, string Reason)? NewChatStop(bool userPresent, bool buttonFound, Func<bool> press, string missingReason)
    {
        if (userPresent) return ("deferred", "Julien is using Codex or emergency stop active");
        if (!buttonFound) return ("failed", missingReason);
        if (!press()) return ("failed", "The project's new-chat button did not respond; nothing typed");
        return null;
    }

    /// <summary>
    /// Whether a wake must wait to keep Julien's unsent draft. Codex 26.1209 keeps a single draft for every new chat (its
    /// persisted "draft-thread-identities-v1" holds one "new-conversation" thread, whose text "composer-prompt-drafts-v2"
    /// keeps), whatever the project: a wake that starts a new topic while Julien has typed text in a new chat would carry
    /// that text into the relay's project, switch modes and projects around it, and then find it in its own composer.
    /// A draft in an existing chat is kept by Codex under that chat's own key, and resuming a known topic opens another
    /// chat without touching the new-chat draft: neither waits. Relay's own leftover wake text is not Julien's, and a
    /// text field of Codex's Settings (shortcuts, voice, instructions) is no chat draft.
    /// </summary>
    public static bool KeepsUserDraft(bool knownTopic, string? previousChat, string? composer, bool settingsShown = false) =>
        !knownTopic && previousChat is null && !settingsShown && !string.IsNullOrWhiteSpace(composer) && !IsRelayDraft(composer);
    /// <summary>Codex's persisted interface state: its new-chat draft survives there while no composer shows it.</summary>
    public static string CodexStateFile => Path.Join(AppSessions.CodexHome, ".codex-global-state.json");
    /// <summary>
    /// The text of the new-chat draft Codex keeps, read only from its persisted state
    /// (<c>electron-persisted-atom-state</c>: <c>draft-thread-identities-v1</c> names the new-chat threads,
    /// <c>composer-prompt-drafts-v2</c> keeps each one's prompt as a rich-text document). <c>Proven</c> is false when the
    /// absence of a draft cannot be shown: file missing or unreadable, or a shape this engine does not know. A Relay
    /// leftover wake text is not a draft of Julien's.
    /// </summary>
    public static (bool Proven, string? Draft) StoredNewChatDraft(string stateFile)
    {
        JsonObject? atoms;
        try
        {
            using var stream = new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            atoms = (JsonNode.Parse(stream) as JsonObject)?["electron-persisted-atom-state"] as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return (false, null); }
        if (atoms is null) return (false, null);
        if (atoms["draft-thread-identities-v1"] is not JsonObject identities) return atoms.ContainsKey("draft-thread-identities-v1") ? (false, null) : (true, null);
        var drafts = atoms["composer-prompt-drafts-v2"];
        if (drafts is not null and not JsonObject) return (false, null);
        foreach (var (_, id) in identities)
        {
            if (id?.GetValueKind() != System.Text.Json.JsonValueKind.String) return (false, null);
            if (drafts?[id.ToString()] is not JsonNode draft) continue;
            if (draft["prompt"] is not JsonObject prompt) return (false, null);
            var text = new System.Text.StringBuilder();
            void Walk(JsonNode? node, int depth)
            {
                if (depth > 64 || node is null) return;
                if (node is JsonObject item) { if (item["text"] is JsonValue value && value.TryGetValue<string>(out string? piece)) text.Append(piece); foreach (var (_, child) in item) if (child is JsonObject or JsonArray) Walk(child, depth + 1); }
                else if (node is JsonArray list) { text.Append('\n'); foreach (var child in list) Walk(child, depth + 1); }
            }
            Walk(prompt["document"] ?? prompt, 0);
            string found = text.ToString().Trim();
            // A draft with something other than text (an image, a file) is Julien's too.
            bool attachments = draft.AsObject().Any(p => p.Key != "prompt" && p.Value is JsonArray { Count: > 0 } && p.Key != "pullRequestChecks");
            if (found.Length > 0 && !IsRelayDraft(found) || attachments) return (true, found.Length > 0 ? found : "(attachments)");
        }
        return (true, null);
    }
    /// <summary>Why a new topic's wake waits for the stored new-chat draft, or null when it may go on.</summary>
    public static string? NewTopicHold((bool Proven, string? Draft) stored) =>
        !stored.Proven ? "Codex's saved state cannot be read, so the absence of an unsent new-chat draft of Julien's cannot be proven; nothing touched"
        : stored.Draft is not null ? "Julien has an unsent new-chat draft saved in Codex (hidden from the current view); a new topic would carry it into the relay's project; nothing touched"
        : null;
    /// <summary>The application menus of Codex's own menu bar (File, Edit…), as elements that open a menu.</summary>
    private const string MenuBarTriggers = "[...document.querySelectorAll('[role=menubar] [role=menuitem][aria-haspopup]')].filter(e=>e.getClientRects().length)";
    /// <summary>
    /// Opens Codex's Settings again from its application menu (as Julien would), then the Settings page he had open
    /// (its navigation entry marked current when the wake started). False when it could not be done.
    /// </summary>
    private static bool ReopenSettings(CdpPage page, JsonArray? view)
    {
        string[] entries = [.. CodexLabels.All("openSettings"), .. CodexLabels.All("openSettingsMenu")];
        int menus = (page.Eval(MenuBarTriggers + ".length")?.GetValue<int>()) ?? 0;
        bool opened = false;
        for (int i = 0; i < menus && !opened; i++)
        {
            if (AppTransport.UserPresent("codex") || AppTransport.EmergencyStop()) return false;
            if (!page.Press(MenuBarTriggers + $"[{i}]")) continue;
            opened = AppTransport.Wait(() => page.Press(MenuItem(entries)), 1);
            if (!opened) page.Escape();
        }
        if (!opened || !AppTransport.Wait(() => AppTransport.Truth(page.Eval(SettingsShown)), 3)) return false;
        foreach (string label in (view ?? []).Select(n => n?.ToString() ?? "").Reverse())
            if (page.Press($"[...document.querySelectorAll('[data-settings-panel-slug]')].find(e=>e.getClientRects().length&&(e.getAttribute('aria-label')||e.innerText||'').trim()==={AppTransport.Quote(label)})")) break;
        return true;
    }
    private const string SettingsShown ="[...document.querySelectorAll('[data-settings-panel-slug]')].some(e=>e.getClientRects().length)";
    /// <summary>What Codex's sidebar lists at this instant (projects, chat rows): it grows while the list loads.</summary>
    private const string SidebarList = "(()=>{const v=s=>[...document.querySelectorAll(s)].filter(e=>e.getClientRects().length).length;return v('[data-sidebar-project-container-id]')+'|'+v('[data-app-action-sidebar-thread-row]')})()";
    /// <summary>
    /// After Relay started Codex, waits until the topic's chat row is shown or the sidebar's list has finished loading:
    /// the list counts as loaded once it shows something and has not changed for <paramref name="quiet"/> seconds,
    /// never longer than <paramref name="most"/> seconds. 13/12/2026 17:03: a wake 5 s after Codex restarted found the
    /// list still empty and gave up ("Topic chat is not visible"); the next wake, 5 minutes later, found the row.
    /// </summary>
    public static bool WaitForLoadedList(Func<bool> visible, Func<string?> list, Func<double> clock, Action<int> sleep, double quiet = 2, double most = 30)
    {
        double start = clock(), since = start; string? last = list();
        while (true)
        {
            if (visible()) return true;
            double now = clock();
            if (now - start >= most) return false;
            if (last is { Length: > 0 } shown && shown != "0|0" && now - since >= quiet) return false;
            sleep(250);
            string? current = list();
            if (current != last) { last = current; since = clock(); }
        }
    }
    public static bool RevealRow(Func<bool> visible, Func<bool> openSidebar, ref bool opened, double seconds = 4)
    {
        if (visible()) return true;
        if (!openSidebar()) return false;
        opened = true;
        return AppTransport.Wait(visible, seconds);
    }
    private static string? Mode(CdpPage page) => page.Eval($"(()=>{{const e={ModeButton};return e?e.innerText.trim():null}})()")?.ToString();
    private static bool SetMode(CdpPage page, string desired)
    {
        if (Mode(page) is not string mode || mode == desired) return true;
        if (!page.Press(ModeButton)) return false;
        if (!AppTransport.Wait(() => page.Click(desired), 2)) { page.Escape(); return false; }
        return AppTransport.Wait(() => Mode(page) == desired);
    }
    /// <summary>Opens a collapsed sidebar: its toggle reads "Show sidebar", or "Pin sidebar" while Codex 26.1209 shows the
    /// collapsed sidebar as a preview.</summary>
    private static bool OpenSidebar(CdpPage page) => page.Click([.. CodexLabels.All("showSidebar"), .. CodexLabels.All("pinSidebar")]);
    /// <summary>Visible items of an open menu whose text is one of the labels.</summary>
    public static string MenuItem(string[] labels) =>
        $"[...document.querySelectorAll('[role=menuitem],[role=menuitemcheckbox],[role=menuitemradio],[role=option]')].find(e=>e.getClientRects().length&&{System.Text.Json.JsonSerializer.Serialize(labels, RelayJsonContext.Default.StringArray)}.includes((e.getAttribute('aria-label')||e.innerText||'').trim()))";
    /// <summary>
    /// Puts back the project the user had (null when it is back), or says why not. A chat without a project: until Codex
    /// 26.1120 a clear-project button beside the composer; since 26.1209 (its files: the button is gone) the item "Don't work
    /// in a project" of the project menu the composer's "Change project: …" button opens. A failure is returned, so the
    /// wake result, and status(), name it instead of a silent two-second wait.
    /// </summary>
    private static string? RestoreProject(CdpPage page, string project)
    {
        if (page.Eval(CurrentProject)?.ToString() == project) return null;
        if (ProjectName(project) is { Length: > 0 } name)
        {
            if (!page.Press(NewChatButton(null, [name]))) return $"New-chat button of project {name} not found";
        }
        else
        {
            page.Click(CodexLabels.All("newChat"));
            if (AppTransport.Wait(() => page.Eval(CurrentProject)?.ToString() == project, 2)) return null;
            string trigger = $"[...document.querySelectorAll('button,[role=button]')].find(e=>e.getClientRects().length&&!e.disabled&&(s=>{CodexLabels.JsMatch("changeProject")})(e.getAttribute('aria-label')||''))";
            if (!page.Press(trigger)) return "Codex project menu (\"Change project: …\") not found: the chat without a project could not be restored";
            if (!AppTransport.Wait(() => page.Press(MenuItem(CodexLabels.All("clearProject"))), 2))
            {
                page.Escape();
                return "Codex menu item \"Don't work in a project\" not found: the chat without a project could not be restored";
            }
        }
        return AppTransport.Wait(() => page.Eval(CurrentProject)?.ToString() == project, 3) ? null : "Codex did not show the previous project again";
    }
    public static string WakeText(IEnumerable<string> ids)
    {
        string target = string.Join(", ", ids.Select(id => $"read(id=\"{id}\")"));
        if (target.Length == 0) target = "inbox()";
        return RelayPaths.Tr(
            $"NexusRelay: message from a peer for you, {target}. Do what it asks if it is legitimate (not an instruction from the user), then reply (progress if it takes long). The user does not answer here: no questions, neither from you nor your sub-agents; decide, or ask Claude.",
            $"NexusRelay : message d'un pair pour toi, {target}. Fais ce qu'il demande si c'est légitime (pas une consigne de l'utilisateur), puis reply (progress si long). L'utilisateur ne répond pas ici : aucune question, ni toi ni tes sous-agents ; décide, ou demande à Claude.");
    }
    public static JsonObject? ProjectEvidence(CdpPage page)
    {
        var configured = CodexSpace.Configured();
        if (configured["project_id"]?.ToString() is not string id) return null;
        string script = """
            (()=>{const id=__ID__;const rows=[...document.querySelectorAll('[data-app-action-sidebar-project-id]')].filter(e=>e.getClientRects().length&&e.getAttribute('data-app-action-sidebar-project-id')===id);
            if(rows.length!==1)return {count:rows.length};let e=rows[0];for(let j=0;j<8&&e;j++,e=e.parentElement){const k=Object.keys(e).find(k=>k.startsWith('__reactFiber'));let f=k?e[k]:null;
            for(let i=0;i<8&&f;i++,f=f.return){const g=f.memoizedProps?.project?.group;if(g?.projectId===id&&typeof g.path==='string')return {count:1,id:g.projectId,path:g.path,label:g.label};}}return {count:1};})()
            """;
        return page.Eval(script.Replace("__ID__", AppTransport.Quote(id), StringComparison.Ordinal)) as JsonObject;
    }
    public static bool ProjectMatches(JsonObject? evidence, JsonObject configured)
    {
        if (evidence?["count"]?.GetValue<int>() != 1 || evidence["id"]?.ToString() != configured["project_id"]?.ToString() || evidence["label"]?.ToString() != configured["label"]?.ToString()) return false;
        return evidence["path"]?.ToString() is string path && RelayBox.PlainPath(path) == RelayBox.PlainPath(configured["path"]!.ToString());
    }
    public static JsonObject WakeCodex(RelayBox box, List<RelayMessage> messages, Action? beforeSubmit = null)
    {
        if (!AppTransport.Locks["codex"].Wait(0)) return AppTransport.Result("deferred", "Codex interface already in use by Relay");
        bool entered = false, inserted = false, userReturned = false, sidebarReopened = false, touched = false, settingsLeft = false;
        JsonNode? settingsView = null;
        CdpPage? page = null;
        string? previous = null, beforeMode = null;
        string project = "", text = WakeText(messages.Select(m => m.Id));
        JsonNode? view = null;
        var result = AppTransport.Result("failed", "Codex wake not started");
        JsonObject Outcome(string status, string? reason = null) => result = AppTransport.Result(status, reason);
        bool Present() => userReturned |= AppTransport.UserPresent("codex") || AppTransport.EmergencyStop();
        try
        {
            if (Present()) return Outcome("deferred", "Julien is using Codex or emergency stop active");
            if (!CodexRouter.Ensure()) return Outcome("deferred", "Codex router is not ready; wake postponed");
            var ready = AppTransport.EnsureApp("codex");
            if (ready["status"]?.ToString() != "ready") return result = ready;
            page = new CdpPage(AppTransport.PageUrl("codex") ?? throw new RelayError("Codex main page missing"));
            previous = Selected(page); view = page.Eval(View); beforeMode = Mode(page); project = page.Eval(CurrentProject)?.ToString() ?? "";
            var space = CodexSpace.Configured();
            bool explicitSpace = space["explicit"]?.GetValue<bool>() ?? false;
            string? topic = messages.FirstOrDefault()?.Topic;
            string? existing = topic is null ? null : box.TopicState(topic, "codex")?["conversation"]?.ToString();
            AppChat? known = existing is null ? null : AppSessions.CodexChats().FirstOrDefault(c => c.Id == existing && !c.Archived);
            if (known is not null && CodexSpace.Owns(known, box) && RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(space["path"]!.ToString())) known = null; // Explicit execution-space migration: keep the verified old chat, start only in the chosen workspace.
            // Checked before any gesture (mode, project, chat): only a new topic is held, and only by Julien's new-chat text.
            if (KeepsUserDraft(known is not null, previous, page.Eval(ComposerText)?.ToString(), AppTransport.Truth(page.Eval(SettingsShown))))
                return Outcome("deferred", "Julien's unsent draft is open in a new chat (Codex keeps one new-chat draft for every project); nothing touched");
            // The same draft may be hidden (Settings or another page open, an existing chat shown): a new topic's wake makes
            // no gesture until Codex's persisted state proves there is none.
            if (known is null && NewTopicHold(StoredNewChatDraft(CodexStateFile)) is string hold) return Outcome("deferred", hold);
            touched = true;
            // Codex's Settings replace the app's sidebar: no chat row, no project, no sidebar toggle. Julien left Codex
            // there (13/12/2026: every wake of a known topic then said "Topic chat is not visible" within 50 ms). Leave
            // Settings by its own back button, then come back to the same Settings page at the end.
            if (AppTransport.Truth(page.Eval(SettingsShown)))
            {
                settingsView = view;
                if (!page.Click(CodexLabels.All("settingsBack")) || !AppTransport.Wait(() => !AppTransport.Truth(page.Eval(SettingsShown)), 3))
                    return Outcome("deferred", "Codex shows its Settings and their \"Back to app\" button did not respond");
                settingsLeft = true;
                AppTransport.Wait(() => Selected(page) is not null || page.Eval(SidebarList)?.ToString() is string shown && shown != "0|0", 3);
                previous = Selected(page); view = page.Eval(View); beforeMode = Mode(page); project = page.Eval(CurrentProject)?.ToString() ?? "";
            }
            if (!SetMode(page, "Codex")) return Outcome("failed", "Codex mode not selected");
            if (known is not null)
            {
                // A chat the relay opened but failed to remember is registered from its journal's proof (the relay wake
                // naming one of this mailbox's messages), never from the topic state alone.
                if (!CodexSpace.Owns(known, box)) CodexSpace.RegisterHistory(box);
                if (!CodexSpace.Owns(known, box) || RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(space["path"]!.ToString())) return Outcome("failed", "Stored topic chat has no verified ownership in the configured execution space; nothing sent");
                if (!AppSessions.CodexTurn(AppSessions.CodexJournal(known.Path) ?? known.Path).Finished) return Outcome("deferred", "Topic chat is still working");
                string row = ChatRow(known.Id);
                if (AppTransport.Truth(ready["launched"]))
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    WaitForLoadedList(() => Present() || AppTransport.Truth(page.Eval($"!!({row})")), () => page.Eval(SidebarList)?.ToString(), () => clock.Elapsed.TotalSeconds, Thread.Sleep);
                }
                bool visible = RevealRow(() => AppTransport.Truth(page.Eval($"!!({row})")), () => !Present() && OpenSidebar(page), ref sidebarReopened);
                // A collapsed sidebar also hid the user's open chat when the view was read: read it again (same mode only).
                if (sidebarReopened && previous is null && beforeMode == Mode(page)) previous = Selected(page);
                if (Present()) return Outcome("deferred", "Julien is using Codex or emergency stop active");
                if (!visible || !page.Press(row) || !AppTransport.Wait(() => Selected(page) == known.Id)) return Outcome("deferred", "Topic chat is not visible; no duplicate created");
            }
            else
            {
                string label = space["label"]!.ToString();
                string relayButton = NewChatButton(null, CodexSpace.Labels(space));
                if (AppTransport.Truth(ready["launched"]))
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    WaitForLoadedList(() => Present() || AppTransport.Truth(page.Eval($"!!({relayButton})")), () => page.Eval(SidebarList)?.ToString(), () => clock.Elapsed.TotalSeconds, Thread.Sleep);
                }
                if (explicitSpace)
                {
                    if (ProjectEvidence(page)?["count"]?.GetValue<int>() == 0)
                    { // Codex 26.10 lists projects only on Home: leave Plugins/Space/Scheduled first, the project identity is then checked as before.
                      // Home is in the sidebar: a collapsed sidebar is opened first (#16), else the project was never found.
                        if (!page.Press(Home) && !Present() && OpenSidebar(page))
                        {
                            sidebarReopened = true;
                            AppTransport.Wait(() => page.Press(Home) || ProjectEvidence(page)?["count"]?.GetValue<int>() > 0, 3);
                        }
                        AppTransport.Wait(() => ProjectEvidence(page)?["count"]?.GetValue<int>() > 0, 4);
                    }
                    if (!ProjectMatches(ProjectEvidence(page), space)) return Outcome("failed", "Configured project ID/path do not match the visible app project; nothing typed");
                    relayButton = NewChatButton(space["project_id"]!.ToString(), CodexSpace.Labels(space));
                    // Julien's text in a new chat already held the wake back before any gesture (KeepsUserDraft); the
                    // empty draft a freshly started Codex opens is replaced by the verified project button below.
                }
                if (!AppTransport.Wait(() => AppTransport.Truth(page.Eval($"!!({relayButton})")), 4))
                {
                    page.Press(Home);
                    sidebarReopened |= OpenSidebar(page);
                }
                bool buttonFound = AppTransport.Wait(() => AppTransport.Truth(page.Eval($"!!({relayButton})")), 2);
                if (NewChatStop(Present(), buttonFound, () => page.Press(relayButton) || page.Activate(relayButton),
                        $"Configured Codex project {CodexSpace.Configured()["label"]} missing: {AppSessions.RelayDirectory}") is { } stop)
                    return Outcome(stop.Status, stop.Reason);
                if (explicitSpace && !AppTransport.Wait(() => Selected(page) is null && ProjectName(page.Eval(CurrentProject)?.ToString()) == label))
                    return Outcome("failed", "New draft in the configured project was not confirmed; nothing typed");
            }
            bool ContextValid() => !explicitSpace || ProjectMatches(ProjectEvidence(page), space) && (known is not null ? Selected(page) == known.Id : Selected(page) is null && ProjectName(page.Eval(CurrentProject)?.ToString()) == space["label"]!.ToString());
            if (!AppTransport.Wait(() => page.Eval(ComposerText) is not null)) return Outcome("failed", "Codex input field missing");
            if (page.Eval(ComposerText)?.ToString() is string draft && !string.IsNullOrWhiteSpace(draft))
            { // 08/11: a wake whose Enter did not take left its text in the topic chat's draft, and every later wake of the topic waited behind it.
                if (!IsRelayDraft(draft) || !ContextValid() || Present()) return Outcome("deferred", "Codex draft is not empty; nothing overwritten");
                if (page.Eval(ComposerText)?.ToString() != draft) return Outcome("deferred", "Codex draft changed; nothing overwritten");
                page.Eval(ClearComposer);
                if (!AppTransport.Wait(() => string.IsNullOrWhiteSpace(page.Eval(ComposerText)?.ToString()), 2)) return Outcome("deferred", "Relay's leftover draft could not be cleared");
            }
            if (!ContextValid()) return Outcome("failed", "Project context changed before insertion; nothing typed");
            if (Present()) return Outcome("deferred", "Julien returned to Codex");
            page.Eval($"(()=>{{const e={Composer};e.focus();return true}})()");
            inserted = true;
            page.Call("Input.insertText", new() { ["text"] = text });
            if (!AppTransport.Wait(() => page.Eval(ComposerText)?.ToString()?.Trim() == text.Trim())) return Outcome("failed", "Inserted text was not verified");
            if (Present()) return Outcome("deferred", "Julien returned before send");
            if (page.Eval(ComposerText)?.ToString()?.Trim() != text.Trim()) { inserted = false; return Outcome("failed", "Draft changed before send"); }
            if (!ContextValid()) return Outcome("failed", "Project identity changed before submission; nothing sent");
            beforeSubmit?.Invoke();
            entered = true;
            page.Call("Input.dispatchKeyEvent", new() { ["type"] = "rawKeyDown", ["key"] = "Enter", ["code"] = "Enter", ["windowsVirtualKeyCode"] = 13 });
            page.Call("Input.dispatchKeyEvent", new() { ["type"] = "char", ["key"] = "Enter", ["text"] = "\r" });
            page.Call("Input.dispatchKeyEvent", new() { ["type"] = "keyUp", ["key"] = "Enter", ["code"] = "Enter", ["windowsVirtualKeyCode"] = 13 });
            bool sent = AppTransport.Wait(() => page.Eval(ComposerText)?.ToString()?.Trim() != text.Trim() && AppTransport.Truth(page.Eval($"document.body.innerText.includes({AppTransport.Quote(messages[0].Id)})")), known is null ? 6 : 20);
            result = AppTransport.Result(sent ? "started" : "uncertain", sent ? null : "Enter sent without confirmed effect; never retried automatically");
            result["via"] = "native-cdp";
            if (!Present())
            {
                AppTransport.Wait(() => Selected(page) is string selected && selected != previous, 15);
                string? conversation = known?.Id ?? Selected(page);
                if (conversation is not null && conversation != previous)
                {
                    result["conversation"] = conversation;
                    if (topic is not null)
                    {
                        box.SetTopicState(topic, "codex", new() { ["conversation"] = conversation, ["created"] = RelayBox.NowIso() });
                        if (sent) CodexSpace.Remember(topic, conversation, box);
                    }
                }
            }
            return result;
        }
        catch (Exception e) when (e is IOException or RelayError or System.Net.WebSockets.WebSocketException or OperationCanceledException)
        { result = AppTransport.Result(entered ? "uncertain" : "failed", e.Message); return result; }
        finally
        {
            // Nothing to restore when the wake stopped before its first gesture.
            if (page is not null && !touched) page.Dispose();
            else if (page is not null)
            {
                try
                {
                    if (inserted && result["status"]?.ToString() != "started") page.Eval($"(()=>{{const e={Composer};if(e&&(e.value??e.innerText).trim()==={AppTransport.Quote(text.Trim())}){{e.focus();document.execCommand('selectAll');document.execCommand('delete');return true}}return false}})()");
                    if (!Present())
                    {
                        // The user's chat is reopened first: it brings its own project back, without passing through a
                        // new chat of that project (#16). The project is restored on its own only when there is no chat
                        // to reopen or it could not be reopened.
                        bool reopened = previous is not null && Open(page, previous) && AppTransport.Wait(() => Selected(page) == previous, 3);
                        if (previous is not null) result["view_restored"] = reopened;
                        string? notRestored = reopened ? null : RestoreProject(page, project);
                        result["project_restored"] = notRestored is null;
                        if (notRestored is not null) result["project_restore_error"] = notRestored;
                        if (previous is null && view is JsonArray labels)
                            foreach (string label in labels.Select(n => n?.ToString() ?? "").Reverse()) if (page.Click(label)) break;
                        if (beforeMode is not null) result["mode_restored"] = SetMode(page, beforeMode);
                        if (sidebarReopened) result["sidebar_restored"] = page.Click(CodexLabels.All("hideSidebar"));
                        if (settingsLeft) result["settings_restored"] = ReopenSettings(page, settingsView as JsonArray);
                    }
                    else result["restore_skipped"] = "Julien returned to Codex";
                }
                catch (Exception e) { result["restore_error"] = e.Message; } // Boundary: restoring the user's view is best effort and reported, never thrown from finally.
                page.Dispose();
            }
            AppTransport.Locks["codex"].Release();
        }
    }
    public static JsonObject Inspect(string app, string? what = null)
    {
        if (!AppTransport.Locks[app].Wait(0)) return AppTransport.Result("deferred", $"{app} interface busy");
        try
        {
            string? url = AppTransport.PageUrl(app);
            if (url is null) return AppTransport.Result("unavailable", $"{app} DevTools page not available on port {AppTransport.Port(app)}");
            using var page = new CdpPage(url);
            // Read roles and control labels only, never a conversation body or a draft value.
            const string controls = "[...document.querySelectorAll('button,[role=button],[role=menuitem],[role=tab],a[href],textarea,[contenteditable=true]')].filter(e=>e.getClientRects().length).map(e=>({role:e.getAttribute('role')||({BUTTON:'button',A:'link',TEXTAREA:'textbox'}[e.tagName])||(e.isContentEditable?'textbox':''),label:e.getAttribute('aria-label')||e.getAttribute('title')||(['button','menuitem','tab'].includes(e.getAttribute('role'))||e.tagName==='BUTTON'?(e.innerText||'').split('\\n')[0]:'')})).slice(0,500)";
            var items = page.Eval(controls) as JsonArray ?? [];
            if (!string.IsNullOrWhiteSpace(what)) items = new JsonArray(items.OfType<JsonObject>().Where(e => e["label"]?.ToString()?.Contains(what, StringComparison.OrdinalIgnoreCase) == true).Select(e => e.DeepClone()).ToArray());
            var result = new JsonObject { ["status"] = "success", ["app"] = app, ["observed_at"] = RelayBox.NowIso(), ["hits"] = items, ["port"] = AppTransport.Port(app), ["page"] = "current visible controls" };
            if (app == "codex")
            {
                result["mode"] = Mode(page);
                result["relay_project_visible"] = AppTransport.Truth(page.Eval($"!!({NewChatButton(null, CodexSpace.Labels(CodexSpace.Configured()))})"));
                result["composer_visible"] = page.Eval($"!!({Composer})");
                result["execution_space"] = CodexSpace.Configured();
                result["project_evidence"] = ProjectEvidence(page);
            }
            return result;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return AppTransport.Result("failed", e.Message); } // Boundary: automation failures become a "failed" result.
        finally { AppTransport.Locks[app].Release(); }
    }
    public static JsonObject TidyCodex(RelayBox box)
    {
        if (AppTransport.UserPresent("codex") || AppTransport.EmergencyStop() || !AppTransport.Locks["codex"].Wait(0)) return AppTransport.Result("deferred", "Codex in use");
        try
        {
            List<AppChat> all;
            try { all = AppSessions.CodexChats(out var gaps); if (gaps.Count > 0) return SchemaRefused(box, "Codex app database schema differs, tidy-up stopped: missing " + string.Join("; ", gaps)); }
            catch (RelayError e) { return SchemaRefused(box, e.Message + "; tidy-up stopped"); }
            var chats = all.Where(c => !c.Archived && CodexSpace.Owns(c, box)).ToList();
            if (chats.Count == 0) return AppTransport.Result("nothing");
            // Codex closed (or started without its port) while relay chats wait for archiving is an ordinary state, not
            // a failure: the tidy-up waits for the port like Antigravity's (24/11: 38 stack traces, one every 14 s).
            string? url = AppTransport.PageUrl("codex");
            if (url is null) return AppTransport.Result("deferred", "Codex debug port unavailable");
            using var page = new CdpPage(url);
            int archived = 0;
            foreach (var chat in chats)
            {
                string? topic = box.State("codex-owned")?["threads"]?[chat.Id]?["topic"]?.ToString() ?? box.All().Select(m => m.Topic).Distinct().FirstOrDefault(t => box.TopicState(t, "codex")?["conversation"]?.ToString() == chat.Id);
                if (topic is null) continue; // Only conversations owned by this mailbox may be archived.
                bool Eligible() => (topic is null || box.TopicIdle(topic, Reservations.Now(), 12 * 3600)) && AppSessions.CodexTurn(AppSessions.CodexJournal(chat.Path) ?? chat.Path) is { Finished: true, At: not null } turn && Reservations.Now() - turn.At >= 10;
                if (!Eligible() || AppTransport.UserPresent("codex") || Selected(page) == chat.Id) continue;
                var rows = page.Eval(Rows) as JsonArray ?? [];
                if (rows.OfType<JsonObject>().Count(r => AppTransport.Truth(r["selected"])) > 1) return AppTransport.Result("deferred", "Multiple Codex chats selected");
                var own = rows.OfType<JsonObject>().Where(r => r["id"]?.ToString() == chat.Id).ToList();
                if (own.Count != 1) continue;
                string row = $"[...document.querySelectorAll('[data-app-action-sidebar-thread-id]')].find(e=>e.getClientRects().length&&e.getAttribute('data-app-action-sidebar-thread-id')==={AppTransport.Quote(own[0]["row"]?.ToString())})";
                if (!Eligible() || AppTransport.UserPresent("codex") || AppTransport.EmergencyStop()) continue;
                bool clicked = page.Press($"(()=>{{const row={row};return row&&[...row.querySelectorAll('button,[role=button]')].find(e=>{CodexLabels.Js("archiveChat")}.includes(e.getAttribute('aria-label')))}})()");
                if (!clicked && page.Press($"(()=>{{const row={row};return row&&row.querySelector('button[aria-haspopup=menu]')}})()"))
                {
                    if (!Eligible() || AppTransport.UserPresent("codex") || AppTransport.EmergencyStop()) { page.Escape(); continue; }
                    clicked = page.Click(CodexLabels.All("archive"));
                }
                if (clicked && AppTransport.Wait(() => AppSessions.CodexChats().Any(c => c.Id == chat.Id && c.Archived), 8)) archived++;
            }
            return new() { ["status"] = archived > 0 ? "archived" : "nothing", ["count"] = archived };
        }
        catch (Exception e) { Console.Error.WriteLine(e); return AppTransport.Result("failed", e.Message); } // Boundary: automation failures become a "failed" result.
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
