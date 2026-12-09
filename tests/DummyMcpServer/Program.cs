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
    private static bool exitAfterList;
    private static bool hangPing;
    private static bool noPing;
    private static string? exitAfterListStderr;

    private static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Utf8NoBom;
        Console.OutputEncoding = Utf8NoBom;

        if (TryHandleImmediateExit(args, out int exitCode))
            return exitCode;

        ConfigureRuntimeModes(args);
        EmitStartupStderrIfRequested(args);
        WritePidFileIfRequested(args);

        using var reader = new StreamReader(Console.OpenStandardInput(), Utf8NoBom, detectEncodingFromByteOrderMarks: false);
        await using var writer = new StreamWriter(Console.OpenStandardOutput(), Utf8NoBom) { AutoFlush = true };

        string? line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            (JsonNode? response, bool shouldExitAfterResponse) = await HandleLineAsync(line).ConfigureAwait(false);
            if (response is not null)
            {
                await writer.WriteLineAsync(response.ToJsonString()).ConfigureAwait(false);
            }
            if (shouldExitAfterResponse)
            {
                if (!string.IsNullOrEmpty(exitAfterListStderr))
                    Console.Error.WriteLine(exitAfterListStderr);
                return 1;
            }
        }

        return 0;
    }

    private static bool TryHandleImmediateExit(string[] args, out int exitCode)
    {
        int? configuredCode = null;
        string? stderrMessage = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--exit-code", StringComparison.Ordinal) &&
                int.TryParse(args[i + 1], out int parsed))
            {
                configuredCode = parsed;
            }
            else if (string.Equals(args[i], "--stderr", StringComparison.Ordinal))
            {
                stderrMessage = args[i + 1];
            }
        }

        if (configuredCode is null)
        {
            exitCode = 0;
            return false;
        }

        if (!string.IsNullOrEmpty(stderrMessage))
            Console.Error.WriteLine(stderrMessage);

        exitCode = configuredCode.Value;
        return true;
    }

    private static void ConfigureRuntimeModes(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--exit-after-list", StringComparison.Ordinal))
            {
                exitAfterList = true;
            }
            else if (string.Equals(args[i], "--no-ping", StringComparison.Ordinal))
            {
                noPing = true;
            }
            else if (string.Equals(args[i], "--hang-ping", StringComparison.Ordinal))
            {
                hangPing = true;
            }
            else if (string.Equals(args[i], "--stderr", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                exitAfterListStderr = args[i + 1];
            }
        }
    }

    private static void EmitStartupStderrIfRequested(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--emit-stderr-lines", StringComparison.Ordinal) &&
                int.TryParse(args[i + 1], out int count) &&
                count > 0)
            {
                string secret = Environment.GetEnvironmentVariable("DUMMY_SECRET") ?? string.Empty;
                for (int n = 1; n <= count; n++)
                {
                    string suffix = string.IsNullOrEmpty(secret) ? string.Empty : $" secret={secret}";
                    Console.Error.WriteLine($"stderr-line-{n}{suffix}");
                }
                break;
            }
        }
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

    private static async Task<(JsonNode? Response, bool ShouldExitAfterResponse)> HandleLineAsync(string line)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return (null, false);
        }

        if (root is not JsonObject req)
            return (null, false);

        string? method = req["method"]?.GetValue<string>();
        JsonNode? id = req["id"]?.DeepClone();

        // Notifications have no "id" -> never send a JSON-RPC response.
        if (id is null)
            return (null, false);

        if (string.IsNullOrEmpty(method))
            return (ErrorResponse(id, -32600, "Invalid Request"), false);

        switch (method)
        {
            case "initialize":
                return (HandleInitialize(id, req["params"] as JsonObject), false);
            case "ping":
                if (hangPing)
                    return (null, false);
                if (noPing)
                    return (ErrorResponse(id, -32601, "Method not found: ping"), false);
                return (ResultResponse(id, new JsonObject()), false);
            case "tools/list":
                return (HandleListTools(id), exitAfterList);
            case "tools/call":
                return (await HandleCallToolAsync(id, req["params"] as JsonObject).ConfigureAwait(false), false);
            default:
                // Returning -32601 (Method not found) lets ModelContextProtocol.Core 2.4.1's
                // server/discover probe fall back immediately to initialize.
                return (ErrorResponse(id, -32601, $"Method not found: {method}"), false);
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
                const string errorPrefix = "__IS_ERROR__:";
                if (message.StartsWith(errorPrefix, StringComparison.Ordinal))
                    return ToolTextResult(id, message[errorPrefix.Length..], isError: true);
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
