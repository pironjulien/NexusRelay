using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexusRelay;

/// <summary>
/// A tool call's arguments checked against the tool's own input schema before anything runs: a missing, unknown or
/// mistyped one is named. due_min sent as "30" was silently dropped (a request without its deadline) and info sent as
/// "true" failed with a .NET message naming no field. The unambiguous written forms ("30", "true", one text for a list)
/// are taken for what they say.
/// </summary>
public static class ToolArguments
{
    private static readonly Lazy<Dictionary<string, JsonObject>> Schemas = new(() => McpServer.BuildToolsList().OfType<JsonObject>()
        .ToDictionary(t => t["name"]!.ToString(), t => (JsonObject)t["inputSchema"]!, StringComparer.Ordinal));

    public static bool Known(string tool) => Schemas.Value.ContainsKey(tool);

    public static JsonObject Check(string tool, JsonObject args)
    {
        if (!Schemas.Value.TryGetValue(tool, out var schema)) return args;
        var properties = schema["properties"] as JsonObject ?? [];
        var known = string.Join(", ", properties.Select(p => p.Key));
        var checkedArgs = new JsonObject();
        foreach (var (name, value) in args)
        {
            if (properties[name] is not JsonObject property)
                throw new RelayError(RelayPaths.Tr($"{tool}: unknown argument {name} (known: {known})", $"{tool} : argument inconnu {name} (connus : {known})"));
            if (value is null) continue;   // null is an argument left out
            var types = Types(property).ToList();
            checkedArgs[name] = types.Select(t => Convert(value, t)).FirstOrDefault(v => v is not null)
                ?? throw new RelayError(RelayPaths.Tr(
                    $"{tool}: {name} must be {string.Join(" or ", types.Where(t => t != "null"))}, not {value.GetValueKind()}",
                    $"{tool} : {name} doit être {string.Join(" ou ", types.Where(t => t != "null"))}, pas {value.GetValueKind()}"));
        }
        foreach (var required in (schema["required"] as JsonArray ?? []).Select(r => r!.ToString()).Where(r => checkedArgs[r] is null))
            throw new RelayError(RelayPaths.Tr($"{tool}: {required} is required", $"{tool} : {required} est obligatoire"));
        return checkedArgs;
    }

    private static IEnumerable<string> Types(JsonObject property) => property["anyOf"] is JsonArray any
        ? any.OfType<JsonObject>().Select(a => a["type"]?.ToString() ?? "") : [property["type"]?.ToString() ?? ""];

    private static JsonNode? Convert(JsonNode value, string type)
    {
        var kind = value.GetValueKind();
        string? text = kind == JsonValueKind.String ? value.GetValue<string>() : null;
        return type switch
        {
            "string" => text is not null ? value.DeepClone() : null,
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False ? value.DeepClone() : bool.TryParse(text, out bool b) ? JsonValue.Create(b) : null,
            "integer" => kind == JsonValueKind.Number ? Whole(value) : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i) ? JsonValue.Create(i) : null,
            "array" => value is JsonArray list ? list.All(x => x?.GetValueKind() == JsonValueKind.String) ? value.DeepClone() : null : text is not null ? new JsonArray((JsonNode)JsonValue.Create(text)) : null,
            _ => null,
        };
    }

    private static JsonValue? Whole(JsonNode number) =>
        double.TryParse(number.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d == Math.Truncate(d) && Math.Abs(d) <= int.MaxValue ? JsonValue.Create((int)d) : null;
}
