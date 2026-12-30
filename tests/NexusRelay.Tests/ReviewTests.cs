using System.Diagnostics;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>Reviews checked against their files (citations, outdated state, rounds) and the host woken by its Stop hook.</summary>
public sealed class ReviewTests : IDisposable
{
    private readonly Isolation iso = new();
    private readonly string repo;
    public void Dispose() => iso.Dispose();

    private static JsonObject Tool(string name, JsonObject args, string agent) => McpServer.CallToolPayload(name, args, agent);

    public ReviewTests()
    {
        repo = Path.Join(iso.Root, "depot");
        Directory.CreateDirectory(Path.Join(repo, "src"));
        File.WriteAllLines(Path.Join(repo, "src", "a.cs"), Enumerable.Range(1, 10).Select(i => $"// ligne {i}"));
        Git("init", "-q");
        Git("add", "src/a.cs");
        Git("-c", "user.name=test", "-c", "user.email=test@example.invalid", "commit", "-q", "--no-verify", "-m", "fixture");
    }

    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C"); start.ArgumentList.Add(repo);
        foreach (var a in args) start.ArgumentList.Add(a);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, git.StandardError.ReadToEnd());
    }

    [Theory]
    [InlineData("codex", "antigravity", true)]
    [InlineData("antigravity", "codex", false)]
    [InlineData("claude", "antigravity", false)]
    public void A_review_only_reaches_named_recipients(string sender, string target, bool explicitReview)
    {
        iso.Set("NEXUS_RELAY_HOST", "all");
        var args = new JsonObject { ["to"] = target, ["topic"] = "project", ["text"] = "Relis src/a.cs:2.", ["repo"] = Path.Join(repo, "src") };
        if (explicitReview) args["review"] = true;
        var sent = Tool("send", args, sender);
        Assert.Equal("success", sent["status"]?.ToString());
        var only = Assert.Single(iso.Box().All());
        Assert.Equal(target, only.To);
        Assert.True(only.ExtraObj["review"]!.GetValue<bool>());
        var read = Tool("read", new() { ["id"] = only.Id }, target);
        Assert.Equal(repo, read["message"]!["project_root"]!.ToString(), ignoreCase: true);
    }

    [Fact]
    public void A_missing_explicit_folder_does_not_assign_its_parent()
    {
        var result = Tool("send", new() { ["to"] = "antigravity", ["text"] = "Inspect", ["repo"] = Path.Join(repo, "missing") }, "claude");
        Assert.Equal("error", result["status"]?.ToString());
        Assert.Empty(iso.Box().All());
    }

    private (string Codex, string Agy) Review(string text, JsonObject? more = null)
    {
        var args = new JsonObject { ["to"] = new JsonArray("codex", "antigravity"), ["text"] = text, ["topic"] = "revue-test", ["review"] = true, ["repo"] = repo };
        foreach (var (k, v) in more ?? new JsonObject()) args[k] = v?.DeepClone();
        var sent = Tool("send", args, "claude");
        Assert.Equal("success", sent["status"]?.ToString());
        var ids = sent["ids"]!.AsArray().Select(i => i!.ToString()).ToList();
        var to = ids.Select(i => iso.Box().Get(i)!.To).ToList();
        return (ids[to.IndexOf("codex")], ids[to.IndexOf("antigravity")]);
    }

    [Fact]
    public void Citations_to_a_missing_file_or_line_mark_the_review_answer()
    {
        var (codex, agy) = Review("Relis src/a.cs:3 et dis-moi.");
        var bad = Tool("reply", new() { ["id"] = codex, ["text"] = "src/a.cs:3 gravité haute : ok.\nsrc/a.cs:99 gravité basse.\nfantome.cs:1 gravité moyenne." }, "codex");
        Assert.Equal(ReviewChecks.CitationMissing, bad["quality"]?.ToString());
        Assert.Equal(2, bad["bad_citations"]!.AsArray().Count);
        var good = Tool("reply", new() { ["id"] = agy, ["text"] = "a.cs:5-7 gravité basse : nom à revoir." }, "antigravity");
        Assert.Null(good["quality"]);
        var waited = Tool("wait_reply", new() { ["id"] = new JsonArray(codex, agy), ["timeout_s"] = 1 }, "claude");
        Assert.Equal(ReviewChecks.CitationMissing, waited["replies"]![0]!["reply"]!["quality"]?.ToString());
        Assert.Null(waited["replies"]![0]!["stale"]);
    }

    [Fact]
    public void A_file_changed_before_the_answer_flags_the_review_as_stale()
    {
        var (codex, agy) = Review("Relis src/a.cs:2.");
        Assert.Null(Tool("track", new() { ["id"] = codex }, "claude")["stale"]);
        File.AppendAllText(Path.Join(repo, "src", "a.cs"), "// ajout\n");
        var pending = Tool("track", new() { ["id"] = codex }, "claude")["stale"]!;
        Assert.True(pending["pending"]!.GetValue<bool>());
        Assert.Equal("src/a.cs", pending["changed"]![0]!.ToString());
        Tool("reply", new() { ["id"] = codex, ["text"] = "rien d'important" }, "codex");
        Git("checkout", "--", "src/a.cs");
        var frozen = Tool("track", new() { ["id"] = codex }, "claude")["stale"]!;   // as of the answer, not of now
        Assert.Null(frozen["pending"]);
        Assert.Equal("src/a.cs", frozen["changed"]![0]!.ToString());
        Assert.Equal("src/a.cs", Tool("wait_reply", new() { ["id"] = codex, ["timeout_s"] = 1 }, "claude")["stale"]!["changed"]![0]!.ToString());
        Tool("reply", new() { ["id"] = agy, ["text"] = "rien d'important" }, "antigravity");
        Assert.Null(Tool("track", new() { ["id"] = agy }, "claude")["stale"]);
    }

    [Fact]
    public void Summary_of_a_round_separates_new_points_from_repeated_ones()
    {
        var (c1, a1) = Review("Relis src/a.cs:1.", new() { ["round"] = 1 });
        Tool("reply", new() { ["id"] = c1, ["text"] = "- src/a.cs:4 gravité haute : la boucle ne sort jamais quand la liste est vide." }, "codex");
        Tool("reply", new() { ["id"] = a1, ["text"] = "rien d'important" }, "antigravity");
        var (c2, a2) = Review("Tour 2 de relecture : relis src/a.cs:1 après correction.");
        Assert.Equal(2, iso.Box().Get(c2)!.ExtraObj["round"]!.GetValue<int>());
        Tool("reply", new() { ["id"] = c2, ["text"] = "- src/a.cs:6 gravité haute : la boucle ne sort toujours jamais quand la liste est vide.\n- src/a.cs:9 gravité basse : commentaire obsolète sur le format des dates." }, "codex");
        var round = Tool("summary", new() { ["topic"] = "revue-test", ["round"] = 2 }, "claude")["round"]!;
        Assert.Equal(1, round["new_total"]!.GetValue<int>());
        Assert.Equal(1, round["repeated_total"]!.GetValue<int>());
        Assert.Equal(1, round["pending"]!.GetValue<int>());
        Assert.Contains("format des dates", round["replies"]![0]!["new"]![0]!.ToString());
        // A final answer that expects nothing back closes the request here as it does for track.
        Tool("reply", new() { ["id"] = a2, ["text"] = "- src/a.cs:12 gravité basse : variable jamais lue dans la méthode Compter.", ["info"] = true }, "antigravity");
        Assert.Equal(2, Tool("summary", new() { ["topic"] = "revue-test", ["round"] = 2 }, "claude")["round"]!["new_total"]!.GetValue<int>());
        Assert.Equal(0, Tool("summary", new() { ["topic"] = "revue-test", ["round"] = 2 }, "claude")["round"]!["pending"]!.GetValue<int>());
    }

    [Fact]
    public void Stop_hook_wakes_the_host_with_the_answers_of_its_conversation()
    {
        string id = Tool("send", new() { ["to"] = "codex", ["text"] = "Question simple", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        string other = Tool("send", new() { ["to"] = "codex", ["text"] = "Autre conversation", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        string transcript = Path.Join(iso.Root, "conversation.jsonl");
        var use = new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_1", ["name"] = "mcp__plugin_nexus-relay_nexus-relay__send" }) } };
        var result = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "toolu_1", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"{{\"id\": \"{id}\"}}" }) }) } };
        File.WriteAllLines(transcript, [use.ToJsonString(), result.ToJsonString()]);
        Assert.Equal([id], HostRewake.Conversation(transcript).Sent);
        Assert.Contains(id, HostRewake.Conversation(transcript).Seen);   // rendered as "id": "…" by send's result
        var tracked = new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "toolu_2", ["content"] = $"{{\"replies\": [\"20261031T000000000-abcdef\"]}}" }) } };
        File.AppendAllLines(transcript, [tracked.ToJsonString()]);
        Assert.DoesNotContain("20261031T000000000-abcdef", HostRewake.Conversation(transcript).Seen);   // listed by track, never shown
        var readCall = new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_3", ["name"] = "mcp__nexus-relay__read", ["input"] = new JsonObject { ["id"] = "20261031T000000000-abcdef" } }) } };
        var readFailed = new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "toolu_3", ["is_error"] = true, ["content"] = "{\"id\": \"20261031T000000000-abcdef\"} connection refused" }) } };
        File.AppendAllLines(transcript, [readCall.ToJsonString(), readFailed.ToJsonString()]);
        Assert.DoesNotContain("20261031T000000000-abcdef", HostRewake.Conversation(transcript).Seen);   // asked for, never delivered
        File.AppendAllText(transcript, "{\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"toolu_1\",\"con");
        Assert.Equal([id], HostRewake.Conversation(transcript).Sent);   // a line still being written is skipped
        File.WriteAllLines(transcript, [use.ToJsonString(), result.ToJsonString()]);

        var box = iso.Box();
        Tool("reply", new() { ["id"] = id, ["text"] = "Réponse du pair" }, "codex");
        box.MarkRead(box.Replies(id)[0]);   // listed by another conversation's inbox: this one has not seen it
        Tool("reply", new() { ["id"] = other, ["text"] = "Pas pour cette conversation" }, "codex");
        string stop = new JsonObject { ["session_id"] = "conv-1", ["transcript_path"] = transcript, ["hook_event_name"] = "Stop" }.ToJsonString();
        var woken = Native.Run(["--await-replies", "claude"], stop);
        Assert.Equal(2, woken.Code);
        Assert.Contains("Réponse du pair", woken.Err);
        Assert.DoesNotContain("Pas pour cette conversation", woken.Err);
        Assert.False(box.IsRead(box.Replies(other)[0]));
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop).Code);   // already brought to this conversation
        Assert.Single(HostRewake.Pending(box, "claude", [id], new HashSet<string>()));
        Assert.Empty(HostRewake.Pending(box, "claude", [id], new HashSet<string> { box.Replies(id)[0].Id }));   // seen in the wake: nothing left to wait for
    }

    [Fact]
    public void A_reply_names_the_requesters_other_messages_of_the_topic_the_peer_never_read()
    {
        var box = iso.Box();
        string Send(string text, string topic = "non-lus", string to = "codex", bool info = false)
            => Tool("send", new() { ["to"] = to, ["text"] = text, ["topic"] = topic, ["info"] = info }, "claude")["id"]!.ToString();
        string[] Listed(JsonNode? node) => (node as JsonArray ?? []).Select(n => n!.ToString()).Order(StringComparer.Ordinal).ToArray();

        string first = Send("Première demande, jamais ouverte");
        string note = Send("Précision pour info, jamais ouverte", info: true);
        string opened = Send("Demande ouverte");
        Tool("read", new() { ["id"] = opened }, "codex");
        string withdrawn = Send("Demande retirée");
        Tool("cancel", new() { ["id"] = withdrawn }, "claude");
        Send("Autre sujet", topic: "ailleurs");
        Send("Pour l'autre pair", to: "antigravity");
        string ask = Send("La question à laquelle codex répond");
        string[] expected = new[] { first, note }.Order(StringComparer.Ordinal).ToArray();

        var reply = Tool("reply", new() { ["id"] = ask, ["text"] = "Réponse sans avoir lu le reste" }, "codex");
        Assert.Equal(expected, Listed(box.Get(reply["id"]!.ToString())!.ExtraObj["not_read"]));
        // Brought by the Stop hook, then by wait_reply and read: every way the requester gets the answer.
        var woken = Native.Run(["--await-replies", "claude"], Transcript(ask));
        Assert.Equal(2, woken.Code);
        Assert.Contains("codex n'a jamais lus", woken.Err);
        Assert.Contains(first, woken.Err);
        Assert.Contains(note, woken.Err);
        Assert.DoesNotContain(opened, woken.Err);
        Assert.Equal(expected, Listed(Tool("wait_reply", new() { ["id"] = ask, ["timeout_s"] = 1 }, "claude")["reply"]!["not_read"]));
        Assert.Equal(expected, Listed(Tool("read", new() { ["id"] = reply["id"]!.ToString() }, "claude")["message"]!["not_read"]));

        // Everything read: the next answer says nothing.
        Tool("read", new() { ["id"] = first }, "codex");
        Tool("inbox", new(), "codex");   // lists the info note: marked read
        string again = Send("Deuxième question");
        var clean = Tool("reply", new() { ["id"] = again, ["text"] = "Tout lu" }, "codex");
        Assert.Null(box.Get(clean["id"]!.ToString())!.ExtraObj["not_read"]);
        Assert.Null(Tool("wait_reply", new() { ["id"] = again, ["timeout_s"] = 1 }, "claude")["reply"]!["not_read"]);

        // A short list: the newest ones only.
        var many = Enumerable.Range(1, McpServer.NotReadLimit + 2).Select(i => { Thread.Sleep(2); return Send($"Note {i}", info: true); }).ToList();
        string third = Send("Troisième question");
        var capped = Tool("reply", new() { ["id"] = third, ["text"] = "Réponse" }, "codex");
        Assert.Equal(many.TakeLast(McpServer.NotReadLimit).Order(StringComparer.Ordinal), Listed(box.Get(capped["id"]!.ToString())!.ExtraObj["not_read"]));

        // A closed topic starts again from nothing: what was left unread before the close is not brought up again.
        Thread.Sleep(1100);
        Tool("close", new() { ["topic"] = "non-lus" }, "claude");
        Thread.Sleep(1100);
        string reopened = Send("Question après la clôture");
        var after = Tool("reply", new() { ["id"] = reopened, ["text"] = "Réponse" }, "codex");
        Assert.Null(box.Get(after["id"]!.ToString())!.ExtraObj["not_read"]);
    }

    private string Transcript(string id)
    {
        string path = Path.Join(iso.Root, $"conversation-{id}.jsonl");
        var use = new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_x", ["name"] = "mcp__nexus-relay__send" }) } };
        var result = new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "toolu_x", ["content"] = id }) } };
        File.WriteAllLines(path, [use.ToJsonString(), result.ToJsonString()]);
        return new JsonObject { ["session_id"] = "conv-" + id[^6..], ["transcript_path"] = path }.ToJsonString();
    }

    [Fact]
    public void A_request_closed_without_answer_wakes_the_host_once_and_an_info_answer_never()
    {
        var box = iso.Box();
        string halted = Tool("send", new() { ["to"] = "codex", ["text"] = "Arrêtée en route", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        box.Event(halted, "arrêt sur erreur", new JsonObject { ["reason"] = "tour arrêté sans réponse" });
        string stop = Transcript(halted);
        var first = Native.Run(["--await-replies", "claude"], stop);
        Assert.Equal(2, first.Code);
        Assert.Contains(halted, first.Err);
        Assert.Empty(HostRewake.Pending(box, "claude", [halted], new HashSet<string>()));
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop).Code);

        string closing = Tool("send", new() { ["to"] = "codex", ["text"] = "Accord final ?", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        Tool("reply", new() { ["id"] = closing, ["text"] = "Accord, rien à ajouter", ["info"] = true }, "codex");
        Assert.Empty(HostRewake.Pending(box, "claude", [closing], new HashSet<string>()));
    }

    [Fact]
    public void A_request_the_relay_gave_up_on_ends_the_stop_hooks_wait_as_it_ends_wait_reply()
    {
        // 21/12/2026: wait_reply answered "unavailable" at once, the Stop hook went on waiting up to 55 minutes.
        var box = iso.Box();
        string lost = Tool("send", new() { ["to"] = "antigravity", ["text"] = "Jamais prise", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        box.SetRingState(lost, new() { ["agent"] = "antigravity", ["attempt"] = 3, ["incident"] = "Unread after three wakes", ["incident_at"] = RelayBox.NowIso() });
        Assert.Equal("unavailable", Tool("wait_reply", new() { ["id"] = lost, ["timeout_s"] = 5 }, "claude")["status"]?.ToString());
        string stop = Transcript(lost);
        var woken = Native.Run(["--await-replies", "claude"], stop);
        Assert.Equal(2, woken.Code);
        Assert.Contains("Unread after three wakes", woken.Err);
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop).Code);   // said once
        // The answer that comes after all still reaches the conversation.
        Tool("reply", new() { ["id"] = lost, ["text"] = "Finalement, voici" }, "antigravity");
        var late = Native.Run(["--await-replies", "claude"], stop);
        Assert.Equal(2, late.Code);
        Assert.Contains("Finalement, voici", late.Err);
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop).Code);

        // Opened since its incident: the peer is working on it, nothing is given up.
        string slow = Tool("send", new() { ["to"] = "antigravity", ["text"] = "Prise tard", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        box.SetRingState(slow, new() { ["agent"] = "antigravity", ["attempt"] = 3, ["incident"] = "Unread after three wakes", ["incident_at"] = RelayBox.NowIso() });
        Assert.NotNull(McpServer.GivenUpReason(box, box.Get(slow)!));
        Tool("read", new() { ["id"] = slow }, "antigravity");
        Assert.Null(McpServer.GivenUpReason(box, box.Get(slow)!));
    }

    [Fact]
    public void An_agent_whose_app_is_not_installed_gets_nothing_and_no_review_is_widened_to_it()
    {
        var box = iso.Box();
        string before = Tool("send", new() { ["to"] = "codex", ["text"] = "Avant", ["topic"] = "absent" }, "claude")["id"]!.ToString();
        iso.Set("NEXUS_RELAY_ABSENT_AGENTS", "codex");

        var review = Tool("send", new() { ["to"] = "antigravity", ["text"] = "Relis src/a.cs:3", ["topic"] = "absent", ["review"] = true, ["repo"] = repo }, "claude");
        Assert.Equal("success", review["status"]?.ToString());
        Assert.Null(review["widened"]); Assert.Null(review["ids"]);
        foreach (JsonNode to in new JsonNode[] { "codex", new JsonArray("antigravity", "codex") })
        {
            int count = box.All().Count;
            var refused = Tool("send", new() { ["to"] = to, ["text"] = "Question", ["topic"] = "absent" }, "claude");
            Assert.Equal("error", refused["status"]?.ToString());
            Assert.Contains("n'est pas installée", refused["error"]?.ToString());
            Assert.Equal(count, box.All().Count);   // nothing half sent
        }
        Assert.False(RelayRuntime.NeedsWake(box.Get(before)!));
        Assert.Equal("unavailable", Tool("wait_reply", new() { ["id"] = before, ["timeout_s"] = 5 }, "claude")["status"]?.ToString());
        var status = Tool("status", new(), "claude");
        Assert.True(status["agents"]!["codex"]!["absent"]!.GetValue<bool>());
        Assert.Null(status["agents"]!["codex"]!["credits"]);
        Assert.DoesNotContain(status["selftest"]!.AsArray(), s => s!["to"]?.ToString() == "codex");
        Assert.NotNull(status["agents"]!["antigravity"]!["sidecar"]);
    }

    [Fact]
    public void Status_shows_recent_unanswered_incidents_only()
    {
        var box = iso.Box();
        string Lost(string text) { string id = Tool("send", new() { ["to"] = "antigravity", ["text"] = text, ["topic"] = "incidents" }, "claude")["id"]!.ToString(); box.SetRingState(id, new() { ["incident"] = "Unread after three wakes", ["incident_at"] = RelayBox.NowIso() }); return id; }
        string open = Lost("Sans réponse"), answered = Lost("Répondue");
        Tool("reply", new() { ["id"] = answered, ["text"] = "Voilà" }, "antigravity");
        string old = Lost("Ancienne");
        File.SetLastWriteTimeUtc(Path.Join(box.Root, "rings", old + ".json"), DateTime.UtcNow.AddDays(-4));
        Assert.Equal([open], Tool("status", new(), "claude")["incidents"]!.AsArray().Select(i => i!["id"]!.ToString()));
        // An old request whose incident is fresh (the PC stayed off for days, then the relay expired it) is shown.
        const string away = "20261020T063043070-6597c8";
        string source = Directory.EnumerateFiles(Path.Join(box.Root, "messages"), open + ".*.json").Single();
        var copy = RelayBox.ReadJson(source)!;
        copy["id"] = away; copy["created"] = "2026-10-20T06:30:43Z";
        RelayBox.WriteState(source.Replace(open, away), copy);
        box.SetRingState(away, new() { ["incident"] = "expirée", ["incident_at"] = RelayBox.NowIso() });
        Assert.Contains(away, Tool("status", new(), "claude")["incidents"]!.AsArray().Select(i => i!["id"]!.ToString()));
    }

    [Fact]
    public void Status_opens_a_ring_or_a_claim_again_only_once_it_was_written_again()
    {
        var box = iso.Box();
        string Sent(string text) => Tool("send", new() { ["to"] = "antigravity", ["text"] = text, ["topic"] = "relus" }, "claude")["id"]!.ToString();
        string[] Shown() => Tool("status", new(), "claude")["incidents"]!.AsArray().Select(i => i!["id"]!.ToString()).Order(StringComparer.Ordinal).ToArray();
        string rung = Sent("Sonnée"), claimed = Sent("Livrée"), pending = Sent("En cours de livraison");
        box.SetRingState(rung, new() { ["status"] = "handed" });
        Assert.True(box.Claim(claimed, 1, "sidecar")); box.SetClaim(claimed, 1, "sidecar", "delivered");
        Assert.True(box.Claim(pending, 1, "sidecar")); box.SetClaim(pending, 1, "sidecar", "submitting");
        Assert.Empty(Shown());

        // Other contents under the same dates: seen only if the files were opened again.
        string ring = Path.Join(box.Root, "rings", rung + ".json"), claim = box.ClaimPath(claimed, 1), folder = Path.GetDirectoryName(claim)!;
        DateTime ringAt = File.GetLastWriteTimeUtc(ring), folderAt = Directory.GetLastWriteTimeUtc(folder);
        File.WriteAllText(ring, """{"incident":"Unread after three wakes"}"""); File.SetLastWriteTimeUtc(ring, ringAt);
        File.WriteAllText(claim, """{"phase":"uncertain"}"""); Directory.SetLastWriteTimeUtc(folder, folderAt);
        Assert.Empty(Shown());

        // Written by the relay, they are; a delivery under way is read each time (its process may have ended).
        box.SetRingState(rung, new() { ["incident"] = "Unread after three wakes", ["incident_at"] = RelayBox.NowIso() });
        var submitting = RelayBox.ReadJson(box.ClaimPath(pending, 1))!; submitting["pid"] = int.MaxValue;
        string under = box.ClaimPath(pending, 1); var underAt = Directory.GetLastWriteTimeUtc(Path.GetDirectoryName(under)!);
        File.WriteAllText(under, submitting.ToJsonString()); Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(under)!, underAt);
        Assert.Equal(new[] { rung, pending }.Order(StringComparer.Ordinal), Shown());
        Assert.Equal(new[] { rung, pending }.Order(StringComparer.Ordinal), Shown());   // an incident stays shown
    }

    [Fact]
    public void Wakes_in_a_row_stop_short_of_Claude_Codes_cap_and_leave_the_answers_in_the_inbox()
    {
        // Claude Code 2.1.333: after eight stop-hook continuations in a row without a tool call, the next wake is dropped,
        // while the hook has already marked its answers read.
        var box = iso.Box();
        var env = new Dictionary<string, string?> { ["CLAUDE_CODE_STOP_HOOK_BLOCK_CAP"] = "3" };
        string ask = Tool("send", new() { ["to"] = "codex", ["text"] = "Question", ["topic"] = "reveil-plafond" }, "claude")["id"]!.ToString();
        Tool("reply", new() { ["id"] = ask, ["text"] = "Réponse tardive" }, "codex");
        string stop = Transcript(ask);
        var entry = JsonNode.Parse(stop)!;
        string session = entry["session_id"]!.ToString(), transcript = entry["transcript_path"]!.ToString();
        string lease = Path.Join(box.Root, "rewake", session + ".json");
        RelayBox.WriteState(lease, new JsonObject { ["turn"] = "old", ["delivered"] = new JsonArray(), ["streak"] = 2, ["offset"] = new FileInfo(transcript).Length, ["woken_at"] = Reservations.Now() + 5 });

        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop, env: env).Code);
        Assert.False(box.IsRead(box.Replies(ask)[0]));   // left for inbox() and the next prompt's notice
        var capped = box.State(HostRewake.CappedState)!;
        Assert.Equal(session, capped["session"]?.ToString());
        Assert.Equal(box.Replies(ask)[0].Id, capped["answers"]![0]!.ToString());
        Assert.Null(capped["resolved_at"]);

        // A tool call in the conversation resets the count: the next turn end wakes it.
        File.AppendAllLines(transcript, [new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_y", ["name"] = "Read" }) } }.ToJsonString()]);
        var woken = Native.Run(["--await-replies", "claude"], stop, env: env);
        Assert.Equal(2, woken.Code);
        Assert.Contains("Réponse tardive", woken.Err);
        Assert.Equal(1, RelayBox.ReadJson(lease)!["streak"]!.GetValue<int>());
        Assert.NotNull(box.State(HostRewake.CappedState)!["resolved_at"]);
        Assert.True(HostRewake.ToolCallSince(transcript, 0));
        Assert.False(HostRewake.ToolCallSince(transcript, new FileInfo(transcript).Length));
        // So does the user's prompt: the notice hook leaves its mark.
        Assert.Equal(0, Native.Run(["--notice"], new JsonObject { ["session_id"] = session, ["hook_event_name"] = "UserPromptSubmit" }.ToJsonString()).Code);
        Assert.True(File.Exists(HostRewake.PromptMark(box, session)));
    }

    [Fact]
    public void Stop_hook_shows_the_outcome_in_English()
    {
        string id = Tool("send", new() { ["to"] = "codex", ["text"] = "Question", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        Tool("reply", new() { ["id"] = id, ["text"] = "Not mine", ["state"] = "refused" }, "codex");
        var woken = Native.Run(["--await-replies", "claude"], Transcript(id), env: new Dictionary<string, string?> { ["NEXUS_RELAY_LANG"] = "en" });
        Assert.Equal(2, woken.Code);
        Assert.Contains(", state: refused)", woken.Err);
    }

    [Fact]
    public void Host_rewake_under_host_all_wakes_claude_on_answers()
    {
        var box = iso.Box();
        string sent = Tool("send", new() { ["to"] = "codex", ["text"] = "Attente d'accord", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        Tool("reply", new() { ["id"] = sent, ["text"] = "Réponse arrivée" }, "codex");
        string stop = Transcript(sent);
        var env = new Dictionary<string, string?> { ["NEXUS_RELAY_HOST"] = "all" };

        // 1. Premier réveil : réveille avec code 2 et "reply"
        var res = Native.Run(["--await-replies", "claude"], stop, env: env);
        Assert.Equal(2, res.Code);
        Assert.Contains("reply", res.Err);

        // 2. Déjà vu / réveillé une seule fois : un second appel immédiat ne resonne pas
        var second = Native.Run(["--await-replies", "claude"], stop, env: env);
        Assert.Equal(0, second.Code);

        // 3. Info reply : ne réveille jamais
        string infoReq = Tool("send", new() { ["to"] = "codex", ["text"] = "Pour info", ["topic"] = "reveil-test" }, "claude")["id"]!.ToString();
        Tool("reply", new() { ["id"] = infoReq, ["text"] = "Bien reçu", ["info"] = true }, "codex");
        string stopInfo = Transcript(infoReq);
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stopInfo, env: env).Code);

        // 4. Conversation étrangère : ne réveille pas
        string foreignReq = Tool("send", new() { ["to"] = "codex", ["text"] = "Autre conversation", ["topic"] = "reveil-autre" }, "claude")["id"]!.ToString();
        Tool("reply", new() { ["id"] = foreignReq, ["text"] = "Réponse autre" }, "codex");
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], stop, env: env).Code);
    }

    [Fact]
    public void Relay_host_respects_env_then_settings_then_default()
    {
        string settingsDir = Path.Join(iso.Home, ".nexus", "nexus-relay");
        Directory.CreateDirectory(settingsDir);
        string settingsFile = Path.Join(settingsDir, "settings.json");

        var originalEnv = Environment.GetEnvironmentVariable("NEXUS_RELAY_HOST");
        try
        {
            // 1. Priorité env face à un réglage local contradictoire
            File.WriteAllText(settingsFile, """{"host": "codex"}""");
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", "antigravity");
            Assert.Equal("antigravity", RelayPaths.RelayHost());

            // 2. Normalisation des alias d'environnement
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", "trinite");
            Assert.Equal("all", RelayPaths.RelayHost());
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", "peers");
            Assert.Equal("all", RelayPaths.RelayHost());
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", "*");
            Assert.Equal("all", RelayPaths.RelayHost());

            // 3. Env absent / vide : repli sur le réglage local
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", null);
            File.WriteAllText(settingsFile, """{"host": "codex"}""");
            Assert.Equal("codex", RelayPaths.RelayHost());
            File.WriteAllText(settingsFile, """{"host": "all"}""");
            Assert.Equal("all", RelayPaths.RelayHost());

            // 4. Settings invalide ou absent : repli sur le défaut all (1.12.2)
            File.WriteAllText(settingsFile, """{"host": "inconnu"}""");
            Assert.Equal("all", RelayPaths.RelayHost());
            File.Delete(settingsFile);
            Assert.Equal("all", RelayPaths.RelayHost());

            // 5. Env vide avec settings absent : défaut all
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", "   ");
            Assert.Equal("all", RelayPaths.RelayHost());
        }
        finally
        {
            Environment.SetEnvironmentVariable("NEXUS_RELAY_HOST", originalEnv);
            if (File.Exists(settingsFile)) File.Delete(settingsFile);
        }
    }

    [Fact]
    public void The_repository_named_in_the_text_anchors_relative_citations()
    {
        var sent = Tool("send", new() { ["to"] = "codex", ["text"] = $"Relis le dépôt {repo}, surtout src/a.cs:2.", ["topic"] = "revue-test", ["review"] = true }, "claude");
        var snapshot = iso.Box().Get(sent["id"]!.ToString())!.ExtraObj["snapshot"]!;
        Assert.Null(Tool("read", new() { ["id"] = sent["id"]!.ToString() }, "codex")["message"]!["project_root"]);
        Assert.Equal(Path.GetFullPath(repo), snapshot["repo"]!.ToString(), ignoreCase: true);
        Assert.Single(snapshot["files"]!.AsObject());
    }

    [Theory]
    [InlineData(".mcp.json")]
    [InlineData(".claude-plugin/plugin.json")]
    [InlineData("./.mcp.json")]
    public void A_partial_path_that_starts_with_a_dot_is_found(string cited)
    {
        string file = Path.Join(repo, "plugin", cited);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{}");
        Assert.Equal(Path.GetFullPath(file), Assert.Single(ReviewChecks.Resolve(cited, repo)!), ignoreCase: true);
        Assert.Empty(ReviewChecks.Resolve("mcp.json", repo)!);
    }

    [Fact]
    public void Citation_parser_keeps_files_and_skips_code_and_ports()
    {
        string spaced = Path.Join(iso.Root, "Mon Projet", "src", "b.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(spaced)!);
        File.WriteAllLines(spaced, ["un", "deux"]);
        var found = ReviewChecks.Citations($"`response.status:500`, item.count:0, api.v1:8080, 12:30, {spaced}:2 et .gitignore:4, Dockerfile:3, README:9, src/a.cs:0")
            .Select(c => c.ToString()).ToList();
        Assert.Equal([$"{spaced}:2", ".gitignore:4", "Dockerfile:3", "README:9", "src/a.cs:0"], found);
        Assert.Empty(ReviewChecks.MissingCitations($"{spaced}:2 gravité basse", repo));
        var named = ReviewChecks.Citations(@"`C:\inexistant\Mon a.cs:3`").Single();   // explicit path kept as written
        Assert.Equal(@"C:\inexistant\Mon a.cs", named.Path);
        Assert.Empty(ReviewChecks.MissingCitations(@"`C:\inexistant\Mon a.cs:3`", repo));   // unchecked, not redirected to src/a.cs
        Assert.Equal($"{repo} a.cs", ReviewChecks.Citations($"`{repo} a.cs:3`").Single().Path);   // quoted: kept even after an existing folder
        Assert.Equal("a.cs", ReviewChecks.Citations($"Dépôt {repo}, voir a.cs:3").Single().Path);   // prose after a folder: its last word
        var bad = ReviewChecks.MissingCitations("src/a.cs:0 et Dockerfile:3", repo);
        Assert.Equal(2, bad.Count);
        Assert.Contains("commencent à 1", bad[0]);
        Assert.Contains("introuvable", bad[1]);
    }
}
