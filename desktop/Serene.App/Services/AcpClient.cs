#nullable enable
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

internal sealed record AcpSessionUpdate(
    string SessionUpdate,
    string? ToolCallId,
    string? Title,
    string? Kind,
    string? Status,
    string? DetailText,
    string? PathHint);

internal sealed record AcpPromptResult(
    string StopReason,
    string Text,
    bool SawGateDenial);

internal sealed class AcpRpcException : Exception
{
    public AcpRpcException(int code, string rpcMessage, string? detail = null)
        : base(string.IsNullOrWhiteSpace(detail) ? rpcMessage : $"{rpcMessage} ({detail})")
    {
        Code = code;
        RpcMessage = rpcMessage;
        Detail = detail;
    }

    public int Code { get; }
    public string RpcMessage { get; }
    public string? Detail { get; }
}

internal sealed class AcpTransportClosedException : IOException
{
    public AcpTransportClosedException(string message, string stderr, int? exitCode)
        : base(message)
    {
        Stderr = stderr;
        ExitCode = exitCode;
    }

    public string Stderr { get; }
    public int? ExitCode { get; }
}

// Stream transport abstraction for AcpClient so RegressionTests can plug in an in-memory dummy ACP agent (T1 補足 3).
internal interface IAcpTransport : IAsyncDisposable
{
    TextReader Output { get; }
    TextWriter Input { get; }
    int? ExitCode { get; }
    string GetCapturedStderr();
    Task CloseInputAndWaitForExitAsync(TimeSpan gracefulTimeout);
    void Kill();
}

// In-memory / stream-backed ACP transport used by headless regression tests.
internal sealed class StreamAcpTransport : IAcpTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Stream inputStream;
    private readonly Stream outputStream;
    private readonly Action? onClose;
    private readonly Func<string>? stderrProvider;
    private readonly Func<int?>? exitCodeProvider;
    private int disposed;

    public StreamAcpTransport(
        Stream inputStream,
        Stream outputStream,
        Action? onClose = null,
        Func<string>? stderrProvider = null,
        Func<int?>? exitCodeProvider = null)
    {
        this.inputStream = inputStream ?? throw new ArgumentNullException(nameof(inputStream));
        this.outputStream = outputStream ?? throw new ArgumentNullException(nameof(outputStream));
        this.onClose = onClose;
        this.stderrProvider = stderrProvider;
        this.exitCodeProvider = exitCodeProvider;

        Input = new StreamWriter(inputStream, Utf8NoBom, bufferSize: 4096, leaveOpen: false)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        Output = new StreamReader(outputStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: false);
    }

    public TextReader Output { get; }
    public TextWriter Input { get; }
    public int? ExitCode => exitCodeProvider?.Invoke();
    public string GetCapturedStderr() => stderrProvider?.Invoke() ?? string.Empty;

    public Task CloseInputAndWaitForExitAsync(TimeSpan gracefulTimeout)
    {
        TryCloseStreams();
        return Task.CompletedTask;
    }

    public void Kill()
    {
        TryCloseStreams();
    }

    public ValueTask DisposeAsync()
    {
        TryCloseStreams();
        return ValueTask.CompletedTask;
    }

    private void TryCloseStreams()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { Input.Dispose(); } catch { }
        try { Output.Dispose(); } catch { }
        try { inputStream.Dispose(); } catch { }
        try { outputStream.Dispose(); } catch { }
        try { onClose?.Invoke(); } catch { }
    }
}

