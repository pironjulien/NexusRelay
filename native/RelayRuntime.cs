using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>
/// Time the PC has been awake, in seconds: Windows' unbiased interrupt time, which stops while the PC sleeps or
/// hibernates. The relay's health measures its workers' ages with it. 08/12/2026: measured on the wall clock, every
/// worker looked 80,366 s old at the first probe after a night's sleep and /health answered 503 "stuck" although the
/// workers had just resumed.
/// </summary>
public static partial class RelayClock
{
    public static double Awake() => QueryUnbiasedInterruptTime(out ulong ticks) ? ticks / 10_000_000.0 : Environment.TickCount64 / 1000.0;
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);
}

public sealed class RelayActivity : IDisposable
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<long, (string Label, double At)> Running = new();
    private static long next;
    private static bool closed;
    private readonly long id;
    private RelayActivity(long id) { this.id = id; }
    public static RelayActivity? Enter(string label)
    {
        lock (Gate) { if (closed) return null; long id = ++next; Running[id] = (label, RelayClock.Awake()); return new(id); }
    }
    public void Dispose() { lock (Gate) Running.Remove(id); }
    public static void BeginClosing() { lock (Gate) closed = true; }
    public static bool CloseIfIdle() { lock (Gate) { if (Running.Count == 0) { closed = true; } return Running.Count == 0 && closed; } }
    public static JsonArray Snapshot() { lock (Gate) return new JsonArray(Running.Values.OrderBy(x => x.At).Select(x => (JsonNode)new JsonObject { ["quoi"] = x.Label, ["depuis_s"] = Math.Round(RelayClock.Awake() - x.At, 1) }).ToArray()); }
}

