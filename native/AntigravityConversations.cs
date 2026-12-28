using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>Antigravity said no to this very request (<paramref name="code"/>): nothing was created.</summary>
/// <param name="absent">The API itself answered that the conversation does not exist, not only that a page was not found.</param>
public sealed class AntigravityRefusal(string code, string message, bool absent = false) : Exception(message) { public string Code { get; } = code; public bool Absent { get; } = absent; }

/// <summary>
/// Antigravity's official Conversation Management API (Antigravity 2.35.0, 23/11/2026; its built-in "conversations"
/// skill): `product.v1.ConversationService` over Connect HTTP+JSON on the running language server. Antigravity gives
/// its address and CSRF token to the scripts and plugins it starts, the relay's registered sidecar included
/// (`ANTIGRAVITY_LS_ADDRESS`, `ANTIGRAVITY_CSRF_TOKEN`). It replaces the relay's clicks through Antigravity's debugging
/// port: Google's terms allow the unmodified harness "through its supported interfaces" only.
/// </summary>
public static class AntigravityConversations
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectCallback = Connect }) { Timeout = Timeout.InfiniteTimeSpan };
    /// <summary>Antigravity gives "localhost" but listens on 127.0.0.1 only: tried first, ::1 cost two seconds (28/12/2026).</summary>
    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken cancel)
    {
        var end = context.DnsEndPoint;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            if (end.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) await socket.ConnectAsync([IPAddress.Loopback, IPAddress.IPv6Loopback], end.Port, cancel).ConfigureAwait(false);
            else await socket.ConnectAsync(end, cancel).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
    private static string? Address => Environment.GetEnvironmentVariable("ANTIGRAVITY_LS_ADDRESS")?.Trim() is { Length: > 0 } address ? address : null;
    private static string? Token => Environment.GetEnvironmentVariable("ANTIGRAVITY_CSRF_TOKEN")?.Trim() is { Length: > 0 } token ? token : null;
    /// <summary>True inside a process Antigravity started (its sidecar), where the API address and token are given.</summary>
    public static bool Available => Address is not null && Token is not null;
    /// <summary>The request a call sends: method URL and JSON body (the token is added as a header, never logged).</summary>
    public static (Uri Url, string Body) Request(string address, string method, JsonObject body)
        => (new Uri($"http://{address}/product.v1.ConversationService/{method}"), body.ToJsonString());
    public static JsonObject Call(string method, JsonObject body, double seconds = 10)
    {
        if (Address is not string address || Token is not string token) throw new AntigravityRefusal("no API", "Antigravity Conversation API unavailable outside Antigravity's sidecar");
        var (url, json) = Request(address, method, body);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Connect-Protocol-Version", "1");
        request.Headers.Add("x-antigravity-csrf-token", token);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        HttpResponseMessage response;
        try { response = Http.Send(request, limit.Token); }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConnectionError) { throw new AntigravityRefusal("no answer", e.Message); }
        using var answer = response;
        string text = response.Content.ReadAsStringAsync(limit.Token).GetAwaiter().GetResult();
        // 501: the method does not exist in this Antigravity. 408 and the other 5xx leave the outcome unknown.
        if ((int)response.StatusCode is >= 400 and < 500 and not 408 or 501)
        {
            string? said = null;
            try { said = (JsonNode.Parse(text) as JsonObject)?["code"]?.ToString(); } catch (System.Text.Json.JsonException) { /* Not the API's own answer. */ }
            throw new AntigravityRefusal($"HTTP {(int)response.StatusCode}", $"Antigravity Conversation API {method} refused ({(int)response.StatusCode})", said == "not_found");
        }
        if (!response.IsSuccessStatusCode) throw new RelayError($"Antigravity Conversation API {method} failed ({(int)response.StatusCode})");
        return JsonNode.Parse(text) as JsonObject ?? throw new RelayError($"Antigravity Conversation API {method} answer unreadable");
    }
    /// <summary>Creates a conversation in the user's project, the prompt sent at once, and returns its id.</summary>
    public static string Create(string project, string title, string prompt)
    {
        var made = Call("CreateConversation", new() { ["projectId"] = project, ["title"] = title, ["prompt"] = new JsonArray(new JsonObject { ["text"] = prompt }) }, 120);
        return made["conversation"]?["id"]?.ToString() is string id && RelayPaths.IsConversationId(id) ? id : throw new AgentApiFailure("Antigravity did not return a conversation identifier", uncertain: true);
    }
    /// <summary>A conversation's metadata: archived or not, running or idle. Never its content.</summary>
    public static (bool Archived, string? Run) Look(string id)
    {
        var answer = Call("GetConversation", new() { ["conversationId"] = id });
        var found = answer["conversation"] as JsonObject ?? answer;
        return (AppTransport.Truth(found["annotations"]?["archived"]), found["state"]?["runState"]?.ToString());
    }
    /// <summary>Archives a conversation (its transcript is kept); true once the answer shows it archived.</summary>
    public static bool Archive(string id)
    {
        var answer = Call("UpdateConversation", new() { ["conversationId"] = id, ["annotations"] = new JsonObject { ["archived"] = true } });
        return (answer["conversation"] ?? answer)?["annotations"]?["archived"]?.GetValue<bool>() == true;
    }
}
