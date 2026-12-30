using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>
/// Codex's official app server (<c>codex app-server</c>: JSON-RPC, one JSON object per line on its standard input and
/// output), run hidden by the relay's own engine. It is the interface OpenAI gives integrations (the Codex desktop app
/// and its IDE extensions drive the same engine through it): threads, turns, archiving. The relay never opens a
/// debugging port on the Codex app and never touches its window.
/// </summary>
public sealed class CodexAppServer : IDisposable
{
    private readonly TextWriter input;
    private readonly Process? process;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> pending = new();
    private readonly Func<string, JsonObject, JsonObject?> answer;
    private readonly object writeGate = new();
    private long next;
    private volatile bool closed;
    /// <summary>Every notification the server sends (method, params).</summary>
    public event Action<string, JsonObject>? Notified;
    public bool Alive => !closed && (process is null || !process.HasExited);
    public string? Engine { get; }

    /// <summary>Over any pair of streams: <paramref name="output"/> is what the server writes, <paramref name="input"/> what it reads.</summary>
    public CodexAppServer(TextWriter input, TextReader output, Process? process = null, string? engine = null, Func<string, JsonObject, JsonObject?>? answer = null)
    {
        this.input = input; this.process = process; Engine = engine; this.answer = answer ?? Answer;
        var reader = new Thread(() => Read(output)) { IsBackground = true, Name = "codex-app-server" };
        reader.Start();
    }

