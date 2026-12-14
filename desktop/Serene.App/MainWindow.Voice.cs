#nullable enable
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

    private void StartVoice()
    {
        voiceSettings = VoiceSettings.Load(options.SettingsDirectory, message => sessionLog.Append("Voice " + message));
        sessionLog.Append($"Voice input={voiceSettings.InputEnabled} output={voiceSettings.OutputEnabled} style={voiceSettings.VoicevoxStyleId?.ToString() ?? "-"}");

        VoiceInputButton.Content = chatStrings.VoiceMicButton;
        VoiceInputButton.ToolTip = chatStrings.VoiceMicTooltip;
        VoiceInputButton.Visibility = voiceSettings.InputEnabled ? Visibility.Visible : Visibility.Collapsed;

        if (voiceSettings.InputEnabled)
        {
            asrServer = new AsrServer(voiceSettings, message => sessionLog.Append("Voice " + message));
            micRecorder = new MicRecorder();
            micRecorder.MaxLengthReached += () => Dispatcher.InvokeAsync(() => _ = FinishRecordingAsync());
            // Load the model now so the first utterance does not wait for it.
            if (AsrServer.CheckFiles(voiceSettings) == AsrStartStatus.Ready)
                _ = asrServer.EnsureStartedAsync(lifetime.Token).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        }

        if (voiceSettings.OutputEnabled && dialogueController is not null)
        {
            if (voiceSettings.VoicevoxStyleId is int styleId)
            {
                voicevox = new VoicevoxClient(voiceSettings.VoicevoxUrl, styleId);
                speechQueue = new SpeechQueue(voicevox, new NAudioOutput(), SendMouth, message => sessionLog.Append("Voice " + message));
                speechQueue.Failed += ex => Dispatcher.InvokeAsync(() => ShowVoiceStatus(
                    ex is HttpRequestException { StatusCode: null } ? chatStrings.VoiceTtsUnavailable : chatStrings.VoiceTtsFailed));
            }
            dialogueController.ReplyReceived += reply => Dispatcher.InvokeAsync(() => ReadAloud(reply.Text));
        }
    }

    private void ReadAloud(string? text)
    {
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
