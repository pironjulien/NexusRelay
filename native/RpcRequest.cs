using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace NexusRelay;

public sealed class RpcRequest : IDisposable
{
    private static readonly AsyncLocal<RpcRequest?> Local = new();
    private static readonly ConcurrentDictionary<string, RpcRequest> Running = new();
    /// <summary>The scope of a client that opened no session: several conversations of the same agent share it.</summary>
    public const string Stateless = ":stateless";
    private readonly CancellationTokenSource cancelled = new();
    private readonly RpcRequest? previous;
    private readonly string key, name;
    private readonly Func<bool>? disconnected;
    private readonly Action<double, double>? progress;
    public static RpcRequest? Current => Local.Value;
    public RpcRequest(string scope, JsonNode id, Func<bool>? disconnected = null, Action<double, double>? progress = null)
    {
        // Ids are unique per client only: without a session, two conversations counting from 1 must neither refuse nor
        // cancel each other. Each request then has its own key; its closed connection is what cancels it.
        name = scope + "|" + id.ToJsonString(); this.disconnected = disconnected; this.progress = progress;
        key = scope.EndsWith(Stateless, StringComparison.Ordinal) ? name + "|" + Guid.NewGuid().ToString("N") : name;
        if (!Running.TryAdd(key, this)) throw new RelayError("Request ID already active in this session");
        previous = Local.Value; Local.Value = this;
    }
    /// <summary>Cancels the request this id names, only when it names a single one.</summary>
    public static void Cancel(string scope, JsonNode? id)
    {
        if (id is null) return;
        string wanted = scope + "|" + id.ToJsonString();
        if (Running.Values.Where(r => r.name == wanted).ToList() is not [var only]) return;
        try { only.cancelled.Cancel(); } catch (ObjectDisposedException) { /* It ended meanwhile. */ }
    }
    /// <summary>Set for a call that runs as a background task: its result reaches the client later, or never.</summary>
    public bool Background { get; init; }
    /// <summary>Left by a background wait_reply that found answers: marks them read once the client gets the result, and ends their reservation.</summary>
    public (Action Take, Action Release)? Handover { get; set; }
    public void Check() { if (disconnected?.Invoke() == true) { cancelled.Cancel(); } cancelled.Token.ThrowIfCancellationRequested(); }
    public void Progress(double elapsed, double total) { Check(); progress?.Invoke(elapsed, total); }
    public void Dispose() { Local.Value = previous; Running.TryRemove(key, out _); cancelled.Dispose(); }
}
