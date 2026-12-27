using AITool.VoiceVisualizer.Core;
using Xunit;

namespace AITool.VoiceVisualizer.Core.Tests;

public class CoreTests
{
    private const int Rate = 16000;

    private static float[] Sine(double frequency, double seconds, int sampleRate = Rate, double amplitude = 0.5)
    {
        int count = (int)(seconds * sampleRate);
        var samples = new float[count];
        for (int i = 0; i < count; i++)
            samples[i] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / sampleRate));
        return samples;
    }

    /// <summary>
    /// Synthetic vowel: an impulse train at f0 through a cascade of
    /// second-order resonators at the given formant frequencies — the
    /// classic source-filter model LPC analysis assumes.
    /// </summary>
    private static float[] Vowel(double f0, double[] formants, double[] bandwidths, double seconds)
    {
        int count = (int)(seconds * Rate);
        var signal = new double[count];
        double period = Rate / f0;
        for (double position = 0; position < count; position += period)
            signal[(int)position] = 1.0;

        for (int f = 0; f < formants.Length; f++)
        {
            double radius = Math.Exp(-Math.PI * bandwidths[f] / Rate);
            double angle = 2 * Math.PI * formants[f] / Rate;
            double b1 = -2 * radius * Math.Cos(angle);
            double b2 = radius * radius;
            var output = new double[count];
            for (int i = 0; i < count; i++)
            {
                double value = signal[i];
                if (i >= 1) value -= b1 * output[i - 1];
                if (i >= 2) value -= b2 * output[i - 2];
                output[i] = value;
            }
            signal = output;
        }

        double peak = signal.Max(Math.Abs);
        return signal.Select(v => (float)(v / peak * 0.7)).ToArray();
    }

    [Theory]
    [InlineData(110)]
    [InlineData(220)]
    [InlineData(440)]
    public void PitchOfSineIsAccurate(double frequency)
    {
        var frame = VoiceAnalyzer.AnalyzeFrame(
            Sine(frequency, 0.2), Rate, 0, new AnalysisOptions());
        Assert.NotNull(frame.PitchHz);
        Assert.InRange(frame.PitchHz!.Value, frequency * 0.98, frequency * 1.02);
    }

    [Fact]
    public void PitchOfHarmonicVoiceIsFundamentalNotOctave()
    {
        // Harmonics of 120 Hz with a falling spectrum, like a sung vowel.
        int count = Rate / 2;
        var samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            double value = 0;
            for (int harmonic = 1; harmonic <= 20; harmonic++)
                value += Math.Sin(2 * Math.PI * 120 * harmonic * i / Rate) / harmonic;
            samples[i] = (float)(value * 0.3);
        }

        var frame = VoiceAnalyzer.AnalyzeFrame(samples, Rate, 0, new AnalysisOptions());
        Assert.NotNull(frame.PitchHz);
        Assert.InRange(frame.PitchHz!.Value, 115, 125);
    }

    [Fact]
    public void SilenceIsUnvoiced()
    {
        var frame = VoiceAnalyzer.AnalyzeFrame(
            new float[Rate / 2], Rate, 0, new AnalysisOptions());
        Assert.Null(frame.PitchHz);
        Assert.Empty(frame.Formants);
    }

    [Fact]
    public void FormantsOfSyntheticVowelA()
    {
        // /a/: F1 730, F2 1090, F3 2440 Hz.
        float[] vowel = Vowel(120, new[] { 730.0, 1090, 2440 }, new[] { 80.0, 90, 120 }, 0.5);
        var frame = VoiceAnalyzer.AnalyzeFrame(vowel, Rate, 0, new AnalysisOptions());

        Assert.NotNull(frame.PitchHz);
        Assert.InRange(frame.PitchHz!.Value, 114, 126);
        Assert.True(frame.Formants.Count >= 3,
            $"expected at least 3 formants, got {frame.Formants.Count}: " +
            string.Join(", ", frame.Formants.Select(f => $"{f.FrequencyHz:F0}")));
        Assert.InRange(frame.Formants[0].FrequencyHz, 580, 880);
        Assert.InRange(frame.Formants[1].FrequencyHz, 940, 1240);
        Assert.InRange(frame.Formants[2].FrequencyHz, 2200, 2700);
    }

    [Fact]
    public void FormantsOfSyntheticVowelI()
    {
        // /i/: low F1, high F2 — the opposite corner of the vowel space.
        float[] vowel = Vowel(150, new[] { 270.0, 2290, 3010 }, new[] { 60.0, 100, 130 }, 0.5);
        var frame = VoiceAnalyzer.AnalyzeFrame(vowel, Rate, 0, new AnalysisOptions());

        Assert.True(frame.Formants.Count >= 2,
            $"expected at least 2 formants, got {frame.Formants.Count}: " +
            string.Join(", ", frame.Formants.Select(f => $"{f.FrequencyHz:F0}")));
        Assert.InRange(frame.Formants[0].FrequencyHz, 180, 420);
        Assert.Contains(frame.Formants, f => f.FrequencyHz is > 2000 and < 2600);
    }

    [Fact]
    public void AnalyzeBufferTracksPitchGlide()
    {
        int count = Rate; // 1 second, 150 -> 300 Hz glide
        var samples = new float[count];
        double phase = 0;
        for (int i = 0; i < count; i++)
        {
            double frequency = 150 + 150.0 * i / count;
            phase += 2 * Math.PI * frequency / Rate;
            double value = 0;
            for (int harmonic = 1; harmonic <= 10; harmonic++)
                value += Math.Sin(phase * harmonic) / harmonic;
            samples[i] = (float)(value * 0.3);
        }

        var frames = VoiceAnalyzer.AnalyzeBuffer(
            new AudioBuffer(samples, Rate), new AnalysisOptions());
        var voiced = frames.Where(f => f.PitchHz.HasValue).ToList();
        Assert.True(voiced.Count > frames.Count * 0.8);
        Assert.InRange(voiced[5].PitchHz!.Value, 140, 175);
        Assert.InRange(voiced[^5].PitchHz!.Value, 270, 310);
    }

    [Fact]
    public void Resample48kTo16kKeepsPitch()
    {
        float[] samples = Sine(330, 0.3, sampleRate: 48000);
        var frame = VoiceAnalyzer.AnalyzeFrame(samples, 48000, 0, new AnalysisOptions());
        Assert.NotNull(frame.PitchHz);
        Assert.InRange(frame.PitchHz!.Value, 323, 337);
    }

    [Fact]
    public void WavRoundTrip()
    {
        var buffer = new AudioBuffer(Sine(440, 0.25), 44100);
        AudioBuffer read = WavFile.Read(WavFile.Write(buffer));
        Assert.Equal(44100, read.SampleRate);
        Assert.Equal(buffer.Samples.Length, read.Samples.Length);
        for (int i = 0; i < read.Samples.Length; i += 97)
            Assert.InRange(Math.Abs(read.Samples[i] - buffer.Samples[i]), 0, 0.001);
    }

    [Fact]
    public void NoteNames()
    {
        Assert.Equal("A4", NoteName.FromFrequency(440));
        Assert.StartsWith("C4", NoteName.FromFrequency(261.63));
        Assert.Equal("-", NoteName.FromFrequency(0));
    }
}

