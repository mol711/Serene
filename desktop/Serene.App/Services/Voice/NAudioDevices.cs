#nullable enable
using System.IO;
using NAudio.Wave;

namespace Serene.Desktop.Voice;

// Speaker output through the default Windows device (NAudio, MIT).
internal sealed class NAudioOutput : IAudioOutput
{
    public async Task PlayAsync(VoiceWav audio, CancellationToken cancellationToken)
    {
        var format = new WaveFormat(audio.SampleRate, 16, audio.Channels);
        byte[] pcm = new byte[audio.Samples.Length * 2];
        Buffer.BlockCopy(audio.Samples, 0, pcm, 0, pcm.Length);
        using var stream = new RawSourceWaveStream(new MemoryStream(pcm), format);
        using var device = new WaveOutEvent();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        device.PlaybackStopped += (_, e) =>
        {
            if (e.Exception is not null) done.TrySetException(e.Exception);
            else done.TrySetResult();
        };
        device.Init(stream);
        device.Play();
        using (cancellationToken.Register(() => device.Stop()))
        {
            await done.Task.ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}

// Push-to-talk recording from the default microphone: 16 kHz, mono, 16-bit (what the ASR wants).
internal sealed class MicRecorder : IDisposable
{
    public const int SampleRate = 16000;
    public static readonly TimeSpan MaxLength = TimeSpan.FromSeconds(30);

    private readonly object gate = new();
    private WaveInEvent? device;
    private MemoryStream? buffer;
    private TaskCompletionSource<VoiceWav>? stopped;

    public bool IsRecording { get; private set; }
    // Raised (on a background thread) when 30 s are reached and recording stopped by itself.
    public event Action? MaxLengthReached;

    public static bool HasDevice => WaveInEvent.DeviceCount > 0;

    public void Start()
    {
        lock (gate)
        {
            if (IsRecording) return;
            device?.Dispose();
            buffer = new MemoryStream();
            stopped = new TaskCompletionSource<VoiceWav>(TaskCreationOptions.RunContinuationsAsynchronously);
            device = new WaveInEvent { WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 50 };
            device.DataAvailable += (_, e) =>
            {
                bool reachedMax = false;
                WaveInEvent? active = null;
                lock (gate)
                {
                    if (buffer is null) return;
                    buffer.Write(e.Buffer, 0, e.BytesRecorded);
                    reachedMax = buffer.Length >= (long)(MaxLength.TotalSeconds * SampleRate * 2);
                    if (reachedMax) active = device;
                }
                if (reachedMax)
                {
                    try { active?.StopRecording(); }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
                    MaxLengthReached?.Invoke();
                }
            };
            device.RecordingStopped += (_, e) =>
            {
                TaskCompletionSource<VoiceWav>? completion;
                byte[] bytes;
                lock (gate)
                {
                    completion = stopped;
                    bytes = buffer?.ToArray() ?? Array.Empty<byte>();
                    buffer?.Dispose();
                    buffer = null;
                    IsRecording = false;
                }
                if (e.Exception is not null) { completion?.TrySetException(e.Exception); return; }
                var samples = new short[bytes.Length / 2];
                Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
                completion?.TrySetResult(new VoiceWav(SampleRate, 1, samples));
            };
            device.StartRecording();
            IsRecording = true;
        }
    }

    // Stops recording (if still running) and returns what was recorded.
    public Task<VoiceWav> StopAsync()
    {
        Task<VoiceWav> result;
        WaveInEvent? active;
        lock (gate)
        {
            if (stopped is null) return Task.FromResult(new VoiceWav(SampleRate, 1, Array.Empty<short>()));
            result = stopped.Task;
            active = device;
        }
        try { active?.StopRecording(); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        return result;
    }

    public void Dispose()
    {
        WaveInEvent? toDispose;
        TaskCompletionSource<VoiceWav>? pending;
        MemoryStream? oldBuffer;
        lock (gate)
        {
            toDispose = device;
            device = null;
            pending = stopped;
            stopped = null;
            oldBuffer = buffer;
            buffer = null;
            IsRecording = false;
        }
        if (toDispose is not null)
        {
            try { toDispose.StopRecording(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
            toDispose.Dispose();
        }
        oldBuffer?.Dispose();
        pending?.TrySetCanceled();
    }
}