    /// <summary>Starts the signed Codex engine's app server, hidden, and initializes the session.</summary>
    public static CodexAppServer Start(string engine, string client = "nexus_relay")
    {
        var start = new ProcessStartInfo(engine, "app-server -c thread_unload_delay_secs=0") // A thread the relay lets go of is closed at once (60 s by default).
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            // Codex reads JSON lines: its standard input must start without a byte order mark.
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(engine) ?? "",
        };
        var process = Process.Start(start) ?? throw new RelayError("Codex app server did not start");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.StandardInput.NewLine = "\n";
        var server = new CodexAppServer(process.StandardInput, process.StandardOutput, process, engine);
        try { server.Initialize(client); }
        catch { server.Dispose(); throw; }
        return server;
    }

    // experimentalApi: thread/queue/* needs it, for the whole connection (ordinary wakes work with it: AnswerReturnTests).
    public void Initialize(string client = "nexus_relay")
    {
        Request("initialize", new() { ["clientInfo"] = new JsonObject { ["name"] = client, ["title"] = "NexusRelay", ["version"] = RelayPaths.Version }, ["capabilities"] = new JsonObject { ["experimentalApi"] = true } }, TimeSpan.FromSeconds(30));
        Send(new JsonObject { ["method"] = "initialized" });
    }

    /// <summary>Sends a request and waits for its result; a JSON-RPC error, a timeout or a stopped server is a RelayError.</summary>
    public JsonObject Request(string method, JsonObject parameters, TimeSpan? timeout = null)
    {
        if (!Alive) throw new RelayError("Codex app server stopped");
        long id = Interlocked.Increment(ref next);
        var waiter = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = waiter;
        try
        {
            Send(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters });
            if (!waiter.Task.Wait(timeout ?? TimeSpan.FromSeconds(60))) throw new RelayError($"Codex app server did not answer {method}");
            var reply = waiter.Task.Result;
            if (reply["error"] is JsonObject error) throw new RelayError($"Codex refused {method}: {error["message"]}", error["message"]?.ToString() ?? "");
            return reply["result"] as JsonObject ?? new();
        }
        catch (AggregateException e) when (e.InnerException is RelayError inner) { throw inner; }
        finally { pending.TryRemove(id, out _); }
    }

    /// <summary>
    /// Lets go of a thread (<c>thread/unsubscribe</c>) and waits until the engine says it is closed. Something queued there in
    /// between is never answered, nor is anything asked of that thread's queue afterwards, until the server restarts (engine of
    /// Codex 26.1218: 2 tries out of 32 on 30/12/2026, none out of 32 once closed). Other threads go on.
    /// </summary>
    public void Unsubscribe(string thread, TimeSpan? timeout = null)
    {
        using var closed = new ManualResetEventSlim();
        void Heard(string method, JsonObject parameters) { if (method == "thread/closed" && parameters["threadId"]?.ToString() == thread) closed.Set(); }
        Notified += Heard;
        try
        {
            var reply = Request("thread/unsubscribe", new() { ["threadId"] = thread }, timeout);
            if (reply["status"]?.ToString() == "unsubscribed" && !closed.Wait(ThreadCloseWait)) Console.Error.WriteLine($"codex thread {thread} released, not closed after {ThreadCloseWait.TotalSeconds:0} s");
        }
        finally { Notified -= Heard; }
    }
    private static readonly TimeSpan ThreadCloseWait = TimeSpan.FromSeconds(5);

    private void Send(JsonObject message)
    {
        string line = message.ToJsonString();
        lock (writeGate)
        {
            try { input.Write(line); input.Write('\n'); input.Flush(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { Close(); throw new RelayError("Codex app server stopped"); }
        }
    }

    private void Read(TextReader output)
    {
        try
        {
            string? line;
            while ((line = output.ReadLine()) is not null)
            {
                if (line.Length == 0) continue;
                JsonObject? message;
                try { message = JsonNode.Parse(line) as JsonObject; }
                catch (System.Text.Json.JsonException) { continue; } // Not a protocol line: never acted on.
                if (message is null) continue;
                string? method = message["method"]?.ToString();
                JsonNode? id = message["id"];
                if (method is null && id is not null)
                {
                    if (id.GetValueKind() == System.Text.Json.JsonValueKind.Number && pending.TryGetValue(id.GetValue<long>(), out var waiter)) waiter.TrySetResult(message);
                    continue;
                }
                var parameters = message["params"] as JsonObject ?? new();
                if (method is null) continue;
                if (id is not null) Reply(id, method, parameters);
                else
                {
                    try { Notified?.Invoke(method, parameters); }
                    catch (Exception e) { Console.Error.WriteLine($"codex app server notification {method}: {e.Message}"); } // Boundary: a listener never stops the reader.
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { /* Server gone: pending requests fail below. */ }
        finally { Close(); }
    }

    private void Reply(JsonNode id, string method, JsonObject parameters)
    {
        JsonObject? result = null;
        try { result = answer(method, parameters); }
        catch (Exception e) { Console.Error.WriteLine($"codex app server request {method}: {e.Message}"); } // Boundary: an unanswered request is refused below.
        var reply = new JsonObject { ["id"] = id.DeepClone() };
        if (result is not null) reply["result"] = result;
        else reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"NexusRelay does not handle {method}" };
        try { Send(reply); } catch (RelayError) { /* Server gone. */ }
    }

    /// <summary>
    /// What the relay answers when the engine asks its client something. Nobody is in front of a relay wake (the user
    /// does not read relay chats): an approval is declined (the turn goes on without that action), a question to the
    /// user gets no answer, an MCP elicitation is declined. Codex asks nothing under the user's usual settings
    /// (<c>approval_policy = "never"</c>); anything else is refused as unhandled.
    /// </summary>
    public static JsonObject? Answer(string method, JsonObject parameters) => method switch
    {
        "item/commandExecution/requestApproval" or "item/fileChange/requestApproval" => new() { ["decision"] = "decline" },
        "execCommandApproval" or "applyPatchApproval" => new() { ["decision"] = "denied" },
        "item/tool/requestUserInput" => new() { ["answers"] = new JsonObject() },
        "mcpServer/elicitation/request" => new() { ["action"] = "decline" },
        "item/permissions/requestApproval" => new() { ["permissions"] = new JsonObject(), ["scope"] = "turn" },
        _ => null,
    };

    private void Close()
    {
        if (closed) return;
        closed = true;
        foreach (var (_, waiter) in pending) waiter.TrySetException(new RelayError("Codex app server stopped"));
    }

    public void Dispose()
    {
        Close();
        try { input.Dispose(); } catch (IOException) { /* Already closed. */ }
        if (process is null) return;
        try
        {
            // Stopped with the commands it started (its catalogues' remote checks), and waited for.
            if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* Already gone. */ }
        process.Dispose();
    }

    /// <summary>
    /// The Codex engine of the installed Codex app (Microsoft Store package <c>OpenAI.Codex</c>): the one beside the
    /// running app, else the newest registered package's. Only files under <c>Program Files\WindowsApps</c>, which only
    /// Windows' package manager writes; never another download or a copy elsewhere.
    /// </summary>
    public static string? FindEngine()
    {
        if (Environment.GetEnvironmentVariable("NEXUS_RELAY_CODEX_ENGINE") == "none") return null; // tests: never the real engine
        var candidates = new List<string>();
        foreach (var app in Process.GetProcessesByName("ChatGPT"))
            using (app)
            {
                try { if (app.MainModule?.FileName is string exe && AppLifecycle.InstalledExecutable("codex", exe)) candidates.Add(Path.Join(Path.GetDirectoryName(exe), "resources", "codex.exe")); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* Inaccessible process. */ }
            }
        using (var packages = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
        {
            foreach (string name in (packages?.GetSubKeyNames() ?? []).Where(n => n.StartsWith("OpenAI.Codex_", StringComparison.Ordinal)).OrderByDescending(PackageVersion))
            {
                using var key = packages!.OpenSubKey(name);
                if (key?.GetValue("PackageRootFolder") is string root) candidates.Add(Path.Join(root, "app", "resources", "codex.exe"));
            }
        }
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(c => Trusted(c) && File.Exists(c));
    }
    /// <summary>A Codex engine shipped in the Store package: <c>Program Files\WindowsApps\OpenAI.Codex_…\app\resources\codex.exe</c>.</summary>
    public static bool Trusted(string path)
    {
        string full = Path.GetFullPath(path);
        string apps = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + "\\";
        if (!full.StartsWith(apps + "OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)) return false;
        string rest = full[apps.Length..];
        return rest.IndexOf('\\') is int cut and > 0 && rest[(cut + 1)..].Equals(@"app\resources\codex.exe", StringComparison.OrdinalIgnoreCase);
    }
    /// <summary>The version in a package full name (OpenAI.Codex_26.1212.4238.0_x64__…).</summary>
    public static Version PackageVersion(string fullName)
        => fullName.Split('_') is { Length: > 1 } parts && Version.TryParse(parts[1], out var version) ? version : new Version(0, 0);
}
