using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>MCP Tasks extension (io.modelcontextprotocol/tasks, revision 2026-07-28) for wait_reply: a client that
/// declares the extension gets a task at once and polls tasks/get, so it keeps working while the peers answer
/// (Claude Code shows it in /tasks and resumes on the result). A client that does not declare it waits as before.</summary>
public static class RelayTasks
{
    public const string Extension = "io.modelcontextprotocol/tasks";
    public const string MetaClientCapabilities = "io.modelcontextprotocol/clientCapabilities";

    /// <summary>A finished task stays readable this long (ms), then it is purged.</summary>
    public const int TtlMs = 3_600_000;
    public const int PollIntervalMs = 2000;
    /// <summary>A client that has not polled a task for this long (PC asleep not counted) is gone: its wait stops there, or the
    /// reservation of the answers it did not fetch, which stay unread and are announced as any other.</summary>
    public const double SilentSeconds = 60;

    /// <summary>Tools answered as a task when the client allows it: the ones that wait on the peers.</summary>
    public static readonly HashSet<string> Backgroundable = new(StringComparer.Ordinal) { "wait_reply" };

    private sealed class Entry
    {
        public required string Id { get; init; }
        public required string Owner { get; init; }
        public required DateTimeOffset Created { get; init; }
        public DateTimeOffset Updated { get; set; }
        public string Status { get; set; } = "working";
        public JsonObject? Result { get; set; }
        public JsonObject? Error { get; set; }
        public string? Message { get; set; }
        public required Func<double> Awake { get; init; }
        public double Polled { get; set; }
        /// <summary>Marks the answers read, when the result is first given (<see cref="Shape"/>).</summary>
        public Action? Take { get; set; }
        public readonly object Gate = new();
    }

    private static readonly ConcurrentDictionary<string, Entry> Tasks = new(StringComparer.Ordinal);

    /// <summary>The request's client declared the Tasks extension in its per-request capabilities.</summary>
    public static bool Allowed(JsonObject request) =>
        request["params"]?["_meta"]?[MetaClientCapabilities]?["extensions"]?[Extension] is JsonObject;

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static JsonObject Shape(Entry task)
    {
        lock (task.Gate)
        {
            var shape = new JsonObject
            {
                ["taskId"] = task.Id,
                ["status"] = task.Status,
                ["createdAt"] = Stamp(task.Created),
                ["lastUpdatedAt"] = Stamp(task.Updated),
                ["ttlMs"] = TtlMs,
                ["pollIntervalMs"] = PollIntervalMs,
            };
            if (task.Message is not null) shape["statusMessage"] = task.Message;
            if (task.Status == "completed" && task.Result is not null)
            {
                shape["result"] = task.Result.DeepClone();
                task.Take?.Invoke(); task.Take = null; // Here, under the lock that gives the result: given and read are one step.
            }
            if (task.Status == "failed" && task.Error is not null) shape["error"] = task.Error.DeepClone();
            return shape;
        }
    }

    /// <summary>Starts the tool in the background and returns the CreateTaskResult (resultType "task"). run is the
    /// tool call itself; it is cancelled through the RpcRequest of scope "task:id" (tasks/cancel).</summary>
    public static JsonObject Start(string owner, string message, Func<JsonObject> run, Func<double>? awake = null)
    {
        Purge();
        var now = DateTimeOffset.UtcNow;
        var task = new Entry { Id = "relay-" + Guid.NewGuid().ToString("N"), Owner = owner, Created = now, Updated = now, Message = message, Awake = awake ?? RelayClock.Awake };
        task.Polled = task.Awake();
        Tasks[task.Id] = task;
        void End(string status, JsonObject? result = null, JsonObject? error = null, Action? take = null)
        {
            lock (task.Gate)
            {
                if (task.Status != "working") return;
                task.Status = status; task.Result = result; task.Error = error; task.Take = take;
                if (status == "completed") task.Message = null;
                task.Updated = DateTimeOffset.UtcNow;
            }
        }
        _ = Task.Run(() =>
        {
            try
            {
                using var request = new RpcRequest("task:" + task.Id, JsonValue.Create(task.Id)!, disconnected: () => { lock (task.Gate) return task.Awake() - task.Polled > SilentSeconds; }) { Background = true };
                bool Untaken() { lock (task.Gate) return task.Take is not null; }
                try
                {
                    var result = run();
                    End("completed", result, take: request.Handover?.Take);
                    // The answers stay reserved until the client fetches them, cancels or is gone.
                    while (Untaken()) { request.Check(); Thread.Sleep(100); }
                }
                finally { request.Handover?.Release(); }
            }
            catch (OperationCanceledException) { End("cancelled"); }
            catch (Exception failure)
            {
                // Boundary: a failed wait becomes a failed task with its JSON-RPC error, never a lost thread.
                End("failed", error: new JsonObject { ["code"] = -32603, ["message"] = failure.Message });
            }
        });
        var created = Shape(task);
        created["resultType"] = "task";
        return created;
    }

    /// <summary>tasks/get: the task's state, with its result once completed. Another agent's task is unknown.</summary>
    public static JsonObject Get(string owner, string? taskId)
    {
        Purge();
        if (taskId is null || !Tasks.TryGetValue(taskId, out var task) || task.Owner != owner)
            throw new RelayTaskError(-32602, "Unknown or expired task");
        RpcRequest.Current?.Check(); // A client that has already left is given nothing.
        lock (task.Gate) task.Polled = task.Awake();
        return Shape(task);
    }

    /// <summary>tasks/cancel: cooperative; the waiting tool stops at its next check.</summary>
    public static JsonObject Cancel(string owner, string? taskId)
    {
        if (taskId is null || !Tasks.TryGetValue(taskId, out var task) || task.Owner != owner)
            throw new RelayTaskError(-32602, "Unknown or expired task");
        lock (task.Gate)
        {
            if (task.Status == "working") { task.Status = "cancelled"; task.Updated = DateTimeOffset.UtcNow; }
        }
        RpcRequest.Cancel("task:" + task.Id, JsonValue.Create(task.Id)!);
        return new JsonObject();
    }

    private static void Purge()
    {
        var limit = DateTimeOffset.UtcNow.AddMilliseconds(-TtlMs);
        foreach (var (id, task) in Tasks)
            if (task.Status != "working" && task.Updated < limit) Tasks.TryRemove(id, out _);
    }
}

public sealed class RelayTaskError(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}