// Real child process transport for `agy acp` (T1 補足 4).
// Launches `agy acp` with cwd = workspace, removes Gemini/Google API key variables so sign-in is used,
// captures stderr lines, and always terminates the entire process tree on kill/dispose.
internal sealed class ProcessAcpTransport : IAcpTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int MaxStderrLines = 50;

    private readonly Process process;
    private readonly object stderrGate = new();
    private readonly Queue<string> stderrLines = new();
    private readonly Task stderrReaderTask;
    private int disposed;

    private ProcessAcpTransport(Process process)
    {
        this.process = process;
        stderrReaderTask = Task.Run(ReadStderrLoopAsync);
    }

    public static ProcessAcpTransport Start(string executablePath, string workspacePath, Action<string>? log = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workspacePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("acp");
        foreach (string keyVar in CliModelProvider.AntigravityKeyVariables)
            startInfo.Environment.Remove(keyVar);

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                throw new CliExecutableNotFoundException(executablePath);
            }
        }
        catch (Win32Exception)
        {
            process.Dispose();
            throw new CliExecutableNotFoundException(executablePath);
        }

        process.StandardInput.NewLine = "\n";
        log?.Invoke($"Started ACP process pid={process.Id}.");
        return new ProcessAcpTransport(process);
    }

    public TextReader Output => process.StandardOutput;
    public TextWriter Input => process.StandardInput;
    public int? ExitCode
    {
        get
        {
            try { return process.HasExited ? process.ExitCode : null; }
            catch (InvalidOperationException) { return null; }
        }
    }

    public string GetCapturedStderr()
    {
        lock (stderrGate)
            return string.Join("\n", stderrLines);
    }

    public async Task CloseInputAndWaitForExitAsync(TimeSpan gracefulTimeout)
    {
        try { process.StandardInput.Close(); } catch { }
        try
        {
            if (!process.HasExited)
            {
                using var cts = new CancellationTokenSource(gracefulTimeout);
                try { await process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
        catch (InvalidOperationException) { }

        Kill();
        try { await stderrReaderTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch { }
    }

    public void Kill()
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already exited.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Kill();
        try { await stderrReaderTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
        catch { }
        try { process.Dispose(); } catch { }
    }

    private async Task ReadStderrLoopAsync()
    {
        try
        {
            while (true)
            {
                string? line = await process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (stderrGate)
                {
                    if (stderrLines.Count >= MaxStderrLines)
                        stderrLines.Dequeue();
                    stderrLines.Enqueue(line.TrimEnd());
                }
            }
        }
        catch
        {
            // Stream closed on exit.
        }
    }
}

// Minimal JSON-RPC 2.0 ACP client (T1 §2, 補足 3 & 4, matching P0 acp_probe.py).
internal sealed class AcpClient : IAsyncDisposable
{
    private readonly IAcpTransport transport;
    private readonly Action<string> log;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JObject>> pending = new();
    private readonly object promptStateGate = new();
    private readonly StringBuilder allAgentText = new();
    private readonly StringBuilder latestAgentText = new();
    private readonly Task readerTask;
    private bool sawGateDenial;
    private int nextRequestId;
    private int disposed;

    public AcpClient(IAcpTransport transport, Action<string>? log = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.log = log ?? (_ => { });
        readerTask = Task.Run(ReadLoopAsync);
    }

    public event Action<AcpSessionUpdate>? SessionUpdateReceived;
    public event Action<JObject>? PermissionRequestRejected;

    public async Task<JObject> InitializeAsync(CancellationToken cancellationToken = default)
    {
        var @params = new JObject
        {
            ["protocolVersion"] = 1,
            ["clientCapabilities"] = new JObject(),
            ["clientInfo"] = new JObject
            {
                ["name"] = "serene",
                ["version"] = "1.0.0"
            }
        };
        return await RequestAsync("initialize", @params, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> NewSessionAsync(string workspacePath, CancellationToken cancellationToken = default)
    {
        var @params = new JObject
        {
            ["cwd"] = workspacePath,
            ["mcpServers"] = new JArray()
        };
        JObject result = await RequestAsync("session/new", @params, cancellationToken).ConfigureAwait(false);
        string? sessionId = (string?)result["sessionId"];
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new InvalidDataException("ACP session/new did not return a sessionId.");
        return sessionId.Trim();
    }

    public async Task<AcpPromptResult> PromptAsync(string sessionId, string promptText, CancellationToken cancellationToken = default)
    {
        lock (promptStateGate)
        {
            allAgentText.Clear();
            latestAgentText.Clear();
            sawGateDenial = false;
        }

        var @params = new JObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JArray
            {
                new JObject
                {
                    ["type"] = "text",
                    ["text"] = promptText
                }
            }
        };

        JObject result = await RequestAsync("session/prompt", @params, cancellationToken).ConfigureAwait(false);
        string stopReason = ((string?)result["stopReason"] ?? string.Empty).Trim();

        string finalText;
        bool denied;
        lock (promptStateGate)
        {
            string latest = latestAgentText.ToString().Trim();
            finalText = latest.Length > 0 ? latest : allAgentText.ToString().Trim();
            denied = sawGateDenial;
        }
        return new AcpPromptResult(stopReason, finalText, denied);
    }

    public async Task CancelSessionAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || Volatile.Read(ref disposed) != 0)
            return;

        var notification = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "session/cancel",
            ["params"] = new JObject
            {
                ["sessionId"] = sessionId
            }
        };
        try
        {
            await SendJsonAsync(notification, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Transport already closed.
        }
    }

    private async Task<JObject> RequestAsync(string method, JObject @params, CancellationToken cancellationToken)
    {
        int id = Interlocked.Increment(ref nextRequestId);
        var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;

        try
        {
            var request = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = @params
            };
            await SendJsonAsync(request, cancellationToken).ConfigureAwait(false);

            using CancellationTokenRegistration reg = cancellationToken.Register(() =>
                tcs.TrySetCanceled(cancellationToken));

            JObject response = await tcs.Task.ConfigureAwait(false);
            if (response["error"] is JObject errObj)
            {
                int code = -32000;
                if (errObj["code"]?.Type == JTokenType.Integer)
                {
                    try { code = errObj["code"]!.Value<int>(); }
                    catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException) { code = -32000; }
                }
                string message = (string?)errObj["message"] ?? "ACP RPC error";
                string? detail = errObj["data"]?.ToString(Formatting.None);
                throw new AcpRpcException(code, message, detail);
            }

            return response["result"] as JObject ?? new JObject();
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    private const int MaxAgentTextChars = 512 * 1024;
    private const int MaxLineChars = 2 * 1024 * 1024;

    private async Task SendJsonAsync(JObject message, CancellationToken cancellationToken)
    {
        string line = message.ToString(Formatting.None);
        try
        {
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(AcpClient));
        }
        try
        {
            if (Volatile.Read(ref disposed) != 0)
                throw new ObjectDisposedException(nameof(AcpClient));
            await transport.Input.WriteLineAsync(line).ConfigureAwait(false);
            await transport.Input.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            try { writeGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                string? line = await transport.Output.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line) || line.Length > MaxLineChars) continue;

                JObject msg;
                try
                {
                    msg = JObject.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }

                bool hasMethod = msg["method"]?.Type == JTokenType.String;
                bool hasId = msg["id"] is not null && msg["id"]!.Type != JTokenType.Null;

                if (hasMethod && hasId)
                {
                    _ = HandleAgentRequestAsync(msg);
                }
                else if (hasMethod)
                {
                    HandleNotification(msg);
                }
                else if (hasId && msg["id"]!.Type == JTokenType.Integer)
                {
                    int id;
                    try { id = msg["id"]!.Value<int>(); }
                    catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException) { continue; }
                    if (pending.TryRemove(id, out TaskCompletionSource<JObject>? waiter))
                        waiter.TrySetResult(msg);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Transport closed.
        }
        finally
        {
            string stderr = transport.GetCapturedStderr();
            int? exitCode = transport.ExitCode;
            var closed = new AcpTransportClosedException("ACP stream closed before a response arrived.", stderr, exitCode);
            foreach (int id in pending.Keys.ToArray())
            {
                if (pending.TryRemove(id, out TaskCompletionSource<JObject>? waiter))
                    waiter.TrySetException(closed);
            }
        }
    }

    private async Task HandleAgentRequestAsync(JObject msg)
    {
        string method = (string?)msg["method"] ?? string.Empty;
        JToken idToken = msg["id"]!.DeepClone();
        JObject paramsObj = msg["params"] as JObject ?? new JObject();

        try
        {
            if (string.Equals(method, "session/request_permission", StringComparison.Ordinal))
            {
                // P1 never expects permission requests (the gate denies disallowed tools directly).
                // Always reject and log if an unexpected request arrives (T1 §2).
                log("ACP unexpected session/request_permission received; rejecting.");
                PermissionRequestRejected?.Invoke((JObject)paramsObj.DeepClone());

                string? rejectOptionId = FindRejectOptionId(paramsObj["options"] as JArray);
                JObject outcome = rejectOptionId is not null
                    ? new JObject { ["outcome"] = "selected", ["optionId"] = rejectOptionId }
                    : new JObject { ["outcome"] = "cancelled" };

                await SendJsonAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idToken,
                    ["result"] = new JObject { ["outcome"] = outcome }
                }, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            log($"ACP unhandled agent request '{method}'; returning method-not-found.");
            await SendJsonAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idToken,
                ["error"] = new JObject
                {
                    ["code"] = -32601,
                    ["message"] = "not supported"
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Closed while replying.
        }
    }

    private void HandleNotification(JObject msg)
    {
        string method = (string?)msg["method"] ?? string.Empty;
        if (!string.Equals(method, "session/update", StringComparison.Ordinal))
            return;

        JObject? update = msg["params"]?["update"] as JObject;
        if (update is null) return;

        string sessionUpdate = ((string?)update["sessionUpdate"] ?? string.Empty).Trim();
        if (string.Equals(sessionUpdate, "agent_message_chunk", StringComparison.Ordinal))
        {
            JObject? content = update["content"] as JObject;
            if (string.Equals((string?)content?["type"], "text", StringComparison.Ordinal))
            {
                string chunk = (string?)content?["text"] ?? string.Empty;
                if (chunk.Length > 0)
                {
                    lock (promptStateGate)
                    {
                        if (allAgentText.Length < MaxAgentTextChars)
                        {
                            int take = Math.Min(chunk.Length, MaxAgentTextChars - allAgentText.Length);
                            allAgentText.Append(chunk, 0, take);
                        }
                        if (latestAgentText.Length < MaxAgentTextChars)
                        {
                            int take = Math.Min(chunk.Length, MaxAgentTextChars - latestAgentText.Length);
                            latestAgentText.Append(chunk, 0, take);
                        }
                    }
                }
            }
            return;
        }

        if (sessionUpdate is "tool_call" or "tool_call_update")
        {
            if (sessionUpdate == "tool_call")
            {
                lock (promptStateGate)
                    latestAgentText.Clear();
            }

            string? toolCallId = (string?)update["toolCallId"];
            string? title = (string?)update["title"];
            string? kind = (string?)update["kind"];
            string? status = (string?)update["status"];
            string? detailText = ExtractUpdateDetail(update);
            string? pathHint = ExtractPathHint(update);

            if (LooksLikeGateDenial(status, title, detailText))
            {
                lock (promptStateGate)
                    sawGateDenial = true;
            }

            SessionUpdateReceived?.Invoke(new AcpSessionUpdate(
                sessionUpdate,
                toolCallId,
                title,
                kind,
                status,
                detailText,
                pathHint));
        }
    }

    internal static bool LooksLikeGateDenial(string? status, string? title, string? detailText)
    {
        string combined = ((title ?? string.Empty) + "\n" + (detailText ?? string.Empty)).ToLowerInvariant();
        if (combined.Contains("denied by pre-tool hook") ||
            combined.Contains("outside the workspace") ||
            combined.Contains("protected folder") ||
            combined.Contains("serene:"))
        {
            return true;
        }
        return false;
    }

    private static string? FindRejectOptionId(JArray? options)
    {
        if (options is null) return null;
        foreach (string preferredKind in new[] { "reject_once", "reject_always" })
        {
            foreach (JToken token in options)
            {
                if (token is JObject opt &&
                    string.Equals((string?)opt["kind"], preferredKind, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace((string?)opt["optionId"]))
                {
                    return (string?)opt["optionId"];
                }
            }
        }
        return null;
    }

    private static string? ExtractUpdateDetail(JObject update)
    {
        if (update["rawOutput"] is JToken rawOut && rawOut.Type != JTokenType.Null)
            return rawOut.Type == JTokenType.String ? (string?)rawOut : rawOut.ToString(Formatting.None);
        if (update["content"] is JArray contentArr)
        {
            var sb = new StringBuilder();
            foreach (JToken item in contentArr)
            {
                string? text = (string?)item?["content"]?["text"] ?? (string?)item?["text"];
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(text);
                }
            }
            if (sb.Length > 0) return sb.ToString();
        }
        if (update["error"] is JToken err && err.Type != JTokenType.Null)
            return err.Type == JTokenType.String ? (string?)err : err.ToString(Formatting.None);
        return null;
    }

    private static string? ExtractPathHint(JObject update)
    {
        if (update["locations"] is JArray locs)
        {
            foreach (JToken loc in locs)
            {
                string? p = (string?)loc?["path"];
                if (!string.IsNullOrWhiteSpace(p)) return p;
            }
        }
        if (update["rawInput"] is JObject input)
        {
            foreach (string key in new[] { "Path", "path", "AbsolutePath", "FilePath" })
            {
                if (input[key] is JValue val && val.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)val))
                    return (string?)val;
            }
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await transport.DisposeAsync().ConfigureAwait(false);
        try { await readerTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch { }
        writeGate.Dispose();
    }
}
