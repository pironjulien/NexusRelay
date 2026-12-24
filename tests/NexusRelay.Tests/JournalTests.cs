using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>
/// Common journal (NexusShared/journal/FORMAT.md v1): every relay action writes one line, so that the journal can no
/// longer go silent (it did from 30/10 to 08/11 after the move to the native engine). Never the text of a message.
/// </summary>
public sealed class JournalTests : IDisposable
{
    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();

    private static JsonObject Tool(string name, JsonObject args, string agent) => McpServer.CallToolPayload(name, args, agent);

    private List<JsonObject> Lines(string agent)
    {
        string file = Path.Join(iso.Root, "journal", "relay", agent, $"{DateTime.UtcNow:yyyy-MM}.jsonl");
        return File.Exists(file) ? File.ReadAllLines(file).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList() : [];
    }

    private static void AssertFormat(JsonObject line, string agent, string action, string issue)
    {
        Assert.Equal(1, line["v"]!.GetValue<int>());
        Assert.Equal(agent, line["agent"]!.ToString());
        Assert.Equal(RelayPaths.Version, line["outil"]!.ToString());
        Assert.Equal(action, line["action"]!.ToString());
        Assert.Equal(issue, line["issue"]!.ToString());
        Assert.True(line.ContainsKey("ms") && line.ContainsKey("erreur") && line.ContainsKey("appel") && line.ContainsKey("app"));
        Assert.True(line["ms"] is null || line["ms"]!.GetValue<int>() >= 0);
        Assert.True(DateTimeOffset.TryParse(line["ts"]!.ToString(), out _));
    }

