#nullable enable
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Tiny stdio MCP test server for RegressionTests (U4 §6).
// Implements JSON-RPC 2.0 over UTF-8 newline-delimited stdin/stdout without external network or packages.
// Supports optional "--pid-file <path>" to record its process ID so tests can verify clean termination.
internal static class Program
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Utf8NoBom;
        Console.OutputEncoding = Utf8NoBom;

        WritePidFileIfRequested(args);

        using var reader = new StreamReader(Console.OpenStandardInput(), Utf8NoBom, detectEncodingFromByteOrderMarks: false);
        await using var writer = new StreamWriter(Console.OpenStandardOutput(), Utf8NoBom) { AutoFlush = true };

        string? line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            JsonNode? response = await HandleLineAsync(line).ConfigureAwait(false);
            if (response is not null)
            {
                await writer.WriteLineAsync(response.ToJsonString()).ConfigureAwait(false);
            }
        }

        return 0;
    }

    private static void WritePidFileIfRequested(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--pid-file", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                File.WriteAllText(args[i + 1], Environment.ProcessId.ToString(), Utf8NoBom);
                break;
            }
        }
    }

    private static async Task<JsonNode?> HandleLineAsync(string line)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }

        if (root is not JsonObject req)
            return null;

        string? method = req["method"]?.GetValue<string>();
        JsonNode? id = req["id"]?.DeepClone();

        // Notifications have no "id" -> never send a JSON-RPC response.
        if (id is null)
            return null;

        if (string.IsNullOrEmpty(method))
            return ErrorResponse(id, -32600, "Invalid Request");

        switch (method)
        {
            case "initialize":
                return HandleInitialize(id, req["params"] as JsonObject);
            case "ping":
                return ResultResponse(id, new JsonObject());
            case "tools/list":
                return HandleListTools(id);
            case "tools/call":
                return await HandleCallToolAsync(id, req["params"] as JsonObject).ConfigureAwait(false);
            default:
                // Returning -32601 (Method not found) lets ModelContextProtocol.Core 2.4.1's
                // server/discover probe fall back immediately to initialize.
                return ErrorResponse(id, -32601, $"Method not found: {method}");
        }
    }

    private static JsonObject HandleInitialize(JsonNode id, JsonObject? @params)
    {
        string protocolVersion = @params?["protocolVersion"]?.GetValue<string>() ?? "2025-11-25";
        return ResultResponse(id, new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject()
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "dummy-mcp",
                ["version"] = "1.0.0"
            }
        });
    }

    private static JsonObject HandleListTools(JsonNode id)
    {
        var tools = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "echo",
                ["description"] = "Echoes back the provided message.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["message"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = "Text to echo back."
                        }
                    },
                    ["required"] = new JsonArray("message")
                },
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = true,
                    ["destructiveHint"] = false
                }
            },
            new JsonObject
            {
                ["name"] = "write_note",
                ["description"] = "Writes a note (non-read-only test tool).",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["text"] = new JsonObject { ["type"] = "string" }
                    },
                    ["required"] = new JsonArray("text")
                },
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = false,
                    ["destructiveHint"] = true
                }
            },
            new JsonObject
            {
                ["name"] = "unannotated_tool",
                ["description"] = "A tool without annotations.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject()
                }
            },
            new JsonObject
            {
                ["name"] = "long_text",
                ["description"] = "Returns a text payload of the specified length along with an ignored image block.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["length"] = new JsonObject { ["type"] = "integer" }
                    },
                    ["required"] = new JsonArray("length")
                },
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = true
                }
            },
            new JsonObject
            {
                ["name"] = "check_env",
                ["description"] = "Checks whether an environment variable matches an expected value.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["name"] = new JsonObject { ["type"] = "string" },
                        ["expected"] = new JsonObject { ["type"] = "string" }
                    },
                    ["required"] = new JsonArray("name", "expected")
                },
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = true
                }
            },
            new JsonObject
            {
                ["name"] = "slow_echo",
                ["description"] = "Waits before echoing.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["delayMs"] = new JsonObject { ["type"] = "integer" }
                    },
                    ["required"] = new JsonArray("delayMs")
                },
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = true
                }
            }
        };

        return ResultResponse(id, new JsonObject { ["tools"] = tools });
    }

    private static async Task<JsonObject> HandleCallToolAsync(JsonNode id, JsonObject? @params)
    {
        string toolName = @params?["name"]?.GetValue<string>() ?? string.Empty;
        JsonObject? arguments = @params?["arguments"] as JsonObject;

        switch (toolName)
        {
            case "echo":
            {
                string message = arguments?["message"]?.GetValue<string>() ?? string.Empty;
                return ToolTextResult(id, "echo:" + message);
            }
            case "write_note":
            {
                string text = arguments?["text"]?.GetValue<string>() ?? string.Empty;
                return ToolTextResult(id, "written:" + text);
            }
            case "unannotated_tool":
                return ToolTextResult(id, "unannotated:ok");
            case "long_text":
            {
                int length = arguments?["length"]?.GetValue<int>() ?? 5000;
                length = Math.Clamp(length, 0, 20000);
                return ResultResponse(id, new JsonObject
                {
                    ["isError"] = false,
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "image",
                            ["data"] = "AAAA",
                            ["mimeType"] = "image/png"
                        },
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = new string('X', length)
                        }
                    }
                });
            }
            case "check_env":
            {
                string envName = arguments?["name"]?.GetValue<string>() ?? string.Empty;
                string expected = arguments?["expected"]?.GetValue<string>() ?? string.Empty;
                string? actual = Environment.GetEnvironmentVariable(envName);
                string status = string.Equals(actual, expected, StringComparison.Ordinal)
                    ? "MATCH"
                    : (actual is null ? "MISSING" : "MISMATCH");
                return ToolTextResult(id, status);
            }
            case "slow_echo":
            {
                int delayMs = arguments?["delayMs"]?.GetValue<int>() ?? 2000;
                delayMs = Math.Clamp(delayMs, 0, 10000);
                await Task.Delay(delayMs).ConfigureAwait(false);
                return ToolTextResult(id, "slow:done");
            }
            default:
                return ErrorResponse(id, -32602, $"Unknown tool: {toolName}");
        }
    }

    private static JsonObject ToolTextResult(JsonNode id, string text, bool isError = false) =>
        ResultResponse(id, new JsonObject
        {
            ["isError"] = isError,
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            }
        });

    private static JsonObject ResultResponse(JsonNode id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    };

    private static JsonObject ErrorResponse(JsonNode id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };
}
