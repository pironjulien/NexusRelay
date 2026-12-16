using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace NexusRelay.Tests;

/// <summary>
/// Stable contracts of the engine. Golden/contracts.json was recorded from the retired Python
/// engine (the proven oracle) on 30/10/2026: the native engine must keep answering exactly the same.
/// </summary>
public sealed class ContractTests : IDisposable
{
    private readonly Isolation iso = new();
    public void Dispose() => iso.Dispose();
    private static JsonObject Golden(string name) => JsonNode.Parse(File.ReadAllText(Paths.Golden(name)))!.AsObject();

    [Fact]
    public void Every_tool_schema_matches_the_recorded_oracle_and_is_valid_json_schema()
    {
        var native = (JsonArray)Native.Json("--schemas");
        var oracle = Golden("contracts.json")["tools"]!.AsObject();
        Assert.Equal(oracle.Select(p => p.Key).Order(), native.Select(t => t!["name"]!.ToString()).Order());
        foreach (var tool in native)
            foreach (string schema in new[] { "inputSchema", "outputSchema" })
            {
                Assert.True(JsonNode.DeepEquals(tool![schema], oracle[tool["name"]!.ToString()]![schema]), $"{tool["name"]} {schema}");
                if (tool[schema] is { } node) JsonSchema.FromText(node.ToJsonString());
            }
        var byName = native.ToDictionary(t => t!["name"]!.ToString());
        foreach (var (name, field, scalar, group) in new[] { ("send", "to", "codex", new[] { "codex", "antigravity" }), ("wait_reply", "id", "id-a", new[] { "id-a", "id-b" }) })
        {
            var schema = JsonSchema.FromText(byName[name]!["inputSchema"]!["properties"]![field]!.ToJsonString());
            bool Valid(string json) => schema.Evaluate(JsonElement.Parse(json)).IsValid;
            Assert.True(Valid(JsonSerializer.Serialize(scalar)) && Valid(JsonSerializer.Serialize(group)));
            Assert.False(Valid("[1]") || Valid("17"));
        }
    }

    [Fact]
    public void Every_typed_tool_returns_data_valid_against_its_output_schema()
    {
        var box = iso.Box();
        var ask = box.Post("claude", "codex", "fixture café 😀", "typed-fixture");
        var answer = box.Post("codex", "claude", "fixture answer", "typed-fixture", replyTo: ask.Id);
        var blocked = box.Post("claude", "codex", "fixture still unavailable", "typed-fixture");
        box.SetRingState(blocked.Id, new() { ["agent"] = "codex", ["incident"] = "fixture unavailable", ["incident_at"] = blocked.Created });
        var calls = new (string Name, JsonObject Args)[]
        {
            ("inbox", new()), ("read", new() { ["id"] = answer.Id }), ("track", new() { ["id"] = ask.Id }), ("reservations", new()),
            ("search", new() { ["query"] = "café" }), ("summary", new() { ["topic"] = "typed-fixture" }), ("status", new()),
        };
        var results = Native.Stdio("claude", calls.Select(c => Native.Call(c.Name, c.Args)).ToArray());
        var schemas = ((JsonArray)Native.Json("--schemas")).ToDictionary(t => t!["name"]!.ToString());
        foreach (var ((name, _), response) in calls.Zip(results))
        {
            var data = Native.Data(response);
            Assert.True(data["status"]?.ToString() == "success", name + data.ToJsonString());
            var evaluation = JsonSchema.FromText(schemas[name]!["outputSchema"]!.ToJsonString()).Evaluate(JsonElement.Parse(data.ToJsonString()), new EvaluationOptions { OutputFormat = OutputFormat.List });
            Assert.True(evaluation.IsValid, name + " " + JsonSerializer.Serialize(evaluation));
        }
    }
}
