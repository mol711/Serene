#nullable enable
using System.IO;
using System.Net.Http;
using System.Windows;
using Serene.Desktop.Voice;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Voice input and read-aloud (tickets V1–V3, design V0 3.1 and 7):
// - the mic button records (push-to-talk), CrispASR turns it into text, and the text goes through the same
//   ChatTurnController.SubmitAsync as typed text;
// - each reply for the persona on screen is read aloud by the VOICEVOX ENGINE the user started, and the mouth moves
//   with it (speech.mouth to Unity);
// - starting to record stops the read-aloud.
public partial class MainWindow
{
    private VoiceSettings voiceSettings = new();
    private AsrServer? asrServer;
    private MicRecorder? micRecorder;
    private VoicevoxClient? voicevox;
    private SpeechQueue? speechQueue;
    private bool voiceBusy;

    private bool replyReadAloudHooked;

    private void StartVoice()
    {
        VoiceInputButton.Content = chatStrings.VoiceMicButton;
        VoiceInputButton.ToolTip = chatStrings.VoiceMicTooltip;
        // Hooked once; ReadAloud checks the current settings, so the settings page can turn it on and off.
        if (dialogueController is not null && !replyReadAloudHooked)
        {
            dialogueController.ReplyReceived += reply => Dispatcher.InvokeAsync(() => ReadAloud(reply.Text));
            replyReadAloudHooked = true;
        }
        ApplyVoiceSettings(VoiceSettings.Load(options.SettingsDirectory, message => sessionLog.Append("Voice " + message)));
    }

    // Brings the mic button, the ASR process and the read-aloud in line with the settings. Called at start and
    // when the settings page saves. A running ASR process is kept when input stays on with the same files.
    private void ApplyVoiceSettings(VoiceSettings next)
    {
        VoiceSettings previous = voiceSettings;
        voiceSettings = next;
        sessionLog.Append($"Voice input={next.InputEnabled} output={next.OutputEnabled} style={next.VoicevoxStyleId?.ToString() ?? "-"}");

        bool asrUnchanged = asrServer is not null && previous.InputEnabled && next.InputEnabled &&
            previous.AsrExecutable == next.AsrExecutable && previous.AsrModel == next.AsrModel && previous.AsrThreads == next.AsrThreads;
        if (!asrUnchanged)
        {
            micRecorder?.Dispose();
            micRecorder = null;
            if (asrServer is not null)
            {
                AsrServer old = asrServer;
                asrServer = null;
                _ = Task.Run(async () => await old.DisposeAsync());
            }
            if (next.InputEnabled)
            {
                asrServer = new AsrServer(next, message => sessionLog.Append("Voice " + message));
                micRecorder = new MicRecorder();
                micRecorder.MaxLengthReached += () => Dispatcher.InvokeAsync(() => _ = FinishRecordingAsync());
                // Load the model now so the first utterance does not wait for it.
                if (AsrServer.CheckFiles(next) == AsrStartStatus.Ready)
                    _ = asrServer.EnsureStartedAsync(lifetime.Token).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            }
            VoiceInputButton.Content = chatStrings.VoiceMicButton;
            VoiceInputButton.IsEnabled = true;
        }
        VoiceInputButton.Visibility = next.InputEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!next.InputEnabled) HideVoiceStatus();

