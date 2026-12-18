#nullable enable
namespace Serene.Desktop.Voice;

internal interface IAudioOutput
{
    // Completes when playback ends; cancelling stops playback.
    Task PlayAsync(VoiceWav audio, CancellationToken cancellationToken);
}

// Reads a reply aloud (V2) and drives the mouth (V3):
// - splits the reply into sentences; while one sentence plays, the next one is synthesized;
// - right before each sentence plays, sends its mouth envelope (speech.mouth); when speech ends or stops, sends an empty one;
// - a new reply, or Stop() (the user starts recording), cancels what is playing.
internal sealed class SpeechQueue : IDisposable
{
    private readonly ISpeechSynthesizer synthesizer;
    private readonly IAudioOutput output;
    private readonly Action<float[]> sendMouth;
    private readonly Action<string>? log;
    private readonly object gate = new();
    private CancellationTokenSource? current;
    private Task running = Task.CompletedTask;

    public SpeechQueue(ISpeechSynthesizer synthesizer, IAudioOutput output, Action<float[]> sendMouth, Action<string>? log = null)
    {
        this.synthesizer = synthesizer ?? throw new ArgumentNullException(nameof(synthesizer));
        this.output = output ?? throw new ArgumentNullException(nameof(output));
        this.sendMouth = sendMouth ?? throw new ArgumentNullException(nameof(sendMouth));
        this.log = log;
    }

    public bool IsSpeaking { get; private set; }
    public event Action<bool>? SpeakingChanged;
    public event Action<Exception>? Failed;

    // Returns the task of this utterance (for tests); callers in the UI ignore it.
    public Task SpeakAsync(string? text)
    {
        IReadOnlyList<string> sentences = SpeechText.SplitSentences(text);
        lock (gate)
        {
            // Cancel only: the previous run may still be using its token while it winds down.
            current?.Cancel();
            if (sentences.Count == 0)
            {
                current = null;
                return Task.CompletedTask;
            }
            var cts = new CancellationTokenSource();
            current = cts;
            Task previous = running;
            running = RunAsync(sentences, previous, cts);
            return running;
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            try { current?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task RunAsync(IReadOnlyList<string> sentences, Task previous, CancellationTokenSource cts)
    {
        CancellationToken cancellationToken = cts.Token;
        try { await previous.ConfigureAwait(false); } catch { /* the previous utterance reports its own failure */ }
        if (cancellationToken.IsCancellationRequested)
        {
            DisposeRunCts(cts);
            return;
        }

        SetSpeaking(true);
        bool mouthOpened = false;
        Task<VoiceWav>? next = null;
        try
        {
            next = synthesizer.SynthesizeAsync(sentences[0], cancellationToken);
            for (int i = 0; i < sentences.Count; i++)
            {
                VoiceWav audio = await next!.ConfigureAwait(false);
                next = i + 1 < sentences.Count ? synthesizer.SynthesizeAsync(sentences[i + 1], cancellationToken) : null;
                cancellationToken.ThrowIfCancellationRequested();
                sendMouth(MouthEnvelope.FromWav(audio));
                mouthOpened = true;
                await output.PlayAsync(audio, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log?.Invoke("read-aloud failed: " + ex.Message);
            Failed?.Invoke(ex);
        }
        finally
        {
            if (next is not null) _ = next.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            if (mouthOpened) sendMouth(Array.Empty<float>());
            SetSpeaking(false);
            DisposeRunCts(cts);
        }
    }

    private void DisposeRunCts(CancellationTokenSource cts)
    {
        lock (gate)
        {
            if (ReferenceEquals(current, cts))
                current = null;
        }
        cts.Dispose();
    }

    private void SetSpeaking(bool value)
    {
        if (IsSpeaking == value) return;
        IsSpeaking = value;
        SpeakingChanged?.Invoke(value);
    }

    public void Dispose()
    {
        lock (gate)
        {
            try { current?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }
}
