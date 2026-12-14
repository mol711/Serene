#nullable enable
namespace Serene.Desktop.Voice;

// Mouth openness for lip sync (V3, design V0 3.2): one value in 0..1 per 50 ms of the spoken audio.
//   RMS = sqrt(mean(x^2)) per frame -> L = 20 log10(RMS + eps) dB -> w = clamp((L - Lmin) / (Lmax - Lmin), 0, 1)
//   then smoothed: w_now = w_prev + a (w - w_prev), a = 0.6 while opening and 0.3 while closing.
internal static class MouthEnvelope
{
    public const int FrameMs = 50;
    public const int MaxFrames = 1200; // 60 s, the contract limit for speech.mouth
    public const double FloorDb = -45.0;
    public const double CeilingDb = -15.0;
    public const double OpenRate = 0.6;
    public const double CloseRate = 0.3;
    private const double Epsilon = 1e-6;

    public static double RmsToOpenness(double rms)
    {
        double db = 20.0 * Math.Log10(rms + Epsilon);
        double w = (db - FloorDb) / (CeilingDb - FloorDb);
        return Math.Clamp(w, 0.0, 1.0);
    }

    public static double Smooth(double previous, double target) =>
        previous + (target >= previous ? OpenRate : CloseRate) * (target - previous);

    public static double Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0.0;
        double sum = 0.0;
        foreach (float x in samples) sum += (double)x * x;
        return Math.Sqrt(sum / samples.Length);
    }

    public static float[] FromMono(ReadOnlySpan<float> mono, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        int frameSamples = Math.Max(1, sampleRate * FrameMs / 1000);
        int frames = Math.Min(MaxFrames, (mono.Length + frameSamples - 1) / frameSamples);
        var levels = new float[frames];
        double previous = 0.0;
        for (int i = 0; i < frames; i++)
        {
            int start = i * frameSamples;
            int length = Math.Min(frameSamples, mono.Length - start);
            previous = Smooth(previous, RmsToOpenness(Rms(mono.Slice(start, length))));
            levels[i] = (float)Math.Round(previous, 3);
        }
        return levels;
    }

    public static float[] FromWav(VoiceWav wav) => FromMono(wav.ToMonoFloats(), wav.SampleRate);
}