        speechQueue?.Dispose();
        speechQueue = null;
        voicevox?.Dispose();
        voicevox = null;
        if (next.OutputEnabled && next.VoicevoxStyleId is int styleId)
        {
            voicevox = new VoicevoxClient(next.VoicevoxUrl, styleId);
            speechQueue = new SpeechQueue(voicevox, new NAudioOutput(), SendMouth, message => sessionLog.Append("Voice " + message));
            speechQueue.Failed += ex => Dispatcher.InvokeAsync(() => ShowVoiceStatus(
                ex is HttpRequestException { StatusCode: null } ? chatStrings.VoiceTtsUnavailable : chatStrings.VoiceTtsFailed));
        }
    }

    VoiceViewState ISettingsHost.GetVoiceState() =>
        new(voiceSettings.InputEnabled, voiceSettings.OutputEnabled, voiceSettings.VoicevoxStyleId,
            AsrServer.CheckFiles(voiceSettings) == AsrStartStatus.Ready,
            new VoiceLocations(voiceSettings.AsrExecutable, voiceSettings.AsrModel, voiceSettings.AsrThreads, voiceSettings.VoicevoxUrl));

    VoiceSaveResult ISettingsHost.SaveVoiceLocations(VoiceLocations locations)
    {
        VoiceLocationsCheck check = VoiceSettings.CheckLocations(locations, VoiceSettings.Defaults(options.SettingsDirectory),
            out string? asrExecutable, out string? asrModel, out int? asrThreads, out string? voicevoxUrl);
        if (check != VoiceLocationsCheck.Ok)
        {
            return new VoiceSaveResult(false, check switch
            {
                VoiceLocationsCheck.BadUrl => settingsStrings.VoiceUrlInvalid,
                VoiceLocationsCheck.BadThreads => settingsStrings.VoiceThreadsInvalid,
                _ => settingsStrings.VoicePathInvalid,
            });
        }
        try
        {
            settings.SaveVoiceLocations(asrExecutable, asrModel, asrThreads, voicevoxUrl);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Could not save voice locations ({ex.GetType().Name}).");
            return new VoiceSaveResult(false, settingsStrings.VoiceSaveFailed);
        }
        ApplyVoiceSettings(VoiceSettings.Load(options.SettingsDirectory, message => sessionLog.Append("Voice " + message)));
        return new VoiceSaveResult(true, settingsStrings.VoiceSaved);
    }

    VoiceSaveResult ISettingsHost.SaveVoiceSettings(bool inputEnabled, bool outputEnabled, int? voicevoxStyleId)
    {
        try
        {
            settings.SaveVoiceSettings(inputEnabled, outputEnabled, voicevoxStyleId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Could not save voice settings ({ex.GetType().Name}).");
            return new VoiceSaveResult(false, settingsStrings.VoiceSaveFailed);
        }
        // Re-read the file so hand-edited keys (paths, threads, URL) are applied the same way as at start.
        ApplyVoiceSettings(VoiceSettings.Load(options.SettingsDirectory, message => sessionLog.Append("Voice " + message)));
        return new VoiceSaveResult(true, settingsStrings.VoiceSaved);
    }

    async Task<VoicevoxVoicesResult> ISettingsHost.GetVoicevoxVoicesAsync(CancellationToken cancellationToken)
    {
        using var client = new VoicevoxClient(voiceSettings.VoicevoxUrl, 0);
        try
        {
            return new VoicevoxVoicesResult(true, await client.GetVoicesAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            sessionLog.Append("Voice VOICEVOX speakers unavailable: " + ex.GetType().Name);
            return new VoicevoxVoicesResult(false, Array.Empty<VoicevoxVoice>());
        }
    }

    async Task<bool> ISettingsHost.TestVoiceAsync(int voicevoxStyleId, CancellationToken cancellationToken)
    {
        speechQueue?.Stop();
        using var client = new VoicevoxClient(voiceSettings.VoicevoxUrl, voicevoxStyleId);
        using var queue = new SpeechQueue(client, new NAudioOutput(), SendMouth, message => sessionLog.Append("Voice " + message));
        Exception? failure = null;
        queue.Failed += ex => failure = ex;
        using CancellationTokenRegistration stop = cancellationToken.Register(queue.Stop);
        try
        {
            await queue.SpeakAsync(settingsStrings.VoiceTestSentence);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = ex;
        }
        if (failure is not null) sessionLog.Append("Voice test read-aloud failed: " + failure.GetType().Name);
        return failure is null;
    }

    private void ReadAloud(string? text)
    {
        if (!voiceSettings.OutputEnabled) return;
        if (speechQueue is null)
        {
            ShowVoiceStatus(chatStrings.VoiceTtsNoStyle);
            return;
        }
        if (micRecorder?.IsRecording == true) return;
        HideVoiceStatus();
        _ = speechQueue.SpeakAsync(text);
    }

    // Fire and forget: a renderer that is closed or does not know speech.mouth only misses the mouth movement.
    private void SendMouth(float[] levels)
    {
        if (!runtimeLink.IsConnected) return;
        var args = new CharacterCommandArgs
        {
            MouthFrameMs = levels.Length > 0 ? MouthEnvelope.FrameMs : null,
            MouthLevels = new List<float>(levels)
        };
        _ = runtimeLink.SendCommandAsync(CommandVerbs.SpeechMouth, args, cancellationToken: lifetime.Token)
            .ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
    }

    // Fire and forget (message-contract 5.12): pause ambient behavior when the user starts push-to-talk.
    private void SendAmbientPause()
    {
        if (!runtimeLink.IsConnected) return;
        var args = new CharacterCommandArgs { Seconds = AmbientPauseRules.DefaultPauseSeconds };
        _ = runtimeLink.SendCommandAsync(CommandVerbs.AmbientPause, args, cancellationToken: lifetime.Token)
            .ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
    }

    private async void VoiceInput_Click(object sender, RoutedEventArgs e)
    {
        if (micRecorder is null || asrServer is null) return;
        if (micRecorder.IsRecording)
        {
            await FinishRecordingAsync();
            return;
        }
        if (voiceBusy) return;

        AsrStartStatus files = AsrServer.CheckFiles(voiceSettings);
        if (files != AsrStartStatus.Ready)
        {
            ShowVoiceStatus(chatStrings.VoiceAsrMissing);
            return;
        }
        if (!MicRecorder.HasDevice)
        {
            ShowVoiceStatus(chatStrings.VoiceNoMicrophone);
            return;
        }

        speechQueue?.Stop();
        try
        {
            micRecorder.Start();
        }
        catch (Exception ex)
        {
            sessionLog.Append("Voice recording failed to start: " + ex.Message);
            ShowVoiceStatus(chatStrings.VoiceNoMicrophone);
            return;
        }
        SendAmbientPause();
        VoiceInputButton.Content = chatStrings.VoiceStopButton;
        ShowVoiceStatus(chatStrings.VoiceListening);
        if (!asrServer.IsRunning)
            _ = asrServer.EnsureStartedAsync(lifetime.Token).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
    }

    private async Task FinishRecordingAsync()
    {
        if (micRecorder is null || asrServer is null || !micRecorder.IsRecording || voiceBusy) return;
        voiceBusy = true;
        VoiceInputButton.Content = chatStrings.VoiceMicButton;
        VoiceInputButton.IsEnabled = false;
        try
        {
            VoiceWav audio = await micRecorder.StopAsync();
            if (audio.Duration < TimeSpan.FromMilliseconds(300))
            {
                ShowVoiceStatus(chatStrings.VoiceNoSpeech);
                return;
            }
            ShowVoiceStatus(asrServer.IsRunning ? chatStrings.VoiceTranscribing : chatStrings.VoiceStarting);
            string text;
            try
            {
                text = await asrServer.TranscribeAsync(audio, lifetime.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                sessionLog.Append("Voice transcription failed: " + ex.Message);
                ShowVoiceStatus(chatStrings.VoiceAsrFailed);
                return;
            }
            sessionLog.Append($"Voice transcribed {audio.Duration.TotalSeconds:0.0} s -> {text.Length} chars");
            if (!VoiceInputText.IsSendable(text))
            {
                ShowVoiceStatus(chatStrings.VoiceNoSpeech);
                return;
            }
            HideVoiceStatus();
            if (dialogueController is null) return;
            ChatSubmitOutcome outcome = await dialogueController.SubmitAsync(text, () => { }, _ => false, lifetime.Token);
            if (outcome == ChatSubmitOutcome.QueueFull) ShowVoiceStatus(chatStrings.QueueFullNotice);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            voiceBusy = false;
            VoiceInputButton.IsEnabled = true;
        }
    }

    private void ShowVoiceStatus(string message)
    {
        VoiceStatusText.Text = message;
        VoiceStatusText.Visibility = Visibility.Visible;
    }

    private void HideVoiceStatus()
    {
        VoiceStatusText.Text = string.Empty;
        VoiceStatusText.Visibility = Visibility.Collapsed;
    }

    private void StopVoice()
    {
        speechQueue?.Dispose();
        speechQueue = null;
        voicevox?.Dispose();
        voicevox = null;
        micRecorder?.Dispose();
        micRecorder = null;
        if (asrServer is not null)
        {
            // Kill the CrispASR process tree before the window goes; it must not outlive Serene.
            asrServer.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
            asrServer = null;
        }
    }
}
