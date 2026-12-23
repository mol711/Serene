using System.Net;
using System.Net.Http;
using System.Text;
using Serene.Desktop;
using Serene.Desktop.Voice;
using Serene.Shared.Contract;

// Voice input, read-aloud and lip sync (tickets V1–V3, design V0):
// - the mouth envelope follows RMS -> dB -> 0..1 with the smoothing in V0 3.2;
// - WAV in/out, the text that is spoken, and what the ASR answer must contain to be sent;
// - speech.mouth (contract 1.7) round-trips and refuses bad levels;
// - voice settings are off by default and accept only loopback endpoints;
// - the read-aloud queue synthesizes ahead, opens and closes the mouth, and stops when asked;
// - ChatTurnController raises ReplyReceived only for a shown reply.
static class VoiceTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("voice: mouth envelope (silence 0, 0.1 RMS -> 0.83, smoothing, 50 ms frames, 60 s cap)", Sync(MouthEnvelopeMath)),
        ("voice: WAV round trip, stereo to mono, non-16-bit refused", Sync(WavFiles)),
        ("voice: spoken text drops URLs, code and emoji and splits into sentences; empty ASR text is not sent", Sync(SpokenText)),
        ("voice: speech.mouth contract 1.7 round trip and range checks", Sync(SpeechMouthContract)),
        ("voice: settings off by default, loopback-only VOICEVOX URL, style id", Sync(Settings)),
        ("voice: ASR server files, arguments bound to 127.0.0.1, answer parsing", Sync(AsrServerBasics)),
        ("voice: settings page saves its three switches and keeps hand-edited keys", Sync(SettingsPageSave)),
        ("voice: VOICEVOX /speakers keeps talk and streaming_talk, drops singing, survives bad JSON", Sync(VoicevoxSpeakers)),
        ("voice: VOICEVOX client sends audio_query then synthesis and reads the WAV", Async(VoicevoxClientFlow)),
        ("voice: read-aloud synthesizes ahead, opens then closes the mouth, and stops", Async(SpeechQueueFlow)),
        ("voice: ReplyReceived fires once per shown reply, not on failure", Async(ReplyReceivedEvent)),
        ("voice: live probe (only with SERENE_VOICE_LIVE=1) VOICEVOX speaks, CrispASR writes it back", Async(LiveRoundTrip)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static Func<Task> Async(Func<Task> action) => action;
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
    static bool Near(double a, double b, double tolerance = 1e-3) => Math.Abs(a - b) <= tolerance;

    static VoiceWav Tone(int sampleRate, double seconds, short amplitude, int channels = 1)
    {
        int frames = (int)(sampleRate * seconds);
        var samples = new short[frames * channels];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++)
                samples[i * channels + c] = (short)(i % 2 == 0 ? amplitude : -amplitude);
        return new VoiceWav(sampleRate, channels, samples);
    }

    static void SettingsPageSave()
    {
        string dir = Path.Combine(Path.GetTempPath(), "serene-voice-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """
                { "settingsVersion": 2, "resident": { "closeToTray": false },
                  "voice": { "asrThreads": 6, "asrModel": "C:\\models\\x.gguf", "voicevoxStyleId": 3 } }
                """);
            var store = new SettingsStore(dir);
            store.SaveVoiceSettings(inputEnabled: true, outputEnabled: true, voicevoxStyleId: 8);
            VoiceSettings loaded = VoiceSettings.Load(dir);
            Check(loaded.InputEnabled && loaded.OutputEnabled && loaded.VoicevoxStyleId == 8, "switches saved");
            Check(loaded.AsrThreads == 6 && loaded.AsrModel == @"C:\models\x.gguf", "hand-edited voice keys kept");
            Check(store.LoadResidentSettings().CloseToTray == false, "other sections kept");

            store.SaveVoiceSettings(inputEnabled: false, outputEnabled: false, voicevoxStyleId: null);
            loaded = VoiceSettings.Load(dir);
            Check(!loaded.InputEnabled && !loaded.OutputEnabled && loaded.VoicevoxStyleId is null, "turned off, style removed");
            Check(!File.ReadAllText(path).Contains("voicevoxStyleId"), "no null style key left in the file");

            string fresh = Path.Combine(dir, "fresh");
            Directory.CreateDirectory(fresh);
            new SettingsStore(fresh).SaveVoiceSettings(false, true, 2);
            Check(VoiceSettings.Load(fresh).VoicevoxStyleId == 2, "works without an existing settings.json");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    static void VoicevoxSpeakers()
    {
        const string json = """
            [
              { "name": "四国めたん", "speaker_uuid": "a", "styles": [
                  { "name": "ノーマル", "id": 2, "type": "talk" },
                  { "name": "ハミング", "id": 3000, "type": "frame_decode" },
                  { "name": "ささやき", "id": 36, "type": "streaming_talk" } ] },
              { "name": "波音リツ", "styles": [ { "name": "クイーン", "id": 3065, "type": "sing" } ] },
              { "name": "ずんだもん", "styles": [ { "name": "あまあま", "id": 1 }, { "name": "bad", "id": "x" } ] },
              { "name": "no styles" }
            ]
            """;
        IReadOnlyList<VoicevoxVoice> voices = VoicevoxClient.ParseSpeakers(json);
        Check(voices.Count == 3, "talk styles only: " + voices.Count);
        Check(voices[0] == new VoicevoxVoice(2, "四国めたん", "ノーマル"), "first voice");
        Check(voices[1] == new VoicevoxVoice(36, "四国めたん", "ささやき"), "streaming_talk (ENGINE 0.26) is a talk style");
        Check(voices[2] == new VoicevoxVoice(1, "ずんだもん", "あまあま"), "missing type counts as talk");
        Check(voices[0].Label == "四国めたん（ノーマル）", "label");
        Check(VoicevoxClient.ParseSpeakers("not json").Count == 0 && VoicevoxClient.ParseSpeakers("{}").Count == 0, "bad JSON -> empty");
    }

    static void MouthEnvelopeMath()
    {
        Check(MouthEnvelope.RmsToOpenness(0) == 0, "silence is closed");
        Check(Near(MouthEnvelope.Rms(new float[] { 0.1f, -0.1f, 0.1f, -0.1f }), 0.1), "RMS of the V0 example");
        Check(Near(MouthEnvelope.RmsToOpenness(0.1), 25.0 / 30.0, 1e-3), "-20 dB -> 25/30");
        Check(MouthEnvelope.RmsToOpenness(1.0) == 1.0 && MouthEnvelope.RmsToOpenness(0.001) == 0.0, "clamped to 0..1");
        Check(Near(MouthEnvelope.Smooth(0, 25.0 / 30.0), 0.5), "opening rate 0.6");
        Check(Near(MouthEnvelope.Smooth(0.5, 0), 0.35), "closing rate 0.3");

        float[] quiet = MouthEnvelope.FromWav(new VoiceWav(24000, 1, new short[24000]));
        Check(quiet.Length == 20 && quiet.All(v => v == 0), "1 s of silence -> 20 closed frames");
        float[] loud = MouthEnvelope.FromWav(Tone(24000, 1.0, 3277)); // 0.1 full scale
        Check(loud.Length == 20 && loud[0] > 0.45f && loud[0] < 0.55f && loud[^1] > 0.8f, "tone opens over 2-3 frames: " + string.Join(",", loud));
        Check(MouthEnvelope.FromWav(new VoiceWav(1000, 1, new short[1000 * 70])).Length == MouthEnvelope.MaxFrames, "60 s cap");
    }

    static void WavFiles()
    {
        VoiceWav mono = Tone(16000, 0.25, 1000);
        VoiceWav back = VoiceWav.Parse(mono.ToBytes());
        Check(back.SampleRate == 16000 && back.Channels == 1 && back.Samples.SequenceEqual(mono.Samples), "16 kHz mono round trip");

        var stereo = new VoiceWav(48000, 2, new short[] { 1000, 3000, -2000, -4000 });
        float[] averaged = VoiceWav.Parse(stereo.ToBytes()).ToMonoFloats();
        Check(averaged.Length == 2 && Near(averaged[0], 2000 / 32768.0) && Near(averaged[1], -3000 / 32768.0), "stereo averaged");

        byte[] eightBit = mono.ToBytes();
        eightBit[34] = 8;
        bool refused = false;
        try { VoiceWav.Parse(eightBit); } catch (InvalidDataException) { refused = true; }
        Check(refused, "8-bit refused");
        refused = false;
        try { VoiceWav.Parse(Encoding.ASCII.GetBytes("not a wav file at all")); } catch (InvalidDataException) { refused = true; }
        Check(refused, "garbage refused");
    }

    static void SpokenText()
    {
        Check(SpeechText.Clean("見て https://example.com/a?b=1 これ") == "見て これ", SpeechText.Clean("見て https://example.com/a?b=1 これ"));
        Check(SpeechText.Clean("```cs\nvar x = 1;\n```できた") == "できた", SpeechText.Clean("```cs\nvar x = 1;\n```できた"));
        Check(SpeechText.Clean("やったね😊✨") == "やったね", SpeechText.Clean("やったね😊✨"));
        IReadOnlyList<string> sentences = SpeechText.SplitSentences("おはよう！今日はいい天気だね。「散歩に行こう？」\nうん");
        Check(sentences.SequenceEqual(new[] { "おはよう！", "今日はいい天気だね。", "「散歩に行こう？」", "うん" }), string.Join("|", sentences));
        Check(SpeechText.SplitSentences("……。！").Count == 0 && SpeechText.SplitSentences(null).Count == 0, "punctuation only -> nothing");
        string longSentence = string.Concat(Enumerable.Repeat("とても長い文が続いて、", 20)) + "終わり。";
        Check(SpeechText.SplitSentences(longSentence).All(s => s.Length <= SpeechText.MaxSentenceChars), "long sentence is cut");

        Check(!VoiceInputText.IsSendable("") && !VoiceInputText.IsSendable(" 。、") && !VoiceInputText.IsSendable(null), "empty ASR text");
        Check(VoiceInputText.IsSendable("こんにちは。"), "speech is sent");
    }

    static void SpeechMouthContract()
    {
        Check(ContractVersion.Current == "1.11" && CommandVerbs.IsKnown(CommandVerbs.SpeechMouth) && CommandVerbs.SpeechMouth == "speech.mouth");
        var payload = new CharacterCommandPayload
        {
            CommandId = "cmd-mouth-1",
            Verb = CommandVerbs.SpeechMouth,
            Args = new CharacterCommandArgs { MouthFrameMs = 50, MouthLevels = new List<float> { 0f, 0.5f, 1f } }
        };
        Envelope env = Envelope.Create(MessageKind.Command, MessageTypes.CharacterCommand, MessageSource.System, 1, payload);
        byte[] encoded = ContractJson.Encode(env);
        string json = Encoding.UTF8.GetString(encoded);
        Check(json.Contains("\"verb\":\"speech.mouth\"") && json.Contains("\"mouthFrameMs\":50") && json.Contains("\"mouthLevels\":[0.0,0.5,1.0]"), json);
        CharacterCommandPayload decoded = ContractJson.Decode(encoded).ReadPayload<CharacterCommandPayload>();
        Check(decoded.Args.MouthFrameMs == 50 && decoded.Args.MouthLevels.SequenceEqual(new[] { 0f, 0.5f, 1f }), "decoded");

        Check(SpeechMouthRules.Validate(50, new List<float> { 0f, 1f }) is null, "valid");
        Check(SpeechMouthRules.Validate(null, new List<float>()) is null, "empty closes the mouth");
        Check(SpeechMouthRules.Validate(50, null) is not null, "levels required");
        Check(SpeechMouthRules.Validate(null, new List<float> { 0.5f }) is not null, "frame length required");
        Check(SpeechMouthRules.Validate(5, new List<float> { 0.5f }) is not null, "frame too short");
        Check(SpeechMouthRules.Validate(50, new List<float> { 1.5f }) is not null && SpeechMouthRules.Validate(50, new List<float> { -0.1f }) is not null
            && SpeechMouthRules.Validate(50, new List<float> { float.NaN }) is not null, "out of 0..1");
        Check(SpeechMouthRules.Validate(50, Enumerable.Repeat(0.5f, SpeechMouthRules.MaxLevels + 1).ToList()) is not null, "too long");

        var levels = new List<float> { 0f, 1f };
        Check(Near(SpeechMouthRules.LevelAt(levels, 50, 25), 0.5) && Near(SpeechMouthRules.LevelAt(levels, 50, 75), 0.5)
            && SpeechMouthRules.LevelAt(levels, 50, 100) == 0f && SpeechMouthRules.LevelAt(levels, 50, -1) == 0f, "interpolation and end");
    }

    static void Settings()
    {
        VoiceSettings defaults = VoiceSettings.Defaults(@"C:\settings");
        Check(!defaults.InputEnabled && !defaults.OutputEnabled && defaults.VoicevoxStyleId is null, "off by default");
        Check(defaults.AsrModel.EndsWith(Path.Combine("voice", "models", VoiceSettings.DefaultAsrModelFile)) && defaults.VoicevoxUrl == "http://127.0.0.1:50021");
        Check(VoiceSettings.Parse("{}", defaults) == defaults && VoiceSettings.Parse("not json", defaults) == defaults, "no section / broken JSON");

        var logs = new List<string>();
        VoiceSettings parsed = VoiceSettings.Parse(
            "{\"voice\":{\"inputEnabled\":true,\"outputEnabled\":true,\"voicevoxStyleId\":8,\"asrThreads\":64," +
            "\"asrModel\":\"D:\\\\m.gguf\",\"voicevoxUrl\":\"http://localhost:50021/\"}}", defaults, logs.Add);
        Check(parsed.InputEnabled && parsed.OutputEnabled && parsed.VoicevoxStyleId == 8 && parsed.AsrThreads == 16
            && parsed.AsrModel == @"D:\m.gguf" && parsed.VoicevoxUrl == "http://localhost:50021", parsed.ToString());

        VoiceSettings remote = VoiceSettings.Parse("{\"voice\":{\"voicevoxUrl\":\"http://192.168.1.5:50021\",\"voicevoxStyleId\":-1}}", defaults, logs.Add);
        Check(remote.VoicevoxUrl == defaults.VoicevoxUrl && remote.VoicevoxStyleId is null && logs.Count >= 2, "remote URL and negative id refused");
        Check(!VoiceSettings.IsLoopbackHttpUrl("https://127.0.0.1:50021") && !VoiceSettings.IsLoopbackHttpUrl("http://user@127.0.0.1/")
            && VoiceSettings.IsLoopbackHttpUrl("http://127.0.0.1:50021"), "loopback http only");
    }

    static void AsrServerBasics()
    {
        string dir = Path.Combine(Path.GetTempPath(), "serene-voice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var settings = VoiceSettings.Defaults(dir) with { InputEnabled = true };
            Check(AsrServer.CheckFiles(settings) == AsrStartStatus.ExecutableMissing, "no exe");
            Directory.CreateDirectory(Path.GetDirectoryName(settings.AsrExecutable)!);
            File.WriteAllBytes(settings.AsrExecutable, new byte[] { 0 });
            Check(AsrServer.CheckFiles(settings) == AsrStartStatus.ModelMissing, "no model");
            Directory.CreateDirectory(Path.GetDirectoryName(settings.AsrModel)!);
            File.WriteAllBytes(settings.AsrModel, new byte[] { 0 });
            Check(AsrServer.CheckFiles(settings) == AsrStartStatus.Ready, "both present");

            string args = AsrServer.BuildArguments(settings, 12345);
            Check(args.Contains("--server") && args.Contains("--host 127.0.0.1") && args.Contains("--port 12345") && args.Contains("-l ja")
                && args.Contains("\"" + settings.AsrModel + "\""), args);
        }
        finally { Directory.Delete(dir, recursive: true); }

        Check(AsrServer.ParseTranscription("{\"text\": \"おはよう。\"}") == "おはよう。" && AsrServer.ParseTranscription("{}") == "");
        bool refused = false;
        try { AsrServer.ParseTranscription("<html>"); } catch (InvalidDataException) { refused = true; }
        Check(refused, "non-JSON answer");
    }

    sealed class FakeVoicevox : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        public string QueryBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Method + " " + request.RequestUri!.PathAndQuery);
            if (request.RequestUri.AbsolutePath == "/audio_query")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"accent_phrases\":[]}") };
            if (request.RequestUri.AbsolutePath == "/synthesis")
            {
                QueryBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Tone(24000, 0.1, 1000).ToBytes()) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    static async Task VoicevoxClientFlow()
    {
        bool refused = false;
        try { new VoicevoxClient("http://10.0.0.2:50021", 8); } catch (ArgumentException) { refused = true; }
        Check(refused, "remote engine refused");

        var fake = new FakeVoicevox();
        using var client = new VoicevoxClient("http://127.0.0.1:50021", 8, fake);
        VoiceWav wav = await client.SynthesizeAsync("今日は 晴れ&雨?", CancellationToken.None);
        Check(wav.SampleRate == 24000 && wav.FrameCount == 2400, "WAV read");
        Check(fake.Requests.Count == 2 && fake.Requests[0].StartsWith("POST /audio_query?text=") && fake.Requests[0].EndsWith("&speaker=8")
            && fake.Requests[0].Contains("%26") && fake.Requests[1] == "POST /synthesis?speaker=8", string.Join(" | ", fake.Requests));
        Check(fake.QueryBody == "{\"accent_phrases\":[]}", "query passed through");
    }

    sealed class FakeSynth : ISpeechSynthesizer
    {
        public readonly List<string> Requested = new();
        public Task<VoiceWav> SynthesizeAsync(string text, CancellationToken cancellationToken)
        {
            lock (Requested) Requested.Add(text);
            return Task.FromResult(Tone(24000, 0.2, 3000));
        }
    }

    sealed class FakeOutput : IAudioOutput
    {
        public readonly List<TaskCompletionSource> Plays = new();
        public readonly SemaphoreSlim Started = new(0);
        public Task PlayAsync(VoiceWav audio, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            lock (Plays) Plays.Add(tcs);
            Started.Release();
            return tcs.Task;
        }
    }

    static async Task SpeechQueueFlow()
    {
        var synth = new FakeSynth();
        var output = new FakeOutput();
        var mouths = new List<float[]>();
        using var queue = new SpeechQueue(synth, output, levels => { lock (mouths) mouths.Add(levels); });
        var speaking = new List<bool>();
        queue.SpeakingChanged += speaking.Add;

        Task first = queue.SpeakAsync("おはよう。今日は晴れ。");
        Check(await output.Started.WaitAsync(TimeSpan.FromSeconds(5)), "first sentence plays");
        Check(synth.Requested.SequenceEqual(new[] { "おはよう。", "今日は晴れ。" }), "second sentence synthesized while the first plays: " + string.Join("|", synth.Requested));
        Check(mouths.Count == 1 && mouths[0].Length == 4 && mouths[0][0] > 0, "mouth sent before playing");
        output.Plays[0].SetResult();
        Check(await output.Started.WaitAsync(TimeSpan.FromSeconds(5)), "second sentence plays");
        output.Plays[1].SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Check(mouths.Count == 3 && mouths[2].Length == 0, "mouth closed at the end");
        Check(speaking.SequenceEqual(new[] { true, false }) && !queue.IsSpeaking, "speaking flag");

        Task second = queue.SpeakAsync("長いお話。");
        Check(await output.Started.WaitAsync(TimeSpan.FromSeconds(5)), "plays again");
        queue.Stop();
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Check(mouths[^1].Length == 0 && !queue.IsSpeaking, "stop closes the mouth");

        Task third = queue.SpeakAsync("一つ目。");
        Check(await output.Started.WaitAsync(TimeSpan.FromSeconds(5)), "third plays");
        Task fourth = queue.SpeakAsync("二つ目。");
        await third.WaitAsync(TimeSpan.FromSeconds(5));
        Check(await output.Started.WaitAsync(TimeSpan.FromSeconds(5)), "a new reply replaces the old one");
        output.Plays[^1].SetResult();
        await fourth.WaitAsync(TimeSpan.FromSeconds(5));
        Check(synth.Requested[^1] == "二つ目。", "the new reply is spoken");
        Check(queue.SpeakAsync("😊").IsCompleted, "nothing to say");
    }

    static async Task ReplyReceivedEvent()
    {
        int call = 0;
        var controller = new ChatTurnController(
            sendDialogueAsync: (text, ct) =>
            {
                call++;
                if (call == 2) throw new TimeoutException("timed out");
                return Task.FromResult((new DialogueReplyPayload { ConversationId = "main", Text = "やあ。" }, "mogana"));
            },
            isAgentReady: () => true,
            strings: ChatStrings.Default);
        var received = new List<string>();
        controller.ReplyReceived += reply => received.Add(reply.Text);

        await controller.SubmitAsync("こんにちは", () => { }, _ => false);
        Check(received.SequenceEqual(new[] { "やあ。" }), "one reply, one event");
        await controller.SubmitAsync("もう一回", () => { }, _ => false);
        Check(received.Count == 1 && controller.ActiveError is not null, "failure raises no event");
    }

    // Real services, run by hand on the demo PC (V4):
    //   SERENE_VOICE_LIVE=1, SERENE_VOICE_ASR_EXE=<crispasr.exe>, SERENE_VOICE_ASR_MODEL=<gguf>, SERENE_VOICE_STYLE=<VOICEVOX style id, default 8>
    static async Task LiveRoundTrip()
    {
        if (Environment.GetEnvironmentVariable("SERENE_VOICE_LIVE") != "1") return;
        string exe = Environment.GetEnvironmentVariable("SERENE_VOICE_ASR_EXE") ?? throw new Exception("SERENE_VOICE_ASR_EXE is not set");
        string model = Environment.GetEnvironmentVariable("SERENE_VOICE_ASR_MODEL") ?? throw new Exception("SERENE_VOICE_ASR_MODEL is not set");
        int style = int.TryParse(Environment.GetEnvironmentVariable("SERENE_VOICE_STYLE"), out int parsed) ? parsed : 8;
        var settings = VoiceSettings.Defaults(Path.GetTempPath()) with { InputEnabled = true, OutputEnabled = true, AsrExecutable = exe, AsrModel = model, VoicevoxStyleId = style };

        const string sentence = "今日はいい天気ですね。散歩に行きましょう。";
        using var voicevox = new VoicevoxClient(settings.VoicevoxUrl, style);
        Check(await voicevox.IsAvailableAsync(CancellationToken.None), "VOICEVOX ENGINE is not running at " + settings.VoicevoxUrl);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        VoiceWav spoken = await voicevox.SynthesizeAsync(sentence, CancellationToken.None);
        long synthMs = clock.ElapsedMilliseconds;
        float[] mouth = MouthEnvelope.FromWav(spoken);
        Check(mouth.Length > 10 && mouth.Max() > 0.5f, "the mouth opens while speaking");

        await using var asr = new AsrServer(settings, Console.WriteLine);
        clock.Restart();
        AsrStartStatus status = await asr.EnsureStartedAsync(CancellationToken.None);
        long startMs = clock.ElapsedMilliseconds;
        Check(status == AsrStartStatus.Ready, "ASR start: " + status);
        clock.Restart();
        string text = await asr.TranscribeAsync(ResampleMono(spoken, 16000), CancellationToken.None);
        long asrMs = clock.ElapsedMilliseconds;
        Console.WriteLine($"  voice live: synth {synthMs} ms ({spoken.Duration.TotalSeconds:0.0} s audio), ASR start {startMs} ms, transcribe {asrMs} ms -> \"{text}\"");
        Check(text.Contains("天気") && text.Contains("散歩"), "transcript: " + text);
    }

    // Linear interpolation, enough to hand the 24 kHz VOICEVOX output to the 16 kHz ASR like a microphone would.
    static VoiceWav ResampleMono(VoiceWav source, int sampleRate)
    {
        float[] mono = source.ToMonoFloats();
        int count = (int)((long)mono.Length * sampleRate / source.SampleRate);
        var samples = new short[count];
        for (int i = 0; i < count; i++)
        {
            double position = (double)i * source.SampleRate / sampleRate;
            int index = (int)position;
            float a = mono[Math.Min(index, mono.Length - 1)], b = mono[Math.Min(index + 1, mono.Length - 1)];
            float value = a + (b - a) * (float)(position - index);
            samples[i] = (short)Math.Clamp(value * 32768f, short.MinValue, short.MaxValue);
        }
        return new VoiceWav(sampleRate, 1, samples);
    }
}
