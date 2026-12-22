using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>
/// <c>NexusRelay.exe --bridge &lt;url&gt;</c>: the stdio side of the Antigravity Marketplace plugin. Antigravity starts
/// plugin servers over stdio and expands only <c>${PLUGIN_ROOT}</c>, so a Marketplace copy cannot name this PC's token
/// (<c>NEXUS_MCP_TOKEN</c>, else <c>%USERPROFILE%\.nexus\mcp-token.txt</c>). Each JSON-RPC line read on stdin is posted
/// to the local daemon (MCP Streamable HTTP) with that token, and every reply, JSON or event stream, is written back
/// one line each. A request that cannot be delivered is answered with a JSON-RPC error saying how to get the daemon.
/// </summary>
public sealed class StdioBridge
{
    public const string Flag = "--bridge";
    public const string PointerFlag = "--engine-pointer";
    public const string Product = "NexusRelay";

    /// <summary>
    /// <c>~\.nexus\nexus-relay\engine.txt</c>: the engine installed on this PC, for the Antigravity Marketplace
    /// launcher (<c>plugin\antigravity\scripts\start.cmd</c>), which can only name its own folder and the user
    /// profile. One line, <c>&lt;version&gt;|&lt;path&gt;</c>: the version lets the launcher refuse an engine older
    /// than its bridge contract; the path is the immutable versioned copy install.ps1 runs (never the stable
    /// <c>bin</c> folder, which an install renames), relative to the user profile when inside it (plain ASCII that
    /// cmd.exe reads in any code page), else absolute. Written atomically, only when it changes. Returns the file.
    /// </summary>
    public static string WritePointer(string executable)
    {
        string home = RelayPaths.UserHome();
        string state = Path.Join(home, ".nexus", "nexus-relay");
        string file = Path.Join(state, "engine.txt");
        string full = Path.GetFullPath(executable);
        string relative = Path.GetRelativePath(home, full);
        string path = Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal) ? full : relative;
        string text = RelayPaths.Version + "|" + path + "\r\n";
        if (File.Exists(file) && File.ReadAllText(file, Utf8) == text) return file;
        Directory.CreateDirectory(state);
        string temporary = file + ".tmp-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(temporary, text, Utf8);
        File.Move(temporary, file, true);
        return file;
    }

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly object gate = new();
    private readonly HttpClient http;
    private readonly Stream output;
    private readonly TextWriter error;
    private readonly Uri url;
    private readonly Func<string?>? shared;
    private volatile string? token;
    private volatile string? session;

    /// <param name="shared">Reads the token of the shared file, tried once when the daemon refuses <paramref name="token"/>:
    /// read at that moment, an installation may have written it after this bridge started.</param>
    public StdioBridge(HttpClient http, Stream output, TextWriter error, Uri url, string? token, Func<string?>? shared = null)
    {
        this.http = http; this.output = output; this.error = error; this.url = url; this.token = token; this.shared = shared;
    }

    /// <summary>Entry point of <c>--bridge &lt;url&gt;</c> on the process's own stdin, stdout and stderr.</summary>
    public static async Task<int> RunCliAsync(string[] args)
    {
        int at = Array.IndexOf(args, Flag);
        if (at < 0 || at + 1 >= args.Length || !Uri.TryCreate(args[at + 1], UriKind.Absolute, out var url))
        {
            await Console.Error.WriteLineAsync("Usage: NexusRelay.exe --bridge <http://127.0.0.1:port/mcp?agent=...>").ConfigureAwait(false);
            return 2;
        }
        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var input = new StreamReader(Console.OpenStandardInput(), Utf8);
        using var output = Console.OpenStandardOutput();
        var error = new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true };
        await using (error.ConfigureAwait(false))
            return await new StdioBridge(http, output, error, url, Token(), SharedToken).RunAsync(input).ConfigureAwait(false);
    }

    /// <summary>The local token: <c>NEXUS_MCP_TOKEN</c>, else the trimmed <c>~\.nexus\mcp-token.txt</c>, else none.</summary>
    public static string? Token()
    {
        string? token = Environment.GetEnvironmentVariable("NEXUS_MCP_TOKEN");
        return string.IsNullOrWhiteSpace(token) ? SharedToken() : token;
    }

    private static string? SharedToken()
    {
        string file = Path.Combine(RelayPaths.UserHome(), ".nexus", "mcp-token.txt");
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; /* The daemon's refusal then says it. */ }
    }

    /// <summary>Relays every line of <paramref name="input"/> until it ends, then closes the HTTP session.</summary>
    public async Task<int> RunAsync(TextReader input)
    {
        var pending = new List<Task>();
        string? line;
        while ((line = await input.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            if (line.Trim().Length == 0) continue;
            string message = line;
            var task = Task.Run(() => ForwardAsync(message));
            // The session id comes with the initialize reply: nothing else is sent before it.
            if (session is null && message.Contains("\"initialize\"", StringComparison.Ordinal)) await task.ConfigureAwait(false);
            lock (pending) { pending.RemoveAll(t => t.IsCompleted); pending.Add(task); }
        }
        Task[] left;
        lock (pending) left = [.. pending];
        try { await Task.WhenAll(left).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (TimeoutException) { /* Replies still streaming after 5 s are dropped with the process, as before. */ }
        if (session is not null)
        {
            try
            {
                using var bye = new HttpRequestMessage(HttpMethod.Delete, url);
                Authorize(bye);
                using var cut = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var _ = await http.SendAsync(bye, cut.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { /* The daemon ends idle sessions itself. */ }
        }
        return 0;
    }

    private void Authorize(HttpRequestMessage request) => Authorize(request, token);

    private void Authorize(HttpRequestMessage request, string? bearer)
    {
        if (!string.IsNullOrEmpty(bearer)) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
        if (session is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
    }

    private async Task ForwardAsync(string message)
    {
        try
        {
            string? sent = token;
            var first = await SendAsync(message, sent).ConfigureAwait(false);
            // An app opened before an installation keeps the NEXUS_MCP_TOKEN of that time. A refused token means the
            // daemon did nothing with the message: it is sent once more with the token of the shared file.
            if (first.StatusCode == System.Net.HttpStatusCode.Unauthorized && shared?.Invoke() is { Length: > 0 } fresh && fresh != sent)
            {
                first.Dispose();
                first = await SendAsync(message, fresh).ConfigureAwait(false);
                if (first.StatusCode != System.Net.HttpStatusCode.Unauthorized) token = fresh;
            }
            using var response = first;
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids)) foreach (string id in ids) session = id;
            if (!response.IsSuccessStatusCode)
            {
                // The daemon's own JSON-RPC error says more than its HTTP code (unsupported version, unknown method…).
                string refusal = (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Trim();
                if (Parse(refusal) is { } answer && answer["jsonrpc"] is not null && answer["error"] is not null && Parse(message)?["id"] is not null) { Write(answer.ToJsonString()); return; }
                Fail(message, $"{Product} answered HTTP {(int)response.StatusCode}.");
                return;
            }
            string type = response.Content.Headers.ContentType?.MediaType ?? "";
            using var body = new StreamReader(await response.Content.ReadAsStreamAsync().ConfigureAwait(false), Utf8);
            if (type.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var data = new StringBuilder();
                string? row;
                while ((row = await body.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    if (row.StartsWith("data:", StringComparison.Ordinal)) data.Append(row.AsSpan(row.Length > 5 && row[5] == ' ' ? 6 : 5));
                    else if (row.Length == 0 && data.Length > 0) { Write(data.ToString()); data.Clear(); }
                }
                if (data.Length > 0) Write(data.ToString());
            }
            else
            {
                string text = (await body.ReadToEndAsync().ConfigureAwait(false)).Trim();
                if (text.Length > 0) Write(text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal));
            }
        }
        catch (Exception e)
        {
            var root = e;
            while (root.InnerException is not null) root = root.InnerException;
            Fail(message, $"{Product} is not reachable on this PC ({root.Message}). Install or start it: ask the agent to follow the {Product} skill.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string message, string? bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(message, Utf8, "application/json") };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        Authorize(request, bearer);
        Modern(request, message);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
    }

    /// <summary>MCP 2026-07-28 repeats the version, the method and the tool's name in the HTTP headers.</summary>
    private static void Modern(HttpRequestMessage request, string message)
    {
        if (Parse(message) is not { } body || StatelessMcp.RequestedVersion(body) is not { } version) return;
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", version);
        if (body["method"]?.ToString() is { } method) request.Headers.TryAddWithoutValidation("Mcp-Method", method);
        if (body["params"]?["name"]?.ToString() is { } name)
            request.Headers.TryAddWithoutValidation("Mcp-Name", name.All(c => c is > ' ' and < (char)127) ? name : "=?base64?" + Convert.ToBase64String(Utf8.GetBytes(name)) + "?=");
    }

    private static JsonObject? Parse(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Reports <paramref name="reason"/> on stderr and, for a request (id and method), as its JSON-RPC error.</summary>
    private void Fail(string message, string reason)
    {
        lock (gate) error.WriteLine(reason);
        var parsed = Parse(message);
        if (parsed is null || !parsed.TryGetPropertyValue("id", out var id) || !parsed.ContainsKey("method")) return;
        var reply = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = new JsonObject { ["code"] = -32000, ["message"] = reason },
        };
        Write(reply.ToJsonString());
    }

    private void Write(string json)
    {
        byte[] bytes = Utf8.GetBytes(json + "\n");
        lock (gate) { output.Write(bytes, 0, bytes.Length); output.Flush(); }
    }
}