public class VoiceComparisonTests
{
    private static List<AnalysisFrame> Frames(
        double pitch, double f1, double f2, double f3, int count = 50)
    {
        var frames = new List<AnalysisFrame>();
        for (int i = 0; i < count; i++)
        {
            frames.Add(new AnalysisFrame
            {
                TimeSeconds = i * 0.02,
                Rms = 0.2,
                PitchHz = pitch,
                PitchClarity = 0.95,
                Formants = new[]
                {
                    new Formant(f1, 80),
                    new Formant(f2, 90),
                    new Formant(f3, 120),
                    new Formant(3500, 150),
                },
            });
        }
        return frames;
    }

    [Fact]
    public void IdenticalVoiceScoresHigh()
    {
        var report = VoiceComparison.Compare(
            Frames(200, 730, 1090, 2440), Frames(202, 740, 1100, 2450));
        Assert.NotNull(report.Score);
        Assert.True(report.Score!.Value >= 85, $"score={report.Score}");
        Assert.Contains(report.Advice, a => a.Contains("ほぼ合っています"));
    }

    [Fact]
    public void LowerClosedBackVoiceGetsArticulationAdvice()
    {
        // Live: lower pitch, smaller F1 (mouth closed), smaller F2 (tongue back).
        var report = VoiceComparison.Compare(
            Frames(220, 730, 1400, 2600), Frames(185, 520, 950, 2600));
        Assert.NotNull(report.Score);
        Assert.True(report.Score!.Value < 65, $"score={report.Score}");
        Assert.Contains(report.Advice, a => a.Contains("高く発声"));
        Assert.Contains(report.Advice, a => a.Contains("口をもう少し開け"));
        Assert.Contains(report.Advice, a => a.Contains("舌を前に出し"));
    }

    [Fact]
    public void HigherOpenFrontVoiceGetsReverseAdvice()
    {
        var report = VoiceComparison.Compare(
            Frames(180, 500, 900, 2400), Frames(230, 800, 1600, 2400));
        Assert.Contains(report.Advice, a => a.Contains("低く発声"));
        Assert.Contains(report.Advice, a => a.Contains("口の開きを少し小さく"));
        Assert.Contains(report.Advice, a => a.Contains("舌を奥に引き"));
    }

    [Fact]
    public void MissingLiveVoiceExplainsWhatToDo()
    {
        var report = VoiceComparison.Compare(
            Frames(200, 730, 1090, 2440), new List<AnalysisFrame>());
        Assert.Null(report.Score);
        Assert.Contains(report.Advice, a => a.Contains("母音を1〜2秒"));
    }
}
