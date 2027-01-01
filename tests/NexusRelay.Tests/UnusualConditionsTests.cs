using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace NexusRelay.Tests;

/// <summary>Files held by another program, clients that leave, an engine that does not start: found on 26/12/2026.</summary>
public sealed class UnusualConditionsTests : IDisposable
{
    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();

    /// <summary>What an antivirus or a backup does: the file is open, shared with nobody, for a moment.</summary>
    private static Task Hold(string path, int milliseconds)
    {
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        return Task.Run(() => { Thread.Sleep(milliseconds); held.Dispose(); });
    }

    [Fact]
    public async Task A_client_that_leaves_before_being_accepted_does_not_end_the_daemon()
    {
        using var daemon = new Daemon();
        for (int round = 0; round < 20 && !daemon.Process.HasExited; round++)
        {
            await Task.WhenAll(Enumerable.Range(0, 200).Select(async i =>
            {
                using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { LingerState = new(true, 0) };
                try
                {
                    var connecting = client.ConnectAsync(IPAddress.Loopback, daemon.Port);
                    if (i % 2 == 0) await connecting;
                    client.Close(0);   // a reset, not a goodbye
                    await connecting;
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { /* That client left. */ }
            }));
        }
        Assert.False(daemon.Process.HasExited);
        Assert.True(daemon.Health().IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_reservation_whose_file_is_held_for_a_moment_still_refuses_the_edit()
    {
        var box = iso.Box();
        string file = Path.Join(iso.Root, "projet", "a.cs");
        string id = Reservations.Reserve(box, "codex", [file], "chantier")["id"]!.ToString();
        var release = Hold(Path.Join(box.Root, "reservations", id + ".json"), 80);
        string? refusal = EditGuard.Decide("claude", [file], box, "conversation-a", "call-1");
        await release;
        Assert.NotNull(refusal);
    }

    [Fact]
    public async Task A_state_held_for_a_moment_is_completed_not_replaced()
    {
        var box = iso.Box();
        string workspace = Path.Join(iso.Root, "codex-projet");
        CodexSpace.RememberStarted("premier", "11111111-1111-1111-1111-111111111111", workspace, box);
        var release = Hold(Path.Join(box.Root, "state", "codex-owned.json"), 80);
        CodexSpace.RememberStarted("second", "22222222-2222-2222-2222-222222222222", workspace, box);
        await release;
        Assert.Equal(2, box.State("codex-owned")!["threads"]!.AsObject().Count);
    }

    [Fact]
    public async Task A_message_whose_new_file_is_held_for_a_moment_is_sent()
    {
        var box = iso.Box();
        string messages = Path.Join(box.Root, "messages");
        Directory.CreateDirectory(messages);
        using var done = new CancellationTokenSource();
        int caught = 0;
        var scanned = new HashSet<string>();   // each file once, as a scanner does
        var scanner = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
                foreach (string file in Directory.EnumerateFiles(messages, "*.tmp").Where(f => !scanned.Contains(f)))
                    try { using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); scanned.Add(file); caught++; Thread.Sleep(60); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Already renamed. */ }
        }, TestContext.Current.CancellationToken);
        string text = new('x', RelayBox.MaxText);
        for (int i = 0; i < 40 && caught < 3; i++) box.Post("claude", "codex", text, "retenu");
        await done.CancelAsync();
        await scanner;
        Assert.True(caught > 0, "the scanner never held a file: nothing was tested");
        Assert.Empty(Directory.EnumerateFiles(messages, "*.tmp"));
    }

    [Fact]
    public void A_second_file_of_the_same_name_is_still_refused_at_once()
    {
        string path = Path.Join(iso.Root, "one.json");
        RelayBox.WriteNew(path, new JsonObject { ["n"] = 1 });
        Assert.Throws<RelayError>(() => RelayBox.WriteNew(path, new JsonObject { ["n"] = 2 }));
        Assert.Equal("1", RelayBox.ReadJson(path)!["n"]!.ToString());
    }

    [Fact]
    public async Task A_state_that_stays_held_is_left_as_it_is_rather_than_replaced()
    {
        var box = iso.Box();
        string workspace = Path.Join(iso.Root, "codex-projet");
        CodexSpace.RememberStarted("premier", "11111111-1111-1111-1111-111111111111", workspace, box);
        var release = Hold(Path.Join(box.Root, "state", "codex-owned.json"), 600);   // read again for 0.3 s; the write alone would pass
        Assert.Throws<IOException>(() => CodexSpace.RememberStarted("second", "22222222-2222-2222-2222-222222222222", workspace, box));
        await release;
        Assert.Contains("11111111-1111-1111-1111-111111111111", box.State("codex-owned")!["threads"]!.AsObject().Select(t => t.Key));
    }

