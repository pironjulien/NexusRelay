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
    /// <summary>Any non-empty composer draft on a new chat (other than Relay's exact leftover wake text) belongs to the user.</summary>
    public static bool ShouldDeferExistingDraft(string? previousConversationId, string? composerText)
        => previousConversationId is null && !string.IsNullOrWhiteSpace(composerText) && !IsRelayDraft(composerText);
    /// <summary>Returns the unique visible button matching <paramref name="labels"/>, scoped to <paramref name="projectId"/> when given.</summary>
    public static string UniqueProjectButtonScript(string? projectId, IEnumerable<string> labels)
    {
        string serialized = System.Text.Json.JsonSerializer.Serialize(labels.ToArray(), RelayJsonContext.Default.StringArray);
        if (string.IsNullOrEmpty(projectId))
            return $"(()=>{{const b=[...document.querySelectorAll('button,[role=button]')].filter(e=>e.getClientRects().length&&{serialized}.includes((e.getAttribute('aria-label')||'').trim()));return b.length===1?b[0]:null}})()";
        string container = "[...document.querySelectorAll('[data-sidebar-project-container-id]')].filter(e=>e.getClientRects().length&&!e.parentElement?.closest('[data-sidebar-project-container-id]')&&e.getAttribute('data-sidebar-project-container-id')===" + AppTransport.Quote("project:" + projectId) + ")";
        return $"(()=>{{const roots={container};if(roots.length!==1)return null;const buttons=[...roots[0].querySelectorAll('button,[role=button]')].filter(e=>e.getClientRects().length&&{serialized}.includes((e.getAttribute('aria-label')||'').trim()));return buttons.length===1?buttons[0]:null}})()";
    }
    private static string? Selected(CdpPage page) => (page.Eval(Rows) as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r => AppTransport.Truth(r["active"]))?["id"]?.ToString();
    // Codex 26.10 shows a chat both under its project and in Chats: several rows are fine if they are the same chat.
    private static string ChatRow(string id) => $"(()=>{{const rows={Rows};const own=rows.filter(r=>r.id==={AppTransport.Quote(id)});if(!own.length||new Set(own.map(r=>r.row)).size!==1)return null;return [...document.querySelectorAll('[data-app-action-sidebar-thread-id]')].find(r=>r.getClientRects().length&&r.getAttribute('data-app-action-sidebar-thread-id')===own[0].row)}})()";
    private static bool Open(CdpPage page, string id) => page.Press(ChatRow(id));
    public static bool EnsureTopicRowVisible(Func<bool> visible, Func<bool> showSidebar, ref bool sidebarReopened, double timeoutSeconds = 4)
    {
        if (visible()) return true;
        if (!showSidebar()) return false;
        sidebarReopened = true;
        return AppTransport.Wait(visible, timeoutSeconds);
    }
    private static string? Mode(CdpPage page) => page.Eval($"(()=>{{const e={ModeButton};return e?e.innerText.trim():null}})()")?.ToString();
    private static bool SetMode(CdpPage page, string desired)
    {
        if (Mode(page) is not string mode || mode == desired) return true;
        if (!page.Press(ModeButton)) return false;
        if (!AppTransport.Wait(() => page.Click(desired), 2)) { page.Escape(); return false; }
        return AppTransport.Wait(() => Mode(page) == desired);
    }
    private static bool RestoreProject(CdpPage page, string project)
    {
        if (page.Eval(CurrentProject)?.ToString() == project)
            return ProjectName(project) is not { Length: > 0 } currentName || AppTransport.Truth(page.Eval($"!!({UniqueProjectButtonScript(null, CodexLabels.For("newChatIn", currentName))})"));
        if (ProjectName(project) is { Length: > 0 } name)
        {
            // Only click when a single visible project button matches the label, avoiding duplicate-name misclicks.
            if (!page.Press(UniqueProjectButtonScript(null, CodexLabels.For("newChatIn", name)))) return false;
        }
        else
        {
            page.Click(CodexLabels.All("newChat"));
            AppTransport.Wait(() => page.Press("[...document.querySelectorAll('[data-clear-project-button]')].find(e=>e.getClientRects().length&&!e.disabled)"), 2);
        }
        return AppTransport.Wait(() => page.Eval(CurrentProject)?.ToString() == project, 3);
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
        bool entered = false, inserted = false, userReturned = false, sidebarReopened = false, restoreNeeded = false;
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
            if (ShouldDeferExistingDraft(previous, page.Eval(ComposerText)?.ToString()))
                return Outcome("deferred", "An existing user draft is open; nothing overwritten");
            restoreNeeded = true;
            if (!SetMode(page, "Codex")) return Outcome("failed", "Codex mode not selected");
            var space = CodexSpace.Configured();
            bool explicitSpace = space["explicit"]?.GetValue<bool>() ?? false;
            string? topic = messages.FirstOrDefault()?.Topic;
            string? existing = topic is null ? null : box.TopicState(topic, "codex")?["conversation"]?.ToString();
            AppChat? known = existing is null ? null : AppSessions.CodexChats().FirstOrDefault(c => c.Id == existing && !c.Archived);
            if (known is not null && CodexSpace.Owns(known, box) && RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(space["path"]!.ToString())) known = null; // Explicit execution-space migration: keep the verified old chat, start only in the chosen workspace.
            if (known is not null)
            {
                // A chat the relay opened but failed to remember is registered from its journal's proof (the relay wake
                // naming one of this mailbox's messages), never from the topic state alone.
                if (!CodexSpace.Owns(known, box)) CodexSpace.RegisterHistory(box);
                if (!CodexSpace.Owns(known, box) || RelayBox.PlainPath(known.Cwd) != RelayBox.PlainPath(space["path"]!.ToString())) return Outcome("failed", "Stored topic chat has no verified ownership in the configured execution space; nothing sent");
                if (!AppSessions.CodexTurn(AppSessions.CodexJournal(known.Path) ?? known.Path).Finished) return Outcome("deferred", "Topic chat is still working");
                string row = ChatRow(known.Id);
                bool rowVisible = EnsureTopicRowVisible(() => AppTransport.Truth(page.Eval($"!!({row})")),
                    () => !Present() && page.Click(CodexLabels.All("showSidebar")), ref sidebarReopened);
                // A collapsed sidebar hid the original active row when we captured the view.
                if (sidebarReopened && beforeMode == Mode(page)) previous ??= Selected(page);
                if (!rowVisible) return Outcome("deferred", "Topic chat is not visible; no duplicate created");
                if (Present() || !page.Press(row) || !AppTransport.Wait(() => Selected(page) == known.Id))
                    return Outcome("deferred", "Topic chat could not be selected; no duplicate created");
            }
            else
            {
                string label = space["label"]!.ToString();
                string[] candidateLabels = CodexSpace.Labels(space).SelectMany(name => CodexLabels.For("newChatIn", name)).ToArray();
                string relayButton = UniqueProjectButtonScript(null, candidateLabels);
                if (explicitSpace)
                {
                    if (ProjectEvidence(page)?["count"]?.GetValue<int>() == 0)
                    { // Codex 26.10 lists projects only on Home and only while the sidebar is expanded.
                        if (!page.Press("[...document.querySelectorAll('[data-sidebar-destination=\"builtin:home\"]')].find(e=>e.getClientRects().length)"))
                        {
                            sidebarReopened |= page.Click(CodexLabels.All("showSidebar"));
                            AppTransport.Wait(() => page.Press("[...document.querySelectorAll('[data-sidebar-destination=\"builtin:home\"]')].find(e=>e.getClientRects().length)") || ProjectEvidence(page)?["count"]?.GetValue<int>() > 0, 3);
                        }
                        AppTransport.Wait(() => ProjectEvidence(page)?["count"]?.GetValue<int>() > 0, 4);
                    }
                    if (!ProjectMatches(ProjectEvidence(page), space)) return Outcome("failed", "Configured project ID/path do not match the visible app project; nothing typed");
                    relayButton = UniqueProjectButtonScript(space["project_id"]?.ToString(), candidateLabels);
                }
                if (!AppTransport.Wait(() => AppTransport.Truth(page.Eval($"!!({relayButton})")), 4))
                {
                    page.Press("[...document.querySelectorAll('[data-sidebar-destination=\"builtin:home\"]')].find(e=>e.getClientRects().length)");
                    sidebarReopened |= page.Click(CodexLabels.All("showSidebar"));
                }
                if (!AppTransport.Wait(() => AppTransport.Truth(page.Eval($"!!({relayButton})")), 2) || Present() || !(page.Press(relayButton) || page.Activate(relayButton)))
                    return Outcome("failed", $"Configured Codex project {CodexSpace.Configured()["label"]} missing: {AppSessions.RelayDirectory}");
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
            if (page is not null)
            {
                try
                {
                    if (inserted && result["status"]?.ToString() != "started") page.Eval($"(()=>{{const e={Composer};if(e&&(e.value??e.innerText).trim()==={AppTransport.Quote(text.Trim())}){{e.focus();document.execCommand('selectAll');document.execCommand('delete');return true}}return false}})()");
                    if (restoreNeeded && !Present())
                    {
                        if (previous is not null)
                        {
                            bool reopened = Open(page, previous) && AppTransport.Wait(() => Selected(page) == previous, 3);
                            result["view_restored"] = reopened;
                            result["project_restored"] = reopened || RestoreProject(page, project);
                        }
                        else
                        {
                            result["project_restored"] = RestoreProject(page, project);
                            if (view is JsonArray labels)
                                foreach (string label in labels.Select(n => n?.ToString() ?? "").Reverse()) if (page.Click(label)) break;
                        }
                        if (beforeMode is not null) result["mode_restored"] = SetMode(page, beforeMode);
                        if (sidebarReopened) result["sidebar_restored"] = page.Click(CodexLabels.All("hideSidebar"));
                    }
                    else if (restoreNeeded) result["restore_skipped"] = "Julien returned to Codex";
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
                var names = CodexSpace.Labels(CodexSpace.Configured());
                result["relay_project_visible"] = items.OfType<JsonObject>().Any(e => names.Any(name => CodexLabels.For("newChatIn", name).Contains((e["label"]?.ToString() ?? "").Trim(), StringComparer.OrdinalIgnoreCase)));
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
            var chats = AppSessions.CodexChats().Where(c => !c.Archived && CodexSpace.Owns(c, box)).ToList();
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
