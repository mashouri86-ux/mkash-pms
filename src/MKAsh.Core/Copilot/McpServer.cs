using System.Text.Json;
using System.Text.Json.Nodes;

namespace MKAsh.Core.Copilot;

/// <summary>One tool the server offers to Copilot.</summary>
public sealed record McpTool(string Name, string Title, string Description, JsonObject InputSchema);

/// <summary>A tool could not answer (bad input, not allowed for this role). The message goes back to Copilot as the tool's answer.</summary>
public sealed class McpToolException(string message) : Exception(message);

/// <summary>
/// A minimal Model Context Protocol server (JSON-RPC 2.0 over HTTP, "streamable HTTP" transport, stateless, JSON responses).
/// It only offers tools, and every Tamkeen tool is read-only. Kept free of ASP.NET so it can be tested on its own.
/// </summary>
public static class McpServer
{
    /// <summary>Protocol versions this server understands, newest first.</summary>
    public static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    public const string ServerName = "tamkeen";
    public const string ServerVersion = "1.0.0";

    /// <summary>
    /// Handles one JSON-RPC message (or a batch). Returns the response, or null when nothing is owed
    /// (a notification or a client's response), in which case the HTTP layer answers 202 Accepted.
    /// </summary>
    public static JsonNode? Handle(JsonNode? message, IReadOnlyList<McpTool> tools, Func<string, JsonObject, JsonNode> call, string instructions)
    {
        if (message is JsonArray batch)
        {
            var outs = new JsonArray();
            foreach (var m in batch)
                if (HandleOne(m, tools, call, instructions) is { } r) outs.Add(r);
            return outs.Count > 0 ? outs : null;
        }
        return HandleOne(message, tools, call, instructions);
    }

    private static JsonNode? HandleOne(JsonNode? message, IReadOnlyList<McpTool> tools, Func<string, JsonObject, JsonNode> call, string instructions)
    {
        if (message is not JsonObject req || req["jsonrpc"]?.ToString() != "2.0")
            return Error(null, -32600, "Invalid request: expected a JSON-RPC 2.0 object.");
        var method = req["method"]?.GetValueKind() == JsonValueKind.String ? req["method"]!.GetValue<string>() : null;
        var hasId = req.ContainsKey("id") && req["id"] is not null;
        var id = hasId ? req["id"]!.DeepClone() : null;
        if (method is null) return hasId ? Error(id, -32600, "Invalid request: no method.") : null; // a client's response: nothing to say
        if (!hasId) return null; // notifications (initialized, cancelled, ...) need no answer
        var p = req["params"] as JsonObject ?? new JsonObject();

        switch (method)
        {
            case "initialize":
            {
                var asked = p["protocolVersion"]?.ToString();
                var version = asked is not null && Versions.Contains(asked) ? asked : Versions[0];
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = version,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["title"] = "Tamkeen · تمكين", ["version"] = ServerVersion },
                    ["instructions"] = instructions,
                });
            }
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject
                {
                    ["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
                    {
                        ["name"] = t.Name,
                        ["title"] = t.Title,
                        ["description"] = t.Description,
                        ["inputSchema"] = t.InputSchema.DeepClone(),
                        ["annotations"] = new JsonObject { ["title"] = t.Title, ["readOnlyHint"] = true, ["destructiveHint"] = false, ["idempotentHint"] = true, ["openWorldHint"] = false },
                    }).ToArray()),
                });
            case "tools/call":
            {
                var name = p["name"]?.ToString();
                if (name is null || tools.All(t => t.Name != name)) return Error(id, -32602, $"Unknown tool: {name}");
                var args = p["arguments"] as JsonObject ?? new JsonObject();
                try
                {
                    var data = call(name, args);
                    var res = new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString(Json) }),
                        ["isError"] = false,
                    };
                    if (data is JsonObject o) res["structuredContent"] = o.DeepClone();
                    return Result(id, res);
                }
                catch (McpToolException ex)
                {
                    return Result(id, new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = ex.Message }),
                        ["isError"] = true,
                    });
                }
            }
            default:
                return Error(id, -32601, $"Method not found: {method}");
        }
    }

    /// <summary>Arabic stays readable in the text Copilot gets.</summary>
    public static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Result(JsonNode? id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    public static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