public sealed class RelayRuntime : IDisposable
{
    private readonly RelayBox box;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, Task> workers = new();
    // Each worker's last beat: the PC's awake time (ages) and the wall clock (dates shown to the user).
    private readonly ConcurrentDictionary<string, (double Awake, double Wall)> beats = new();
    private readonly Func<double> awake;
    private readonly Func<double> wall;
    private (double Awake, double Wall)? lastTick;
    private double resumedAt;
    private readonly ConcurrentDictionary<string, string> errors = new();
    private readonly ConcurrentDictionary<string, double> errorSince = new();
    private readonly Lock healthGate = new();
    private string healthCause = "";
    private readonly ConcurrentDictionary<string, double> pending = new();
    private readonly HashSet<string> unreadableClaims = new(StringComparer.Ordinal); // Already reported. Codex's worker alone uses it.
    private readonly Func<string, List<RelayMessage>, Action, JsonObject>? waker;
    private readonly Action? tidyOverride;
    private readonly Lock receiptsGate = new();
    private ClaudeReceipts? receipts;
    private int disposed;
    public RelayRuntime(RelayBox? box = null, Func<string, List<RelayMessage>, Action, JsonObject>? waker = null, Action? tidy = null, Func<double>? awake = null, Func<double>? wall = null)
    { this.box = box ?? new(); this.waker = waker; tidyOverride = tidy; this.awake = awake ?? RelayClock.Awake; this.wall = wall ?? Reservations.Now; }
    private void Beat(string name) { beats[name] = (awake(), wall()); NoteResume(); }
    /// <summary>
    /// One line in the relay's log when the PC comes back from sleep: the wall clock moved on while the awake time did
    /// not. It explains a gap in the log and tells a reader that the ages in /health do not count that time.
    /// </summary>
    private void NoteResume()
    {
        var now = (Awake: awake(), Wall: wall()); double asleep;
        lock (healthGate)
        {
            var previous = lastTick; lastTick = now;
            if (previous is not { } before) return;
            asleep = (now.Wall - before.Wall) - (now.Awake - before.Awake);
        }
        if (asleep >= 60) resumedAt = now.Wall;
        if (asleep >= 60) Console.Error.WriteLine($"health: resumed after sleep ({Math.Round(asleep)} s asleep, ages count awake time only)");
    }
    public void Start()
    {
        box.ImportMarks();
        foreach (string name in Workers)
            workers.TryAdd(name, Task.Run(() => Run(name)));
        Recover();
    }
    public int Recover()
    {
        // A stale request sent with an unknown outcome is settled by Codex's journal first: it expires only then.
        bool Unsettled(RelayMessage m) => box.Claims(m.Id).Any(c => c.Claim["owner"]?.ToString() == "native-codex" && RelayBox.ClaimLabel(c.Claim) is "uncertain" or "submitting");
        int count = 0;
        foreach (string agent in new[] { "codex", "antigravity", "claude" }) foreach (var message in box.Unread(agent).Where(m => !(agent == "antigravity" && Reservations.Now() - AppSessions.Epoch(m.Created) >= AntigravityLaunchSeconds || RelayExpiry.Reason(m, Reservations.Now()) is not null && !(agent == "codex" && Unsettled(m)) || !CanWake(m) || box.RingState(m.Id)?["incident"] is not null)))
        {
            if (message.QueueOwner(box) is null) RecoverDelivery(message);
            pending.TryAdd(message.Id, Reservations.Now() - 2); count++;
        }
        // Read while the relay was stopped, its queue entry may still wait in Codex.
        foreach (var (id, ring) in box.RingStates(DateTime.UtcNow.AddDays(-7)).Where(r => r.Data["status"]?.ToString() == "handed" && box.Get(r.MessageId) is { } m && (box.IsRead(m) || RelayExpiry.Reason(m, Reservations.Now()) is not null))) pending.TryAdd(id, Reservations.Now() - 2);
        // A crash between queue/add and the receipt can leave an entry for a now obsolete request.
        foreach (var (id, attempt, claim) in box.AllClaims(writtenSince: DateTime.UtcNow.AddDays(-7)))
            if (claim["queue_thread"] is not null && (box.RingState(id) is not { } receipt ||
                (receipt["attempt"]?.GetValue<int>() ?? 0) < attempt || receipt["status"]?.ToString() == "uncertain")
                && box.Get(id) is { } queued && (box.IsRead(queued) || RelayExpiry.Reason(queued, Reservations.Now()) is not null))
                pending.TryAdd(id, Reservations.Now() - 2);
        return count;
    }
    /// <summary>
    /// The same for an answer put in the queue of the user's Codex conversation, settled by Codex's own list first, then by
    /// that conversation's journal. Absent from both two minutes after the attempt: queued once more, then never again.
    /// </summary>
    private void RecoverQueued(RelayMessage message)
    {
        double now = Reservations.Now(); string asker = message.QueueOwner(box)!;
        var claims = box.Claims(message.Id).Where(c => c.Claim["owner"]?.ToString() == "native-codex").ToList();
        foreach (var (attempt, claim) in claims) if (RelayBox.ClaimLabel(claim) == "abandoned_dead_pid") box.RecoverDeadClaim(message.Id, attempt);
        var ring = box.RingState(message.Id); string? status = ring?["status"]?.ToString();
        void Settle(int attempt, string status, string? entry, string proof)
        {
            box.SetClaim(message.Id, attempt, "native-codex", status == "handed" ? "delivered" : status, new() { ["proof"] = proof, ["entry"] = entry, ["conversation"] = asker });
            var settled = new JsonObject { ["agent"] = "codex", ["attempt"] = attempt, ["max"] = 2, ["status"] = status, ["rung_at"] = ring?["rung_at"]?.DeepClone() ?? RelayBox.NowIso(), ["recheck_at"] = now, ["via"] = "codex-queue", ["conversation"] = asker, ["entry"] = entry, ["proof"] = proof };
            if (status != "handed" && attempt >= 2) { settled["incident"] = "Not in Codex's queue after two attempts"; settled["incident_at"] = RelayBox.NowIso(); }
            box.SetRingState(message.Id, settled);
            box.Event(message.Id, status == "handed" ? "livraison confirmée" : "livraison non reçue", new() { ["via"] = proof });
        }
        // Handed over just before the relay stopped: its ring was not written yet.
        var open = claims.LastOrDefault();
        if (open.Claim is null) return;
        if (open.Claim["phase"]?.ToString() == "delivered") { if (status is not ("handed" or "withdrawn")) Settle(open.Attempt, "handed", open.Claim["entry"]?.ToString(), "claim"); return; }
        if (RelayBox.ClaimLabel(open.Claim) != "uncertain" || status == "uncertain" && (ring!["recheck_at"]?.GetValue<double>() ?? 0) > now) return;
        double since = AppSessions.Epoch(open.Claim["submitted"]?.ToString()) ?? now;
        bool? received = null;
        try
        {
            if (AppAutomation.FindQueued(asker, message.Id) is string entry) { Settle(open.Attempt, "handed", entry, "codex queue"); return; }
            received = AppSessions.CodexReceived(message.Id, since, AnswerReturn.CodexJournal(asker));
        }
        catch (RelayError e) { Console.Error.WriteLine($"codex queue of an uncertain answer: {e.Message}"); }
        if (received == true) Settle(open.Attempt, "handed", null, "codex journal");
        else if (received == false && now - since >= 120) Settle(open.Attempt, "not_delivered", null, "absent from codex queue and journal");
        else box.SetRingState(message.Id, new() { ["agent"] = "codex", ["attempt"] = open.Attempt, ["max"] = 2, ["status"] = "uncertain", ["recheck_at"] = now + 30, ["rung_at"] = open.Claim["submitted"]?.DeepClone(), ["via"] = "codex-queue", ["conversation"] = asker });
    }
    /// <summary>An answer read another way while its entry waits in Codex's queue: withdrawn once no answer of that entry is
    /// left to read. False when Codex did not answer: asked again later.</summary>
    private bool Withdrawn(RelayMessage answer)
    {
        var ring = box.RingState(answer.Id);
        if (answer.QueueOwner(box) is not string asker || ring?["status"]?.ToString() != "handed" || ring["entry"]?.ToString() is not string entry) return true;
        if ((ring["recheck_at"]?.GetValue<double>() ?? 0) > Reservations.Now() && ring["withdrawing"] is not null) return false;
        bool started = AppSessions.CodexReceived(answer.Id, AppSessions.Epoch(ring["rung_at"]?.ToString()) ?? 0, AnswerReturn.CodexJournal(asker)) == true;
        if (!started && !box.Unread("codex").Any(m => m.QueueOwner(box) == asker && box.RingState(m.Id)?["entry"]?.ToString() == entry))
        {
            try { AppAutomation.Unqueue(asker, entry); }
            catch (RelayError e)
            {
                Console.Error.WriteLine($"codex queue entry not withdrawn: {e.Message}");
                ring["withdrawing"] = true; ring["recheck_at"] = Reservations.Now() + 20; box.SetRingState(answer.Id, ring);
                return false;
            }
        }
        ring["status"] = started ? "started" : "withdrawn"; box.SetRingState(answer.Id, ring);
        return true;
    }
    private readonly Dictionary<string, (double At, string? Path, long Length, DateTime Written, AppTurn? Turn)> askerTurns = new();
    /// <summary>Whether the conversation that asked is still in its turn, from its journal: looked at every ten seconds and
    /// read again only when it changed. A turn silent for twenty minutes no longer counts, nor a conversation without one.</summary>
    private bool CodexBusy(string conversation, double now)
    {
        if (AppAutomation.CodexTurnRunning(conversation)) return true;
        if (!askerTurns.TryGetValue(conversation, out var known) || now - known.At >= 10)
        {
            string? path;
            try { path = AppSessions.CodexChats().FirstOrDefault(c => c.Id == conversation) is { } chat ? AppSessions.CodexJournal(chat.Path) : null; }
            catch (RelayError) { return true; } // Unreadable for a moment.
            var file = path is null ? null : new FileInfo(path);
            bool same = file is not null && known.Path == path && known.Length == file.Length && known.Written == file.LastWriteTimeUtc;
            known = (now, path, file?.Length ?? 0, file?.LastWriteTimeUtc ?? default, same ? known.Turn : path is null ? null : AppSessions.CodexTurn(path));
            askerTurns[conversation] = known;
        }
        return known.Turn is { Finished: false } turn && now - Math.Max(turn.Last ?? new DateTimeOffset(known.Written).ToUnixTimeMilliseconds() / 1000.0, resumedAt) < AppAutomation.SilentTurnSeconds;
    }
    private void RecoverDelivery(RelayMessage message)
    {
        var claims = box.Claims(message.Id).Where(c => c.Claim["owner"]?.ToString() == "native-codex").ToList();
        if (claims.Any(c => RelayBox.ClaimLabel(c.Claim) is "uncertain" or "submitting") && !ResolveUncertain(message, claims))
        {
            box.SetRingState(message.Id, new() { ["attempt"] = claims.Max(c => c.Attempt), ["status"] = "uncertain", ["recheck_at"] = Reservations.Now() + 300 }); return;
        }
        claims = box.Claims(message.Id).Where(c => c.Claim["owner"]?.ToString() == "native-codex").ToList();
        foreach (var (attempt, claim) in claims)
        {
            string phase = RelayBox.ClaimLabel(claim);
            if (phase == "abandoned_dead_pid") { box.RecoverDeadClaim(message.Id, attempt); continue; }
            if (phase is "uncertain" or "submitting" or "delivered")
            {
                string status = phase == "delivered" ? "started" : "uncertain";
                var ring = box.RingState(message.Id);
                if (ring is null || (ring["attempt"]?.GetValue<int>() ?? 0) < attempt || status == "uncertain")
                    box.SetRingState(message.Id, new() { ["attempt"] = attempt, ["status"] = status, ["recheck_at"] = Reservations.Now() + 300, ["conversation"] = claim["conversation"]?.DeepClone() });
            }
        }
        if (box.RingState(message.Id) is null && box.Events(message.Id).LastOrDefault(e => e["kind"]?.ToString() == "réveil" && e["status"]?.ToString() is "started" or "uncertain") is JsonObject last)
            box.SetRingState(message.Id, new() { ["attempt"] = 1, ["status"] = last["status"]?.DeepClone(), ["recheck_at"] = Reservations.Now() + 300 });
    }
    /// <summary>
    /// An uncertain Codex wake is settled by Codex's journal, never by a guess (08/11: Julien came back to Codex during the
    /// 20 s check, the text stayed in the chat's draft and the request was never delivered nor replayed). Received: delivered.
    /// Absent from every journal two minutes after Enter: not delivered, so the bounded retry may wake again. Otherwise it
    /// stays uncertain. A submission still running in this process is never judged.
    /// </summary>
    private bool ResolveUncertain(RelayMessage message, List<(int Attempt, JsonObject Claim)> claims)
    {
        const double Grace = 120;
        double now = Reservations.Now();
        var open = claims.Where(c => RelayBox.ClaimLabel(c.Claim) is "uncertain" or "submitting").ToList();
        if (open.Any(c => RelayBox.ClaimLabel(c.Claim) == "submitting" || AppSessions.Epoch(c.Claim["submitted"]?.ToString()) is null)) return false;
        double since = open.Min(c => AppSessions.Epoch(c.Claim["submitted"]?.ToString())!.Value);
        bool? received = AppSessions.CodexReceived(message.Id, since);
        int attempt = open.Max(c => c.Attempt);
        if (received == true)
        {
            foreach (var (a, _) in open) box.SetClaim(message.Id, a, "native-codex", "delivered", new() { ["proof"] = "codex journal" });
            box.SetRingState(message.Id, new() { ["agent"] = "codex", ["attempt"] = attempt, ["max"] = 3, ["status"] = "started", ["recheck_at"] = now + 300, ["proof"] = "codex journal" });
            box.Event(message.Id, "livraison confirmée", new() { ["via"] = "codex journal" });
            return true;
        }
        if (received == false && now - since >= Grace)
        {
            foreach (var (a, _) in open) box.SetClaim(message.Id, a, "native-codex", "not_delivered", new() { ["proof"] = "absent from codex journal" });
            box.SetRingState(message.Id, new() { ["agent"] = "codex", ["attempt"] = attempt, ["max"] = 3, ["status"] = "not_delivered", ["recheck_at"] = now });
            box.Event(message.Id, "livraison non reçue", new() { ["via"] = "codex journal", ["reason"] = "Absent from Codex's journal: a new wake is allowed" });
            return true;
        }
        return false;
    }
    private static readonly string[] Workers = ["codex", "antigravity", "claude", "rangement"];
    /// <summary>Whether this message is to be woken now: one its asker waits for is queued, and looked at again at each step.</summary>
    public static bool NeedsWake(RelayMessage message) => CanWake(message) && !BeingWaitedFor(new RelayBox(), message);
    /// <summary>False for what no wake ever carries: information, the host's messages, an answer to Claude.</summary>
    public static bool CanWake(RelayMessage message)
    {
        if (message.To is not ("codex" or "antigravity" or "claude") || message.Info || message.Sender == message.To || message.To == RelayPaths.RelayHost() || InstalledApps.Absent().Contains(message.To)) return false;
        if ((RelayPaths.RelayHost() != "all" && message.Sender != RelayPaths.RelayHost()) || !CodexSpace.AcceptsCreated(message.Created)) return false;
        return message.ReplyTo is null || message.To != "claude"; // A reply goes back to the Claude conversation that asked: its Stop hook (HostRewake) wakes it.
    }
    /// <summary>An answer a wait_reply is waiting for. That wait marks it read before it ends: test this first, then IsRead.</summary>
    public static bool BeingWaitedFor(RelayBox box, RelayMessage message)
        => message.ReplyTo is string request && box.State("waited")?[request] is JsonValue expiry && expiry.TryGetValue<double>(out double until) && until > Reservations.Now();
    public bool Ring(RelayMessage message)
    {
        if (!CanWake(message)) return false;
        pending.TryAdd(message.Id, Reservations.Now()); return true;
    }
    private async Task Run(string name)
    {
        while (!stop.IsCancellationRequested)
        {
            Beat(name);
            using var activity = RelayActivity.Enter(name == "rangement"
                ? RelayPaths.Tr("tidy-up and turn diagnosis", "rangement et diagnostic des tours")
                : RelayPaths.Tr($"waking {name}", $"réveil de {name}"));
            if (activity is null) return;
            try
            {
                if (!AppTransport.EmergencyStop())
                {
                    if (name == "rangement")
                    {
                        if (tidyOverride is not null) tidyOverride();
                        else Housekeep();
                    }
                    else Step(name);
                }
                errors.TryRemove(name, out _); errorSince.TryRemove(name, out _);
            }
            catch (Exception e) // Boundary: a worker failure is reported in health and kept in the failure history; the worker loop goes on.
            {
                // Since first: a health read between the two (other thread) never shows an error without its start
                // (CI 13/12/2026, A_503_health_writes_its_body_to_the_relay_log_once_per_cause).
                errorSince.TryAdd(name, Reservations.Now()); errors[name] = $"{e.GetType().Name}: {e.Message}"; Console.Error.WriteLine($"{name}: {e.Message}");
                if (e.Data[RecordedKey] is not true)   // a wake that threw is already in the history
                    try { RememberFailure(box, new JsonObject { ["kind"] = "worker", ["worker"] = name, ["reason"] = errors[name] }); }
                    catch (Exception history) when (history is IOException or UnauthorizedAccessException) { /* Health still reports it. */ }
            }
            activity.Dispose();
            Beat(name);
            try { await Task.Delay(TimeSpan.FromSeconds(name == "rangement" ? 10 : 2), stop.Token); } catch (OperationCanceledException) { /* Stopping: the loop condition ends the worker. */ }
        }
    }
    /// <summary>
    /// The housekeeping steps, each on its own: one that fails does not keep the next ones from running. What only reads
    /// Codex's files (its chats and journals, whose format is Codex's) never makes the relay unhealthy: it is a warning in
    /// health and status, logged once per cause. A renamed column used to answer 503, have the supervisor restart the relay
    /// in a loop, cut Antigravity's exchanges and stop the update check that would have brought the fix.
    /// </summary>
    public void Housekeep()
    {
        var broken = new List<Exception>();
        void Do(Action step) { try { step(); } catch (Exception e) when (e is not OutOfMemoryException) { broken.Add(e); } } // Boundary: rethrown below, once every step has run.
        Do(() => RelayExpiry.Sweep(box));
        Optional("claude session", () => ClaudeReopen.Remember(box));
        if (!InstalledApps.Absent().Contains("codex"))
        {
            Optional("codex database", AppSessions.CheckCodexDatabase);
            Optional("codex chats", WatchCodex);
            Optional("codex tidy-up", () => box.SetState("codex-tidy", WithAt(AppAutomation.TidyCodex(box))));
        }
        else { warnings.TryRemove("codex database", out _); warnings.TryRemove("codex chats", out _); warnings.TryRemove("codex tidy-up", out _); }
        Do(() => { if (awake() - purgedAt >= 3600 || purgedAt == 0) { purgedAt = awake(); box.PurgeWorkFiles(); } });
        Do(() => AppAutomation.InterruptSilentTurns());
        Do(() => NativeUpdater.RefreshDue());
        Do(() => AppAutomation.StopIdleCodex());
        if (broken.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(broken[0]).Throw();
        if (broken.Count > 1) throw new AggregateException(broken);
    }
    private double purgedAt;
    private readonly ConcurrentDictionary<string, string> warnings = new();
    private void Optional(string name, Action step)
    {
        try { step(); warnings.TryRemove(name, out _); }
        catch (Exception e) when (e is not OutOfMemoryException) // Boundary: reported as a warning, the relay goes on.
        {
            string cause = $"{e.GetType().Name}: {e.Message}";
            if (warnings.TryGetValue(name, out string? known) && known == cause) return;
            warnings[name] = cause;
            Console.Error.WriteLine($"{name}: {cause} (the rest of the relay goes on)");
        }
    }
    private static JsonObject WithAt(JsonObject result) { result["at"] = RelayBox.NowIso(); return result; }
    /// <summary>A request waits for its recipient as long as it is valid (RelayExpiry, 12 hours by default): an hour of
    /// wall-clock time, sleep included, used to end the wakes of Codex and Claude. Antigravity keeps that hour: past it the
    /// relay no longer opens the app by itself, and its sidecar delivers the request once the user opens it.</summary>
    public const double AntigravityLaunchSeconds = 3600;
    public JsonObject? Step(string agent)
    {
        double now = Reservations.Now();
        if (agent == "codex") { HaltFailedCodexTurns(); AppAutomation.ReleaseCodexThreads(); }
        var ready = new List<RelayMessage>();
        foreach (var pair in pending.ToArray())
        {
            var message = box.Get(pair.Key);
            if (message is null && box.Exists(pair.Key)) continue; // Held by another program for a moment: looked at again at the next step.
            if (message is null) { pending.TryRemove(pair.Key, out _); continue; }
            if (message.To != agent) continue;
            if (agent == "codex" && (box.IsRead(message) || RelayExpiry.Reason(message, now) is not null)
                && message.QueueOwner(box) is not null && box.RingState(message.Id)?["status"]?.ToString() is not ("handed" or "withdrawn"))
            {
                RecoverQueued(message);
                if (box.RingState(message.Id)?["status"]?.ToString() == "uncertain") continue;
            }
            if (box.IsRead(message)) { if (agent != "codex" || Withdrawn(message)) pending.TryRemove(pair.Key, out _); continue; }
            if (agent == "antigravity" && message.OwedTo is not null) { pending.TryRemove(pair.Key, out _); continue; } // Its sidecar brings it back; Antigravity is not started for it.
            if (now - pair.Value < 2 || !NeedsWake(message)) continue;
            if (box.IsRead(message)) { if (agent != "codex" || Withdrawn(message)) pending.TryRemove(pair.Key, out _); continue; }
            if (agent == "codex" && message.QueueOwner(box) is null) RecoverDelivery(message); // Before the expiry, which refuses an uncertain send.
            if (RelayExpiry.Reason(message, now) is not null)
            {
                if (agent == "codex") foreach (var (left, claim) in box.Claims(message.Id)) if (LeftByThisProcess(claim)) box.Release(message.Id, left, "native-codex");
                if (RelayExpiry.Expire(box, message, now) && (agent != "codex" || Withdrawn(message))) pending.TryRemove(message.Id, out _);
                continue;
            }
            if (agent == "codex" && message.QueueOwner(box) is not null) RecoverQueued(message);
            var ring = box.RingState(message.Id);
            if (ring?["incident"] is not null) { pending.TryRemove(message.Id, out _); continue; }
            int attempt = ring?["attempt"]?.GetValue<int>() ?? 0;
            if (agent == "antigravity" && message.Continuation is not null && box.HasEvent(message.Id, "livré")) { pending.TryRemove(message.Id, out _); continue; }
            if (agent == "claude" && message.ReturnsTo(box) is not null)
            {
                // Written once to the user's own conversation, never twice. Refused there afterwards, it goes to a room; still unread
                // after an hour (closed, frozen), the sender is told: it was forgotten at once, and stayed unread without a word.
                if (ring?["status"]?.ToString() == "refused") box.Event(message.Id, "queue-fallback", new() { ["refused_by"] = ring["conversation"]?.DeepClone() });
                else if (ring?["status"]?.ToString() == "started")
                {
                    if (now - (AppSessions.Epoch(ring["rung_at"]?.ToString()) ?? 0) < ContinuationSeconds) continue;
                    ring["incident"] = "Unread an hour after it was handed to the Claude conversation that asked"; ring["incident_at"] = RelayBox.NowIso();
                    box.SetRingState(message.Id, ring); box.Event(message.Id, "incident", new() { ["reason"] = ring["incident"]!.DeepClone() }); pending.TryRemove(message.Id, out _); continue;
                }
            }
            if (agent != "antigravity" && message.ReturnsTo(box) is string prior && AnswerReturn.NotYet(box, agent, prior, now) is not null) continue;
            if (ring?["status"]?.ToString() is "uncertain" or "held" or "handed") continue; // Handed over once. Unknown send outcome is never replayed; neither is a wake Claude holds (each replay would show the user one more held message).
            if (attempt > 0 && (ring?["recheck_at"]?.GetValue<double>() ?? now + 300) > now) continue;
            if (attempt >= 3 || agent == "antigravity" && now - (AppSessions.Epoch(message.Created) ?? now) > AntigravityLaunchSeconds)
            {
                // Met a signed-out Antigravity: its sidecar tries again by itself, and the request ends only by its expiry.
                if (box.HasEvent(message.Id, NativeSidecar.SignedOutKind)) continue;
                var incident = ring ?? new(); incident["incident"] = attempt >= 3 ? ring?["failure"]?.ToString() ?? "Unread after three wakes" : "No wake confirmed within one hour"; incident["incident_at"] = RelayBox.NowIso();
                box.SetRingState(message.Id, incident); box.Event(message.Id, "incident", new() { ["reason"] = incident["incident"]!.DeepClone() }); pending.TryRemove(message.Id, out _); continue;
            }
            ready.Add(message);
        }
        var previous = box.State($"wake-{agent}") ?? new();
        var holds = LiveHolds(previous["holds"] as JsonObject, now);
        // A wake that only waited for the end of its chat's turn goes as soon as that turn has ended. The whole hold goes: should
        // Codex's journal be late, the next try comes 20 s later. A turn the relay does not run keeps the growing wait.
        if (agent == "codex")
            foreach (string slot in holds.Where(h => h.Value?["busy_thread"]?.ToString() is string busy && AppAutomation.CodexTurnEndedSince(busy, h.Value["tried"]!.GetValue<double>())).Select(h => h.Key).ToList())
                holds.Remove(slot);
        // An answer goes to the conversation that asked; the rest, one conversation per topic and folder; Antigravity's sidecar sorts its own.
        var groups = ready.GroupBy(m => m.OwedTo ?? ProjectFolder.Slot(m.Topic, agent == "antigravity" ? null : ProjectFolder.Place(box, m))
            + (m.ContextFolder is null ? "" : " | " + m.ContextFolder)
            + (m.Continuation is null ? "" : " | " + m.Continuation + " | " + m.Id)).OrderBy(g => g.Min(m => m.Created))
            .Where(g => Due(g.Key) && (g.First().OwedTo is not string asker || !CodexBusy(asker, now) && AnswerReturn.NotYet(box, agent, asker, now) is null));
        bool Due(string key)
        {
            var hold = holds[key] as JsonObject;
            if (hold?["status"]?.ToString() is not ("deferred" or "failed" or "refused")) return true;
            int streak = hold["streak"]?.GetValue<int>() ?? 1;
            double delay = hold["retry_s"]?.GetValue<double>() ?? Math.Min(300, 20 * Math.Pow(1.618, Math.Clamp(streak - 1, 0, 20)));
            return now - (hold["tried"]?.GetValue<double>() ?? 0) >= delay;
        }
        var owned = new List<(RelayMessage Message, int Attempt)>();
        // A group none of whose messages can be claimed is passed over: the next ones do not wait for it.
        var group = agent == "codex" ? groups.FirstOrDefault(g => { owned.AddRange(Own(g)); return owned.Count > 0; }) : groups.FirstOrDefault();
        if (group is null) return null;
        var messages = agent == "codex" ? owned.Select(item => item.Message).ToList() : group.ToList();
        List<(RelayMessage Message, int Attempt)> Own(IEnumerable<RelayMessage> wanted)
        {
            var taken = new List<(RelayMessage Message, int Attempt)>();
            foreach (var message in wanted)
            {
                int attempt = (box.RingState(message.Id)?["attempt"]?.GetValue<int>() ?? 0) + 1;
                if (box.Claim(message.Id, attempt, "native-codex")) { taken.Add((message, attempt)); continue; }
                if (box.ClaimOf(message.Id, attempt) is not JsonObject left) continue;
                if (LeftByThisProcess(left)) taken.Add((message, attempt));
                // Whether it was sent is unknown: never replayed, and said once.
                else if (left["owner"] is null && unreadableClaims.Add($"{message.Id}/{attempt}"))
                    RememberFailure(box, new JsonObject { ["kind"] = "claim", ["agent"] = agent, ["topic"] = message.Topic, ["status"] = "unreadable", ["reason"] = $"Delivery file unreadable, request not sent again: {box.ClaimPath(message.Id, attempt)}", ["messages"] = new JsonArray(message.Id) });
            }
            return taken;
        }
        void Submitting(string? queueThread)
        {
            foreach (var item in owned) box.SetClaim(item.Message.Id, item.Attempt, "native-codex", "submitting", new() { ["submitted"] = RelayBox.NowIso(), ["queue_thread"] = queueThread });
        }
        JsonObject result;
        try { result = waker is null ? Wake(agent, messages, Submitting) : waker(agent, messages, () => Submitting(null)); }
        catch (Exception e)
        {
            bool submitted = false;
            foreach (var item in owned)
            {
                if (box.ClaimOf(item.Message.Id, item.Attempt)?["phase"]?.ToString() == "claimed") box.Release(item.Message.Id, item.Attempt, "native-codex");
                else { submitted = true; box.SetClaim(item.Message.Id, item.Attempt, "native-codex", "uncertain", new() { ["reason"] = "Wake interrupted after submission intent; never replayed" }); }
            }
            // A wake that throws leaves what a failed one leaves (event, journal line, last wake, backoff, failure
            // history) before the worker reports it in bell.errors, which the next success clears.
            Record(agent, group.Key, messages, holds, now, new JsonObject
            {
                ["status"] = submitted ? "uncertain" : "failed", ["reason"] = $"{e.GetType().Name}: {e.Message}", ["via"] = "exception",
            });
            e.Data[RecordedKey] = true;
            throw;
        }
        foreach (var item in owned)
        {
            string? phase = box.ClaimOf(item.Message.Id, item.Attempt)?["phase"]?.ToString();
            string? outcome = result["status"]?.ToString();
            if (phase == "submitting" && result["not_sent"] is null && outcome is not ("started" or "handed" or "uncertain")) { result["status"] = "uncertain"; result["reason"] = "Submission intent persisted but send outcome was not confirmed; never replayed"; }
            if (result["status"]?.ToString() is "started" or "handed" or "uncertain")
                box.SetClaim(item.Message.Id, item.Attempt, "native-codex", result["status"]!.ToString() == "uncertain" ? "uncertain" : "delivered", new() { ["conversation"] = result["conversation"]?.DeepClone(), ["entry"] = result["entry"]?.DeepClone() });
            else box.Release(item.Message.Id, item.Attempt, "native-codex");
        }
        return Record(agent, group.Key, messages, holds, now, result);
    }
    /// <summary>A claim of this process that Release could not delete. One worker wakes Codex, so none is in use when a step
    /// looks for the next wake: taken back, or it would block every Codex wake until the relay restarts.</summary>
    private static bool LeftByThisProcess(JsonObject claim)
        => claim["owner"]?.ToString() == "native-codex" && claim["phase"]?.ToString() == "claimed" && claim["pid"]?.ToString() == $"{Environment.ProcessId}";
    /// <summary>How long a request handed to the user's own Claude conversation may stay unread before its sender is told.</summary>
    private const double ContinuationSeconds = 3600.0;
    private const string RecordedKey = "nexus-relay.recorded";
    /// <summary>A topic's wake backoff waits at most 300 s: a hold tried longer ago than this has nothing left to delay
    /// and is dropped at the next wake. 18/12/2026: a hold of late October ("nexus-migration-csharp", 7 failures, a
    /// Codex project since recreated) was still carried in wake-codex.json, with every topic ever woken.</summary>
    public const double HoldExpirySeconds = 24 * 3600.0;
    public static JsonObject LiveHolds(JsonObject? holds, double now)
    {
        var live = new JsonObject();
        foreach (var (topic, hold) in holds ?? [])
        {
            if (hold is JsonObject entry && entry["tried"] is JsonValue tried && tried.TryGetValue(out double at) && now - at < HoldExpirySeconds)
                live[topic] = entry.DeepClone();
        }
        return live;
    }
    /// <summary>Failures kept for status: last_wake is overwritten by the next wake and bell.errors cleared by the next
    /// success, so a failure seen by nobody left no trace. Newest first.</summary>
    public const int FailureHistory = 20;
    private static readonly Lock FailuresGate = new();
    private static readonly string[] FailureKey = ["kind", "agent", "topic", "status", "reason", "worker"];
    /// <summary>A wake that did not reach its peer. Deferred and skipped are waits (quota, user active, busy peer), not failures.</summary>
    public static bool FailedWake(string? status) => status is not ("started" or "handed" or "delivered" or "deferred" or "skipped");
    /// <summary>Adds a failure to the bounded history (state "failures"); the same failure again (kind, agent, topic,
    /// status, reason, worker) counts on the newest entry instead of pushing the others out.</summary>
    public static void RememberFailure(RelayBox box, JsonObject failure)
    {
        static string Key(JsonObject o) => string.Join('\u001f', FailureKey.Select(k => o[k]?.ToString() ?? ""));
        lock (FailuresGate)
        {
            var items = (box.State("failures")?["items"] as JsonArray ?? []).OfType<JsonObject>().Select(i => (JsonObject)i.DeepClone()).ToList();
            string at = RelayBox.NowIso();
            if (items.Count > 0 && Key(items[0]) == Key(failure))
            {
                items[0]["count"] = (items[0]["count"]?.GetValue<int>() ?? 1) + 1;
                items[0]["last_at"] = at;
                if (failure["messages"] is JsonNode ids) items[0]["messages"] = ids.DeepClone();
            }
            else
            {
                failure["at"] = at;
                failure["count"] = 1;
                items.Insert(0, failure);
            }
            box.SetState("failures", new JsonObject { ["items"] = new JsonArray(items.Take(FailureHistory).Select(i => (JsonNode)i).ToArray()) });
        }
    }
    /// <summary>What a wake that reopened Claude's relay session says of it (ClaudeInbox.Wake).</summary>
    private static readonly string[] ReopenKeys = ["reopened", "foreground_taken", "foreground_given_back"];
    /// <summary>What a wake leaves, whatever its outcome: journal line, per-topic backoff, last wake, events, ring, and
    /// a failed one in the bounded failure history.</summary>
    private JsonObject Record(string agent, string slot, List<RelayMessage> messages, JsonObject holds, double now, JsonObject result)
    {
        string topic = messages[0].Topic; string? status = result["status"]?.ToString();
        // The same wait again (every five minutes for up to twelve hours) is one line, not a hundred.
        bool sameWait = status == "deferred" && holds[slot]?["status"]?.ToString() == status && holds[slot]?["reason"]?.ToString() == result["reason"]?.ToString();
        if (!sameWait) Journal.Note(messages[0].Sender, "wake", agent, Journal.WakeIssues.GetValueOrDefault(status ?? "", "✗"), (Reservations.Now() - now) * 1000,
            status is "started" or "handed" ? null : result["reason"]?.ToString(), messages[0].Id,
            // The Claude app brought in front by its link, and whether the user's window got its place back.
            result["foreground_given_back"] is JsonNode back ? $"{result["via"] ?? "claude-link"} (foreground {(AppTransport.Truth(back) ? "given back" : "not given back")})" : result["via"]?.ToString(),
            premierPlan: AppTransport.Truth(result["foreground_taken"]));
        if (FailedWake(status))
            RememberFailure(box, new JsonObject { ["kind"] = "wake", ["agent"] = agent, ["topic"] = topic, ["status"] = status, ["reason"] = result["reason"]?.DeepClone(), ["via"] = result["via"]?.DeepClone(), ["messages"] = new JsonArray(messages.Select(m => JsonValue.Create(m.Id)).ToArray()) });
        int failed = status is "deferred" or "failed" or "refused" ? (holds[slot]?["streak"]?.GetValue<int>() ?? 0) + 1 : 0;
        holds[slot] = new JsonObject { ["status"] = status, ["streak"] = failed, ["tried"] = now, ["reason"] = result["reason"]?.DeepClone(), ["retry_s"] = result["retry_s"]?.DeepClone(), ["busy_thread"] = result["busy_thread"]?.DeepClone() };
        if ((messages[0].OwedTo ?? (agent == "antigravity" ? null : messages[0].ReturnsTo(box))) is string asker && status is "started" or "handed" or "uncertain") AnswerReturn.Count(box, agent, asker, now);
        result["at"] = RelayBox.NowIso(); result["tried"] = now; result["topic"] = topic; result["holds"] = holds.DeepClone(); result["streak"] = failed;
        result["messages"] = new JsonArray(messages.Select(m => JsonValue.Create(m.Id)).ToArray()); box.SetState($"wake-{agent}", result);
        foreach (var message in messages)
        {
            var last = box.Events(message.Id).LastOrDefault(e => e["kind"]?.ToString() == "réveil");
            if (status is not ("deferred" or "failed" or "refused") || last is null || last["status"]?.ToString() != status || last["reason"]?.ToString() != result["reason"]?.ToString())
            {
                var wake = new JsonObject { ["status"] = status, ["reason"] = result["reason"]?.DeepClone(), ["via"] = result["via"]?.DeepClone(), ["conversation"] = result["conversation"]?.DeepClone(), ["tried_at"] = now };
                foreach (string key in ReopenKeys.Where(result.ContainsKey)) wake[key] = result[key]!.DeepClone();
                box.Event(message.Id, "réveil", wake);
            }
            if (AppTransport.Truth(result["gone"]))
            {
                var ring = box.RingState(message.Id) ?? new(); ring["agent"] = agent; ring["gone"] = true; ring["incident"] = result["reason"]?.DeepClone(); ring["incident_at"] = RelayBox.NowIso();
                box.SetRingState(message.Id, ring);
            }
            if (status is "started" or "handed" or "uncertain" or "held")
            {
                var old = box.RingState(message.Id);
                box.SetRingState(message.Id, new() { ["conversation"] = result["conversation"]?.DeepClone(), ["entry"] = result["entry"]?.DeepClone(), ["agent"] = agent, ["attempt"] = (old?["attempt"]?.GetValue<int>() ?? 0) + 1, ["max"] = 3, ["rung_at"] = RelayBox.NowIso(), ["recheck_at"] = now + (status == "uncertain" && message.OwedTo is not null ? 30 : 300), ["via"] = result["via"]?.DeepClone(), ["status"] = status });
            }
        }
        return result;
    }
    private JsonObject Wake(string agent, List<RelayMessage> messages, Action<string?> beforeSubmit)
    {
        if (agent == "claude")
        {
            string? folder = ProjectFolder.Place(box, messages[0]);
            if (messages[0].ReturnsTo(box) is not null)
            {
                string? refusing = null;
                if (folder is not null && Continuity.Claude(messages[0], folder) is { } live)
                {
                    var handed = ClaudeInbox.Wake(live.Session, messages, Receipts());
                    if (handed["status"]?.ToString() != "refused") return handed;
                    refusing = live.Session.HostSessionId;
                }
                foreach (var m in messages) box.Event(m.Id, "queue-fallback", new() { ["refused_by"] = refusing }); // Closed, or it refused at once: a room takes it.
            }
            if (folder is not null) folder = ProjectFolder.Workspace(box, messages[0], folder, out _, preferTarget: true);
            // The session named for the project may be the very conversation that refused: neither asked again nor reopened for it, even closed since.
            if (folder is not null && box.Events(messages[0].Id).LastOrDefault(e => e["kind"]?.ToString() == "queue-fallback")?["refused_by"]?.ToString() is string refused
                && box.State(ClaudeReopen.State + ProjectFolder.Suffix(folder))?["id"]?.ToString() == refused)
            {
                ProjectFolder.Leave(box, messages, ProjectFolder.ClaudeRefused(folder)); folder = null;
            }
            var woken = ClaudeInbox.Wake(messages, Receipts(), new ClaudeReopen(box, folder: folder, stop: stop.Token));
            if (folder is null || woken["status"]?.ToString() != "deferred" || AppTransport.EmergencyStop() || stop.IsCancellationRequested) return woken;
            ProjectFolder.Leave(box, messages, ProjectFolder.ClaudeClosed(folder));   // Nothing was written there: the general session takes it.
            var general = ClaudeInbox.Wake(messages, Receipts(), new ClaudeReopen(box, stop: stop.Token));
            foreach (string key in ReopenKeys.Where(k => woken.ContainsKey(k) && !general.ContainsKey(k))) general[key] = woken[key]!.DeepClone();
            return general;
        }
        if (agent == "codex") return AppSessions.CodexQuota() is string codexQuota ? AppTransport.Result("deferred", codexQuota) : AppAutomation.WakeCodex(box, messages, () => beforeSubmit(null), beforeSubmit);
        if (AppSessions.AntigravityQuota(box) is string quota) return AppTransport.Result("deferred", quota);
        var sidecar = SidecarHealth(box);
        if (AppTransport.Truth(sidecar["alive"])) return new() { ["status"] = "started", ["via"] = "sidecar", ["confirmed"] = false, ["note"] = "Handed to Antigravity's official agentapi sidecar; track confirms delivery" };
        if (AppLifecycle.IsRunning("antigravity")) return AppTransport.Result("deferred", "Antigravity open but sidecar heartbeat is stale");
        var launch = AppLifecycle.StartAntigravity();
        return AppTransport.Result("deferred", launch["status"]?.ToString() == "ready" ? "Antigravity started; waiting for its registered sidecar" : launch["reason"]?.ToString());
    }
    /// <summary>The pipe where a Claude session reports a held or refused wake, opened at the first Claude wake.</summary>
    private ClaudeReceipts? Receipts()
    {
        lock (receiptsGate) return disposed != 0 ? null : receipts ??= ClaudeReceipts.Start(ClaudeInbox.SessionsDirectory(), ClaudeReceipt);
    }
    /// <summary>
    /// A receipt that arrives after the wake was reported: the session held it late, the user let a held message through
    /// (delivered), or a held message was denied, expired or dropped. A held wake that ends undelivered is an incident,
    /// never a new wake: the user saw it and did not let it through. A late refusal allows the bounded retry.
    /// </summary>
    public void ClaudeReceipt(IReadOnlyList<string> ids, ClaudeReceipts.Verdict verdict)
    {
        var result = ClaudeInbox.Outcome(verdict, null);
        string status = result["status"]!.ToString(); string? reason = result["reason"]?.ToString(); double now = Reservations.Now();
        foreach (string id in ids)
        {
            var message = box.Get(id);
            if (message is null || box.IsRead(message)) continue;
            var ring = box.RingState(id) ?? new();
            bool wasHeld = ring["status"]?.ToString() == "held";
            box.Event(id, "réveil", new() { ["status"] = status, ["reason"] = reason, ["via"] = "claude-inbox", ["proof"] = "claude receipt", ["tried_at"] = now });
            ring["agent"] = "claude"; ring["status"] = status; ring["proof"] = "claude receipt";
            if (status == "started") ring["recheck_at"] = now + 300;
            else if (status == "refused" && wasHeld) { ring["incident"] = reason; ring["incident_at"] = RelayBox.NowIso(); pending.TryRemove(id, out _); }
            else if (status == "refused") ring["recheck_at"] = now;
            box.SetRingState(id, ring);
            if (status != "started") Journal.Note(message.Sender, "wake", "claude", "✗", null, reason, id, "claude-inbox");
        }
        if (FailedWake(status))
            RememberFailure(box, new JsonObject { ["kind"] = "wake", ["agent"] = "claude", ["status"] = status, ["reason"] = reason, ["via"] = "claude receipt", ["messages"] = new JsonArray(ids.Select(i => JsonValue.Create(i)).ToArray()) });
        if (box.State("wake-claude") is JsonObject last && last["messages"] is JsonArray listed && listed.Any(m => ids.Contains(m?.ToString())))
        {
            last["status"] = status; last["reason"] = reason; last["receipt_at"] = RelayBox.NowIso(); box.SetState("wake-claude", last);
        }
    }
    /// <summary>
    /// The sidecar's health and, when it is not alive, why. Antigravity starts its sidecar and the sidecar ends with it
    /// (it reaches Antigravity only through Antigravity's own agentapi): a closed Antigravity is the usual cause, and the
    /// sidecar comes back by itself when Antigravity starts again. 13/12/2026: status() showed a dead pid and a 3,048 s
    /// heartbeat without saying that Antigravity had been closed at 14:18.
    /// </summary>
    public static JsonObject SidecarHealth(RelayBox box, Func<bool>? antigravityRunning = null)
    {
        var beat = box.State("sidecar"); var loop = box.State("sidecar-loop");
        double age = Reservations.Now() - (AppSessions.Epoch(beat?["at"]?.ToString()) ?? 0);
        double loopAge = Reservations.Now() - (AppSessions.Epoch(loop?["at"]?.ToString()) ?? 0);
        bool pid = int.TryParse(beat?["pid"]?.ToString(), out int process) && RelayBox.PidAlive(process);
        bool alive = pid && age < 30 && loopAge < 300;
        var health = new JsonObject { ["alive"] = alive, ["pid"] = process, ["pid_alive"] = pid, ["heartbeat_age_s"] = Math.Round(age, 1), ["loop_age_s"] = Math.Round(loopAge, 1), ["runtime"] = beat?["runtime"]?.DeepClone() };
        if (alive) return health;
        var stopped = box.State("sidecar-stopped");
        bool said = beat is not null && stopped?["pid"]?.ToString() == beat["pid"]?.ToString();
        bool running = (antigravityRunning ?? (() => AppLifecycle.IsRunning("antigravity")))();
        health["stopped_at"] = said ? stopped!["at"]?.DeepClone() : null;
        health["reason"] = !running
            ? "Antigravity is not running: its sidecar runs only inside Antigravity and starts again with it; messages to Antigravity wait in its inbox until then"
            : said ? $"Sidecar stopped ({stopped!["reason"]}) while Antigravity runs: restart Antigravity to start it again"
            : beat is null ? "Antigravity has never started the relay's sidecar: check the nexus-relay plugin in Antigravity"
            : "Sidecar ended without a word (killed or crashed) while Antigravity runs: restart Antigravity to start it again";
        return health;
    }
    /// <summary>A Codex turn that failed closes its requests with Codex's own reason, whether they were read or not. Called
    /// by the worker that wakes Codex, so that the wake is always recorded before the failure of its turn.</summary>
    private void HaltFailedCodexTurns()
    {
        foreach (var (thread, ids, reason) in AppAutomation.TakeFailedCodexTurns())
        {
            var messages = ids.Select(box.Get).OfType<RelayMessage>().ToList();
            // Nothing is owed after an answer: the topic keeps its chat, and an unread one is woken again, three times at most.
            var answers = messages.Where(m => m.IsAnswer && !box.IsRead(m)).ToList();
            foreach (var answer in answers)
            {
                var ring = box.RingState(answer.Id) ?? new(); ring["failure"] = reason; box.SetRingState(answer.Id, ring);
                Journal.Note(answer.Sender, "tour", "codex", "✗", null, reason, answer.Id, "app-server");
            }
            foreach (var message in messages.Where(m => !m.Info && m.ReplyTo is null && !box.Replies(m.Id).Any(r => r.Sender == "codex") && !box.HasEvent(m.Id, McpServer.CancelledKind) && McpServer.HaltedReason(box, m) is null))
                HaltCodex(message, thread, reason, "app-server", dropChat: answers.Count == 0);
        }
    }
    private void HaltCodex(RelayMessage message, string? id, string reason, string via, bool dropChat)
    {
        box.Event(message.Id, "arrêt sur erreur", new() { ["conversation"] = id, ["reason"] = reason, ["via"] = via });
        Journal.Note(message.Sender, "tour", "codex", "✗", null, reason, message.Id, via);
        var ring = box.RingState(message.Id) ?? new(); ring["agent"] = "codex"; ring["incident"] = reason; ring["incident_at"] = RelayBox.NowIso(); ring["halt"] = true; box.SetRingState(message.Id, ring);
        if (dropChat) DropCodexChat(message.Topic, id, reason);
    }
    private void DropCodexChat(string topic, string? id, string reason)
    {
        foreach (string slot in AppAutomation.CodexSlots(box, topic).Where(s => box.TopicState(topic, s)?["conversation"]?.ToString() == id))
            box.SetTopicState(topic, slot, new() { ["conversation"] = null, ["dropped"] = id, ["at"] = RelayBox.NowIso(), ["why"] = reason });
    }
    private bool Silent(AppTurn turn) => !turn.Finished && turn.Last is double last && Reservations.Now() - Math.Max(last, resumedAt) >= AppAutomation.SilentTurnSeconds;
    private void WatchCodex()
    {
        var chats = AppSessions.CodexChats();
        var recent = box.AddressedTo("codex", Reservations.Now() - 6 * 3600).Where(m => CodexSpace.AcceptsCreated(m.Created) && (RelayPaths.RelayHost() == "all" || m.Sender == RelayPaths.RelayHost())).ToList();
        var latest = recent.SelectMany(m => box.Events(m.Id)).Where(e => e["kind"]?.ToString() == "réveil" && e["conversation"] is not null).GroupBy(e => e["conversation"]!.ToString()).ToDictionary(g => g.Key, g => g.Max(e => e["tried_at"]?.GetValue<double>() ?? AppSessions.Epoch(e["at"]?.ToString()) ?? 0));
        // Only a request is owed a reply: a turn that read an answer and ended is complete, and its topic keeps its chat.
        foreach (var message in recent.Where(m => !m.Info && m.ReplyTo is null && !box.Replies(m.Id).Any(r => r.Sender == "codex") && McpServer.HaltedReason(box, m) is null))
        {
            var events = box.Events(message.Id);
            if (!box.IsRead(message) && !events.Any(e => e["kind"]?.ToString() == "en cours")) continue;
            var wake = events.LastOrDefault(e => e["kind"]?.ToString() == "réveil" && e["status"]?.ToString() is "started" or "uncertain");
            if (wake is null || events.Any(e => e["kind"]?.ToString() == "annulé")) continue;
            string? id = wake["conversation"]?.ToString() ?? box.TopicState(message.Topic, "codex" + ProjectFolder.Suffix(ProjectFolder.Meant(box, message)))?["conversation"]?.ToString();
            var chat = chats.FirstOrDefault(c => c.Id == id);
            if (chat is null || !CodexSpace.Owns(chat, box)) continue;
            double since = (wake["tried_at"]?.GetValue<double>() ?? AppSessions.Epoch(wake["at"]?.ToString()) ?? 0) - 2;
            string journal = AppSessions.CodexJournal(chat.Path) ?? chat.Path;
            var turn = AppSessions.CodexTurn(journal, since); double now = Reservations.Now();
            string? reason = turn.Finished && turn.At is double ended && now - ended >= 5 ? turn.Error ?? "Turn ended without a Relay reply" : Silent(turn) ? "Turn silent for twenty minutes" : null;
            // It asked another agent and ended its turn to wait: that answer starts it again, and its own reply may still come.
            if (reason is not null && turn is { Finished: true, Error: null } && AnswerReturn.Expects(box, "codex", id!, now, RelayExpiry.MaxAgeSeconds)) continue;
            if (reason is null || box.Events(message.Id).Count != events.Count || box.Replies(message.Id).Any(r => r.Sender == "codex") || AppSessions.CodexTurn(journal, since) != turn) continue;
            HaltCodex(message, id, reason, "journal Codex", dropChat: wake["conversation"]?.ToString() == id && latest.GetValueOrDefault(id!) <= since + 3);
        }
        // A turn cut without an end in its journal (PC shut down, engine stopped) never ends: whatever it was started for,
        // its chat no longer holds back what waits for its topic.
        foreach (var (topic, id) in box.Unread("codex").Where(CanWake).Select(m => m.Topic).Distinct().SelectMany(t => AppAutomation.CodexSlots(box, t).Select(s => (t, box.TopicState(t, s)?["conversation"]?.ToString()))))
        {
            var chat = chats.FirstOrDefault(c => c.Id == id);
            if (chat is null || !CodexSpace.Owns(chat, box) || AppAutomation.CodexTurnRunning(chat.Id)) continue;
            if (Silent(AppSessions.CodexTurn(AppSessions.CodexJournal(chat.Path) ?? chat.Path))) DropCodexChat(topic, id, "Turn silent for twenty minutes");
        }
    }
    public JsonObject Health()
    {
        var ages = new JsonObject(); var missing = new JsonArray(); var stuck = new JsonArray(); var since = new JsonObject();
        foreach (string name in Workers)
        {
            if (!workers.TryGetValue(name, out var task) || task.IsCompleted || !beats.TryGetValue(name, out var at)) { missing.Add((JsonNode?)name); continue; }
            double age = awake() - at.Awake; ages[name] = Math.Round(age, 1);
            if (age > 420) { stuck.Add((JsonNode?)name); since[name] = Iso(at.Wall); }
        }
        // The errors first, read once: their start is written before them, so none is ever shown without it. Read again further
        // down, an error raised in between came without its start (30/12/2026, seen once on a busy machine).
        var failing = errors.ToArray();
        foreach (var (name, _) in failing) if (errorSince.TryGetValue(name, out double at)) since[name] ??= Iso(at);
        var health = new JsonObject { ["ages_s"] = ages, ["missing"] = missing, ["stuck"] = stuck, ["errors"] = new JsonObject(failing.Select(e => new KeyValuePair<string, JsonNode?>(e.Key, JsonValue.Create(e.Value)))), ["since"] = since };
        if (!warnings.IsEmpty) health["warnings"] = new JsonObject(warnings.Select(w => new KeyValuePair<string, JsonNode?>(w.Key, JsonValue.Create(w.Value)))); // Never part of the verdict.
        return health;
    }
    private static string Iso(double at) => DateTimeOffset.FromUnixTimeMilliseconds((long)(at * 1000)).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
    public JsonObject HealthResponse()
    {
        var health = Health(); bool ok = (health["missing"] as JsonArray)?.Count == 0 && (health["stuck"] as JsonArray)?.Count == 0 && (health["errors"] as JsonObject)?.Count == 0;
        var response = new JsonObject { ["status"] = ok ? "ok" : "degraded", ["service"] = "nexus-relay", ["runtime"] = "native", ["version"] = RelayPaths.Version, ["pid"] = Environment.ProcessId, ["host"] = RelayPaths.RelayHost(), ["workers"] = health, ["activities"] = RelayActivity.Snapshot() };
        NoteHealth(ok, health, response["activities"]!);
        return response;
    }
    /// <summary>
    /// The relay's log (its stderr, which the supervisor dates in nexus-relay.log) gets the health body whenever /health
    /// turns 503 or its cause changes, and one line when it is back to 200. 30/11 18:13 to 01/12 03:33: the workstation
    /// supervisor restarted a relay answering 503 and neither side had kept which worker was missing, stuck or failing.
    /// Logged on cause change only: the supervisor probes every 30 s.
    /// </summary>
    private void NoteHealth(bool ok, JsonObject health, JsonNode activities)
    {
        string cause = ok ? "" : new JsonObject { ["missing"] = health["missing"]!.DeepClone(), ["stuck"] = health["stuck"]!.DeepClone(), ["errors"] = health["errors"]!.DeepClone() }.ToJsonString();
        lock (healthGate)
        {
            if (cause == healthCause) return;
            bool wasDegraded = healthCause.Length > 0; healthCause = cause;
            if (ok) { if (wasDegraded) Console.Error.WriteLine($"health: ok again (HTTP 200) {RelayPaths.Version}"); return; }
        }
        Console.Error.WriteLine($"health: degraded (HTTP 503) {new JsonObject { ["version"] = RelayPaths.Version, ["workers"] = health.DeepClone(), ["activities"] = activities.DeepClone() }.ToJsonString()}");
    }
    public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; stop.Cancel(); try { Task.WaitAll(workers.Values.ToArray(), 15_000); } catch (AggregateException) { /* Workers end on cancellation; disposal goes on. */ } lock (receiptsGate) { receipts?.Dispose(); receipts = null; } stop.Dispose(); }
}