    [Fact]
    public void Send_read_reply_wait_and_errors_each_write_one_common_line_without_message_text()
    {
        const string secret = "Texte secret du message";
        var sent = Tool("send", new() { ["to"] = "codex", ["text"] = secret, ["topic"] = "journal-test" }, "claude");
        string id = sent["id"]!.ToString();
        Tool("read", new() { ["id"] = id }, "codex");
        Tool("reply", new() { ["id"] = id, ["text"] = secret + " (réponse)" }, "codex");
        Tool("wait_reply", new() { ["id"] = id, ["timeout_s"] = 1 }, "claude");
        Tool("read", new() { ["id"] = "20261108T000000000-abcdef" }, "claude");

        var claude = Lines("claude"); var codex = Lines("codex");
        Assert.Equal(["send", "wait_reply", "read"], claude.Select(l => l["action"]!.ToString()));
        Assert.Equal(["read", "reply"], codex.Select(l => l["action"]!.ToString()));
        AssertFormat(claude[0], "claude", "send", "✓");
        Assert.Equal("codex", claude[0]["app"]!.ToString());
        Assert.Equal(id, claude[0]["appel"]!.ToString());
        AssertFormat(claude[1], "claude", "wait_reply", "✓");
        AssertFormat(claude[2], "claude", "read", "✗");
        Assert.Equal("message 20261108T000000000-abcdef introuvable", claude[2]["erreur"]!.ToString());
        AssertFormat(codex[1], "codex", "reply", "✓");
        Assert.Equal("claude", codex[1]["app"]!.ToString());
        Assert.Equal(id, codex[1]["appel"]!.ToString());
        Assert.DoesNotContain(claude.Concat(codex), l => l.ToJsonString().Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Wait_timeout_is_unknown_and_failed_wake_is_a_failure_with_its_short_cause()
    {
        var sent = Tool("send", new() { ["to"] = "antigravity", ["text"] = "Sans réponse", ["topic"] = "journal-test" }, "claude");
        Tool("wait_reply", new() { ["id"] = sent["id"]!.ToString(), ["timeout_s"] = 1 }, "claude");
        var wait = Lines("claude").Last();
        AssertFormat(wait, "claude", "wait_reply", "~");
        Assert.Equal("délai dépassé", wait["erreur"]!.ToString());

        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox();
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("failed", "Codex ne répond pas (appli figée)"), () => { });
        var request = box.Post("claude", "codex", "Réveille-toi", "journal-wake");
        runtime.Recover(); runtime.Step("codex");
        var wake = Lines("claude").Last();
        AssertFormat(wake, "claude", "wake", "✗");
        Assert.Equal("codex", wake["app"]!.ToString());
        Assert.Equal(request.Id, wake["appel"]!.ToString());
        Assert.Equal("appli figée", wake["erreur"]!.ToString());
    }

    [Fact]
    public void A_busy_topic_chat_is_journaled_as_a_busy_peer_and_a_wait_on_a_reply_is_refused()
    {
        // 2026-12-01: "Topic chat is still working" was journaled as "chat introuvable", and Codex waited 5 minutes on the id
        // of its own reply, which never gets an answer.
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox();
        using var runtime = new RelayRuntime(box, (_, _, _) => AppTransport.Result("deferred", "Topic chat is still working"), () => { });
        var request = box.Post("claude", "codex", "Réveille-toi", "journal-busy");
        runtime.Recover(); runtime.Step("codex");
        Assert.Equal("pair occupé", Lines("claude").Last()["erreur"]!.ToString());

        var sent = Tool("send", new() { ["to"] = "codex", ["text"] = "Question", ["topic"] = "journal-busy" }, "claude");
        var reply = Tool("reply", new() { ["id"] = sent["id"]!.ToString(), ["text"] = "Réponse" }, "codex");
        var waited = Tool("wait_reply", new() { ["id"] = reply["id"]!.ToString(), ["timeout_s"] = 1 }, "codex");
        string answer = string.Join(" ", waited.Select(p => p.Value?.ToString()));
        Assert.True(answer.Contains("ta réponse", StringComparison.Ordinal) || answer.Contains("your reply", StringComparison.Ordinal), answer);
    }

    [Fact]
    public void Edit_guard_refusals_failed_leases_and_failed_hooks_are_journaled_without_paths()
    {
        // Audit of 2026-12-01: the edit guard never wrote the common journal, not even a refusal; a failed hook (edit
        // guard, background wait for replies, unread notice) only wrote to a stderr nobody reads.
        // A lease that cannot be written lets the edit through and says so (before any reservation: a path that cannot be
        // compared with one would fail the guard earlier, journaled below as a failed hook).
        Assert.Null(EditGuard.Decide("antigravity", [Path.Join(iso.Root, "bad\u0001name.py")], new RelayBox()));
        var lease = Lines("antigravity").Last();
        AssertFormat(lease, "antigravity", "edit_guard", "✗");
        Assert.Equal("bail non écrit", lease["erreur"]!.ToString());
        string secretFile = Path.Join(iso.Root, "dossier-prive", "secret.py");
        Tool("reserve", new() { ["paths"] = new JsonArray(secretFile), ["reason"] = "raison privee" }, "claude");
        var refused = Native.Run(["--edit-guard", "codex"], new JsonObject { ["session_id"] = "s1", ["tool_name"] = "apply_patch", ["tool_input"] = new JsonObject { ["command"] = $"*** Update File: {secretFile}\n@@\n" } }.ToJsonString());
        Assert.Equal("deny", JsonNode.Parse(refused.Out)!["hookSpecificOutput"]?["permissionDecision"]?.ToString());
        var refusal = Lines("codex").Last();
        AssertFormat(refusal, "codex", "edit_guard", "refus");
        Assert.Equal("claude", refusal["app"]!.ToString());
        Assert.Equal("fichier réservé", refusal["erreur"]!.ToString());


        // An edit hook that fails lets the edit through (empty answer, exit 0) and is journaled with the exception's type.
        var broken = Native.Run(["--edit-guard", "codex"], "{ pas du json");
        Assert.Equal(0, broken.Code);
        Assert.Equal("", broken.Out.Trim());
        var failure = Lines("codex").Last();
        AssertFormat(failure, "codex", "edit_guard", "✗");
        Assert.StartsWith("Json", failure["erreur"]!.ToString(), StringComparison.Ordinal);

        iso.Set("NEXUS_RELAY_HOST", "all");
        Assert.Equal(0, Native.Run(["--await-replies", "claude"], "{ pas du json").Code);
        AssertFormat(Lines("claude").Last(), "claude", "await_replies", "✗");
        Assert.Equal(0, Native.Run(["--notice"], "{ pas du json").Code);
        AssertFormat(Lines("claude").Last(), "claude", "notice", "✗");
        Assert.StartsWith("Json", Lines("claude").Last()["erreur"]!.ToString(), StringComparison.Ordinal);

        string all = string.Join("\n", Lines("claude").Concat(Lines("codex")).Concat(Lines("antigravity")).Select(l => l.ToJsonString()));
        Assert.DoesNotContain("secret", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privee", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("name.py", all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_wake_that_throws_leaves_its_event_journal_line_and_a_bounded_failure_history_shown_by_status()
    {
        // Audit of 2026-12-01: a wake that threw left no event and no journal line, last_wake was overwritten by the next
        // wake and bell.errors cleared by the next success, so a failure seen by nobody left no trace.
        iso.Set("NEXUS_RELAY_HOST", "claude");
        var box = new RelayBox();
        var request = box.Post("claude", "codex", "Réveille-toi", "journal-throw");
        using (var throwing = new RelayRuntime(box, (_, _, _) => throw new IOException("fixture: app gone"), () => { }))
        {
            throwing.Recover();
            Assert.Throws<IOException>(() => throwing.Step("codex"));
        }
        var wake = Lines("claude").Last();
        AssertFormat(wake, "claude", "wake", "✗");
        Assert.Equal(request.Id, wake["appel"]!.ToString());
        Assert.Equal("IOException", wake["erreur"]!.ToString());
        var evt = box.Events(request.Id).Last(e => e["kind"]?.ToString() == "réveil");
        Assert.Equal("failed", evt["status"]?.ToString());
        Assert.Equal("exception", evt["via"]?.ToString());
        Assert.Equal("failed", box.State("wake-codex")?["holds"]?["journal-throw"]?["status"]?.ToString());

        // The next success overwrites last_wake; the failure stays in status().failures.
        using (var working = new RelayRuntime(box, (_, _, _) => AppTransport.Result("started"), () => { }))
        {
            box.Post("claude", "codex", "Encore", "journal-ok");
            working.Recover(); working.Step("codex");
        }
        var status = Tool("status", new(), "claude");
        var failures = status["failures"]!.AsArray();
        var first = failures.Single()!;
        Assert.Equal("wake", first["kind"]?.ToString());
        Assert.Equal("codex", first["agent"]?.ToString());
        Assert.Equal("journal-throw", first["topic"]?.ToString());
        Assert.StartsWith("IOException", first["reason"]?.ToString(), StringComparison.Ordinal);
        Assert.NotNull(status["logs"]);

        // Bounded: 20 entries, newest first; the same failure again counts instead of pushing the others out.
        for (int i = 0; i < 25; i++)
            RelayRuntime.RememberFailure(box, new JsonObject { ["kind"] = "wake", ["agent"] = "antigravity", ["status"] = "failed", ["reason"] = $"cause {i}" });
        RelayRuntime.RememberFailure(box, new JsonObject { ["kind"] = "wake", ["agent"] = "antigravity", ["status"] = "failed", ["reason"] = "cause 24" });
        var kept = Tool("status", new(), "claude")["failures"]!.AsArray();
        Assert.Equal(RelayRuntime.FailureHistory, kept.Count);
        Assert.Equal("cause 24", kept[0]!["reason"]?.ToString());
        Assert.Equal(2, kept[0]!["count"]!.GetValue<int>());
        Assert.Equal("cause 5", kept[^1]!["reason"]?.ToString());
    }

    [Fact]
    public void Daemon_log_lines_are_dated_and_each_start_and_exit_says_its_code()
    {
        string spec = Path.Join(iso.Root, "spec.json");
        File.WriteAllText(spec, new JsonObject { ["exe"] = "cmd.exe", ["port"] = 1, ["args"] = new JsonArray("/d", "/c", "echo daemon-line& exit 3") }.ToJsonString());
        double t = 0;
        DaemonSupervisor.Run(spec, sleep: _ => { }, clock: () => t += 1, rounds: 1);
        var lines = File.ReadAllLines(Path.Join(DaemonSupervisor.StateDir(), "daemon.log"));
        Assert.All(lines, l => Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} ", l));
        Assert.Contains(lines, l => l.Contains("supervisor: daemon started, pid", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.EndsWith(" daemon-line", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("daemon exited with code 3", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Quota épuisé à 100 % used", "quota")]
    [InlineData("Request timed out after 30 s", "délai dépassé")]
    [InlineData("Erreur inattendue : « texte du pair »", "Erreur inattendue")]
    // An apostrophe inside a word is no quote; a quoted value is still cut.
    [InlineData("L'accès au fichier est refusé : C:\\prive.txt", "L'accès au fichier est refusé")]
    [InlineData("Valeur 'texte du pair' refusée", "Valeur")]
    // Refused calls (journal of 22/12/2026: "attachment refused", "send"): the reason, never the file's name, which picks no label.
    [InlineData("attachment refused: file with several names (hard link) (quota.txt)", "lien dur")]
    [InlineData("pièce jointe refusée : fichier à plusieurs noms (lien dur) (prive.txt)", "lien dur")]
    [InlineData("attachment refused: network share (secrets vault.txt)", "partage réseau")]
    [InlineData("pièce jointe refusée : partage réseau (prive.txt)", "partage réseau")]
    [InlineData("attachment refused: secrets vault (timeout.txt)", "coffre de secrets")]
    [InlineData("pièce jointe refusée : coffre de secrets (prive.txt)", "coffre de secrets")]
    [InlineData("send: to is required", "argument invalide")]
    [InlineData("send : due_min doit être integer, pas String", "argument invalide")]
    [InlineData("wait_reply: unknown argument user (known: id, timeout_s)", "argument invalide")]
    public void Causes_are_short_and_never_carry_screen_or_message_text(string reason, string expected)
        => Assert.Equal(expected, Journal.Cause(reason));
}