    /// <summary>A question of Claude's, and its Stop hook waiting for the answer.</summary>
    private (RelayBox Box, RelayMessage Ask, Task<Ran> Hook, string Lease) WaitingHook()
    {
        var box = iso.Box();
        var ask = box.Post("claude", "codex", "Question", "retenu");
        string transcript = Path.Join(iso.Root, "transcript.jsonl");
        File.WriteAllLines(transcript,
        [
            new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "t1", ["name"] = "mcp__nexus-relay__send" }) } }.ToJsonString(),
            new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "t1", ["content"] = ask.Id }) } }.ToJsonString(),
        ]);
        var hook = Task.Run(() => Native.Run(["--await-replies", "claude"], new JsonObject { ["session_id"] = "tenue", ["transcript_path"] = transcript }.ToJsonString()));
        string lease = Path.Join(box.Root, "rewake", "tenue.json");
        Wait.Until(() => File.Exists(lease), 20, "the hook's lease");
        return (box, ask, hook, lease);
    }

    [Fact]
    public async Task The_Stop_hook_keeps_waiting_while_another_program_holds_its_lease()
    {
        var (box, ask, hook, lease) = WaitingHook();
        await Hold(lease, 5000);   // longer than two of its looks and their retries
        Assert.False(hook.IsCompleted, "the hook gave up");
        box.Post("codex", "claude", "Réponse", "retenu", replyTo: ask.Id);
        var ran = await hook;
        Assert.True(ran.Code == 2, $"{ran.Code} {ran.Err}");
        Assert.Contains("Réponse", ran.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_that_arrives_while_the_lease_is_held_still_wakes_the_conversation()
    {
        var (box, ask, hook, lease) = WaitingHook();
        var release = Hold(lease, 8000);   // still held when the hook has shown the answer and writes its lease
        var answer = box.Post("codex", "claude", "Réponse", "retenu", replyTo: ask.Id);
        var ran = await hook;
        Assert.False(release.IsCompleted, "the lease was free again: nothing was tested");
        await release;
        Assert.True(ran.Code == 2, $"{ran.Code} {ran.Err}");
        Assert.Contains("Réponse", ran.Err, StringComparison.Ordinal);
        Assert.True(box.IsRead(answer));
    }

    [Fact]
    public async Task An_answer_that_cannot_be_marked_read_still_wakes_the_conversation()
    {
        var (box, ask, hook, _) = WaitingHook();
        string marks = Path.Join(box.Root, "read", "claude");
        Directory.CreateDirectory(Path.GetDirectoryName(marks)!);
        File.WriteAllText(marks, "");   // a file where the folder of the marks goes: no mark can be written
        box.Post("codex", "claude", "Réponse", "retenu", replyTo: ask.Id);
        var ran = await hook;
        Assert.True(ran.Code == 2, $"{ran.Code} {ran.Err}");
        Assert.Contains("Réponse", ran.Err, StringComparison.Ordinal);
    }

    private string Spec(string exe, params string[] args)
    {
        string spec = Path.Join(iso.Root, "spec.json");
        File.WriteAllText(spec, new JsonObject { ["exe"] = exe, ["port"] = 1, ["args"] = new JsonArray(args.Select(a => (JsonNode)a).ToArray()) }.ToJsonString());
        return spec;
    }

    [Fact]
    public void The_supervisor_tries_again_an_engine_that_does_not_start()
    {
        string spec = Spec(Path.Join(iso.Root, "absent.exe"));
        var pauses = new List<double>();
        DaemonSupervisor.Run(spec, sleep: s =>
        {
            pauses.Add(s);
            if (pauses.Count == 2) Spec("cmd.exe", "/d", "/c", "echo back& rem");   // the engine is there again
        }, rounds: 3);
        string log = File.ReadAllText(Path.Join(DaemonSupervisor.StateDir(), "daemon.log"));
        Assert.Contains("daemon not started", log, StringComparison.Ordinal);
        Assert.Contains(" back", log, StringComparison.Ordinal);
        Assert.Equal([2.0, 4.0], pauses.Take(2));
    }

    [Fact]
    public void A_daemon_that_ran_for_long_is_started_again_without_the_pauses_of_earlier_failures()
    {
        string spec = Spec("cmd.exe", "/d", "/c", "exit 1");
        var pauses = new List<double>(); double now = 0;
        DaemonSupervisor.Run(spec, sleep: pauses.Add, clock: () => pauses.Count < 2 ? now : now += 3600, rounds: 3);
        Assert.Equal([2.0, 4.0, 2.0], pauses.Take(3));
    }

    [Fact]
    public void The_supervisor_does_not_wait_for_a_program_the_daemon_left_running()
    {
        // ping stands for a command Codex started: it inherits the daemon's output and outlives it.
        string spec = Spec("cmd.exe", "/d", "/c", "start /b ping -n 21 127.0.0.1& exit 0& rem");
        var watch = Stopwatch.StartNew();
        DaemonSupervisor.Run(spec, sleep: _ => { }, rounds: 1);
        Assert.True(watch.Elapsed.TotalSeconds < 12, $"followed for {watch.Elapsed.TotalSeconds:0} s after the daemon ended");
        Assert.Contains("daemon exited with code 0", File.ReadAllText(Path.Join(DaemonSupervisor.StateDir(), "daemon.log")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_supervisor_never_starts_a_second_daemon_while_the_first_runs()
    {
        // The log opens but refuses every write, as on a full disk.
        string log = Path.Join(DaemonSupervisor.StateDir(), "daemon.log"), trace = Path.Join(iso.Root, "trace.txt");
        Directory.CreateDirectory(DaemonSupervisor.StateDir());
        File.WriteAllText(log, "");
        using var full = new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        full.Lock(0, long.MaxValue);
        string spec = Spec("cmd.exe", "/d", "/c", $"echo start>>{trace}& echo said& ping -n 4 127.0.0.1 >nul& echo end>>{trace}& rem");
        DaemonSupervisor.Run(spec, sleep: _ => { }, rounds: 2);
        Assert.Equal(["start", "end", "start", "end"], File.ReadAllLines(trace));
    }

    [Fact]
    public void An_English_relay_says_the_Antigravity_quota_and_prompt_in_English()
    {
        iso.Set("NEXUS_RELAY_LANG", "en");
        var box = iso.Box();
        box.SetState("antigravity-usage", new JsonObject
        {
            ["status"] = "success", ["read_at"] = RelayBox.NowIso(),
            ["limits"] = new JsonArray(new JsonObject { ["family"] = "Gemini", ["remaining_pct"] = 3 }),
        });
        string reason = AppSessions.AntigravityQuota(box)!;
        Assert.Equal("Antigravity quota: 3% left (Gemini)", reason);
        Assert.Equal("quota", Journal.Cause(reason));
        var info = box.Post("claude", "antigravity", "Context", "langue", info: true);
        Assert.DoesNotMatch("réponse|Serveur|Appels", NativeSidecar.Prompt([info]));
    }

    /// <summary>Antigravity names a plugin's server "plugin_server"; told "nexus-relay", it looked for the tools in a folder
    /// that is not there (01/01/2027: 51 calls under the short name, 367 under the right one).</summary>
    [Fact]
    public void A_wake_gives_Antigravity_the_calls_under_the_name_it_knows_the_server_by()
    {
        iso.Set("NEXUS_RELAY_LANG", "en");
        var box = iso.Box();
        RelayMessage ask = box.Post("claude", "antigravity", "Question", "noms"), info = box.Post("claude", "antigravity", "Context", "noms", info: true);
        string prompt = NativeSidecar.Prompt([ask, info]);
        foreach (string call in new[]
        {
            $$"""ToolName="read", Arguments={"id":"{{ask.Id}}"})""", $$"""ToolName="read", Arguments={"id":"{{info.Id}}"})""",
            $$"""ToolName="reply", Arguments={"id":"{{ask.Id}}","text":"…","state":"done"})""", $$"""ToolName="progress", Arguments={"id":"{{ask.Id}}","note":"…"})""",
        }) Assert.Contains("call_mcp_tool(ServerName=\"nexus-relay_nexus-relay\", " + call, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reply\"", NativeSidecar.Prompt([info]), StringComparison.Ordinal);   // nothing to answer
        // Two requests in one wake: a reply for each, or the second, read too, would be left without one.
        var second = box.Post("claude", "antigravity", "Other question", "noms");
        string both = NativeSidecar.Prompt([ask, second]);
        foreach (string id in new[] { ask.Id, second.Id })
            foreach (string tool in new[] { "reply", "progress" }) Assert.Contains($$"""ToolName="{{tool}}", Arguments={"id":"{{id}}",""", both, StringComparison.Ordinal);

        // Declared in the global file only: the short name. With the plugin too, the plugin's.
        string config = Path.Join(iso.Gemini, "config"), plugin = Path.Join(config, "plugins", "nexus-relay");
        Directory.CreateDirectory(plugin);
        File.WriteAllText(Path.Join(config, "mcp_config.json"), """{"mcpServers":{"nexus-relay":{"serverUrl":"http://127.0.0.1:16181/mcp"}}}""");
        Assert.Contains("ServerName=\"nexus-relay\"", NativeSidecar.Prompt([ask]), StringComparison.Ordinal);
        File.Copy(Path.Join(config, "mcp_config.json"), Path.Join(plugin, "mcp_config.json"));
        Assert.Contains("ServerName=\"nexus-relay_nexus-relay\"", NativeSidecar.Prompt([ask]), StringComparison.Ordinal);
    }
}
