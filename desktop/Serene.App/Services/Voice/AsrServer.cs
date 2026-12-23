#nullable enable
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop.Voice;

internal enum AsrStartStatus
{
    Ready,
    ExecutableMissing,
    ModelMissing,
    Failed
}

// Speech recognition (V1): CrispASR's HTTP server with Cohere Transcribe 2 Nano, bound to 127.0.0.1 only.
// Serene starts it when voice input is on and kills it (with its process tree) on shutdown.
internal sealed class AsrServer : IAsyncDisposable
{
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    public const int MaxResponseBytes = 4 * 1024 * 1024;

    private readonly VoiceSettings settings;
    private readonly Action<string>? log;
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true) { Timeout = RequestTimeout };
    private readonly SemaphoreSlim startLock = new(1, 1);
    private Process? process;
    private Uri? baseUri;
    private int disposed;

    public AsrServer(VoiceSettings settings, Action<string>? log = null)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.log = log;
    }

    // True only after /health answered and the warmup ran, so a request never reaches a server that is still loading.
    public bool IsRunning
    {
        get
        {
            if (!ready || baseUri is null || Volatile.Read(ref disposed) != 0) return false;
            Process? current = process;
            if (current is null) return false;
            try { return !current.HasExited; }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return false; }
        }
    }
    private volatile bool ready;

    public static AsrStartStatus CheckFiles(VoiceSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.AsrExecutable) || !File.Exists(settings.AsrExecutable))
            return AsrStartStatus.ExecutableMissing;
        if (string.IsNullOrWhiteSpace(settings.AsrModel) || !File.Exists(settings.AsrModel))
            return AsrStartStatus.ModelMissing;
        return AsrStartStatus.Ready;
    }

    public static string BuildArguments(VoiceSettings settings, int port) =>
        $"--server --host 127.0.0.1 --port {port} -m \"{settings.AsrModel}\" -l ja -t {settings.AsrThreads} -ng";

    public static string[] BuildArgumentList(VoiceSettings settings, int port) => new[]
    {
        "--server",
        "--host", "127.0.0.1",
        "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-m", settings.AsrModel,
        "-l", "ja",
        "-t", settings.AsrThreads.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-ng"
    };

    public async Task<AsrStartStatus> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0) return AsrStartStatus.Failed;
        AsrStartStatus files = CheckFiles(settings);
        if (files != AsrStartStatus.Ready) return files;

        await startLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref disposed) != 0) return AsrStartStatus.Failed;
            if (IsRunning) return AsrStartStatus.Ready;
            ready = false;
            StopProcess();

            int port = FindFreePort();
            var info = new ProcessStartInfo
            {
                FileName = settings.AsrExecutable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(settings.AsrExecutable) ?? string.Empty
            };
            foreach (string arg in BuildArgumentList(settings, port))
                info.ArgumentList.Add(arg);
            var started = Process.Start(info);
            if (started is null) return AsrStartStatus.Failed;
            process = started;
            started.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log?.Invoke("asr: " + e.Data); };
            started.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log?.Invoke("asr: " + e.Data); };
            started.BeginOutputReadLine();
            started.BeginErrorReadLine();
            baseUri = new Uri($"http://127.0.0.1:{port}/");

            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < StartTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Volatile.Read(ref disposed) != 0)
                {
                    StopProcess();
                    return AsrStartStatus.Failed;
                }
                if (started.HasExited)
                {
                    log?.Invoke($"asr server exited during start (code {started.ExitCode}).");
                    StopProcess();
                    return AsrStartStatus.Failed;
                }
                try
                {
                    using HttpResponseMessage health = await http.GetAsync(new Uri(baseUri, "health"), cancellationToken).ConfigureAwait(false);
                    if (health.IsSuccessStatusCode) break;
                }
                catch (HttpRequestException) { }
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            if (deadline.Elapsed >= StartTimeout)
            {
                log?.Invoke("asr server did not answer /health in time.");
                StopProcess();
                return AsrStartStatus.Failed;
            }

            // The first request builds the compute graph (about 12 s on the demo PC); pay it now, not on the first utterance.
            var warmup = Stopwatch.StartNew();
            try { await PostAsync(new VoiceWav(16000, 1, new short[8000]), cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException) { log?.Invoke("asr warmup failed: " + ex.Message); }
            if (Volatile.Read(ref disposed) != 0 || started.HasExited)
            {
                StopProcess();
                return AsrStartStatus.Failed;
            }
            log?.Invoke($"asr server ready on {baseUri} (warmup {warmup.ElapsedMilliseconds} ms).");
            ready = true;
            return AsrStartStatus.Ready;
        }
        catch
        {
            StopProcess();
            throw;
        }
        finally
        {
            startLock.Release();
        }
    }

    public async Task<string> TranscribeAsync(VoiceWav audio, CancellationToken cancellationToken)
    {
        if (!IsRunning)
        {
            AsrStartStatus status = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            if (status != AsrStartStatus.Ready) throw new InvalidOperationException("ASR is not available: " + status);
        }
        return (await PostAsync(audio, cancellationToken).ConfigureAwait(false)).Trim();
    }

    private async Task<string> PostAsync(VoiceWav audio, CancellationToken cancellationToken)
    {
        Uri root = baseUri ?? throw new InvalidOperationException("ASR server is not running.");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(audio.ToBytes());
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "speech.wav");
        form.Add(new StringContent("ja"), "language");
        form.Add(new StringContent("json"), "response_format");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(root, "v1/audio/transcriptions")) { Content = form };
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        string body = await GeminiModelProvider.ReadBoundedStringAsync(response.Content, MaxResponseBytes, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"ASR returned {(int)response.StatusCode}.", null, response.StatusCode);
        return ParseTranscription(body);
    }

    public static string ParseTranscription(string body)
    {
        try
        {
            return (string?)JObject.Parse(body)["text"] ?? string.Empty;
        }
        catch (Newtonsoft.Json.JsonException ex)
        {
            throw new InvalidDataException("ASR answer is not JSON.", ex);
        }
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private void StopProcess()
    {
        ready = false;
        Process? current = process;
        process = null;
        baseUri = null;
        if (current is null) return;
        try { if (!current.HasExited) current.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        current.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        StopProcess();
        http.Dispose();
        bool locked = false;
        try { locked = await startLock.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch { }
        finally
        {
            if (locked) startLock.Release();
            startLock.Dispose();
        }
    }
}
