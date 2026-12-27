namespace AITool.VoiceVisualizer.Core;

/// <summary>
/// Frame-by-frame pitch + formant analysis. Everything is analyzed at
/// 16 kHz: high enough for formants up to ~5.5 kHz, low enough that a
/// 2048-sample window covers several periods of a 50 Hz voice.
/// </summary>
public static class VoiceAnalyzer
{
    public const int AnalysisSampleRate = 16000;
    /// <summary>Pitch window at the analysis rate (128 ms).</summary>
    public const int PitchWindowSamples = 2048;
    /// <summary>Formant (LPC) window at the analysis rate (32 ms).</summary>
    public const int FormantWindowSamples = 512;

    /// <summary>
    /// Analyzes one window of audio (any sample rate). The window should be
    /// at least ~100 ms for low pitches; shorter input still analyzes with
    /// what is there.
    /// </summary>
    public static AnalysisFrame AnalyzeFrame(
        ReadOnlySpan<float> samples, int sampleRate, double timeSeconds, AnalysisOptions options)
    {
        options.Validate();
        float[] analysis = sampleRate == AnalysisSampleRate
            ? samples.ToArray()
            : Resampler.Resample(samples, sampleRate, AnalysisSampleRate);
        return AnalyzeAnalysisRate(analysis, timeSeconds, options, samples);
    }

    private static AnalysisFrame AnalyzeAnalysisRate(
        float[] analysis, double timeSeconds, AnalysisOptions options,
        ReadOnlySpan<float> waveformSource)
    {
        var frame = new AnalysisFrame { TimeSeconds = timeSeconds };

        double sumSquares = 0;
        float min = float.MaxValue, max = float.MinValue;
        int centerStart = Math.Max(0, analysis.Length / 2 - 128);
        int centerEnd = Math.Min(analysis.Length, centerStart + 256);
        for (int i = centerStart; i < centerEnd; i++)
            sumSquares += (double)analysis[i] * analysis[i];
        int centerCount = Math.Max(1, centerEnd - centerStart);
        frame.Rms = Math.Sqrt(sumSquares / centerCount);

        foreach (float sample in waveformSource)
        {
            if (sample < min) min = sample;
            if (sample > max) max = sample;
        }
        if (waveformSource.Length > 0)
        {
            frame.MinSample = min;
            frame.MaxSample = max;
            frame.Peak = Math.Max(Math.Abs(min), Math.Abs(max));
        }

        if (frame.Rms < options.SilenceRms || analysis.Length < 256)
            return frame;

        ReadOnlySpan<float> pitchWindow = CenterSlice(analysis, PitchWindowSamples);
        PitchDetector.Result pitch = PitchDetector.Detect(pitchWindow, AnalysisSampleRate, options);
        frame.PitchHz = pitch.PitchHz;
        frame.PitchClarity = pitch.Clarity;

        ReadOnlySpan<float> formantWindow = CenterSlice(analysis, FormantWindowSamples);
        frame.Formants = FormantDetector.Detect(formantWindow, AnalysisSampleRate, options);
        return frame;
    }

    private static ReadOnlySpan<float> CenterSlice(float[] samples, int length)
    {
        if (samples.Length <= length) return samples;
        int start = (samples.Length - length) / 2;
        return samples.AsSpan(start, length);
    }

    /// <summary>
    /// Analyzes a whole buffer into a track of frames. The hop adapts to the
    /// duration so very long files stay tractable.
    /// </summary>
    public static List<AnalysisFrame> AnalyzeBuffer(
        AudioBuffer buffer, AnalysisOptions options, double? hopSeconds = null)
    {
        options.Validate();
        float[] analysis = buffer.SampleRate == AnalysisSampleRate
            ? buffer.Samples
            : Resampler.Resample(buffer.Samples, buffer.SampleRate, AnalysisSampleRate);

        double duration = (double)analysis.Length / AnalysisSampleRate;
        double hop = hopSeconds ?? (duration > 600 ? 0.05 : duration > 120 ? 0.02 : 0.01);
        int hopSamples = Math.Max(1, (int)Math.Round(hop * AnalysisSampleRate));
        int frameCount = analysis.Length == 0 ? 0 : (int)Math.Ceiling((double)analysis.Length / hopSamples);

        var frameArray = new AnalysisFrame[frameCount];
        // Frames are independent; a minute of audio is ~6000 of them, so
        // spread the FFT/LPC work across cores.
        Parallel.For(0, frameCount, index =>
        {
            var window = new float[PitchWindowSamples];
            int center = index * hopSamples + hopSamples / 2;
            int windowStart = center - PitchWindowSamples / 2;
            int copyStart = Math.Max(0, windowStart);
            int copyEnd = Math.Min(analysis.Length, windowStart + PitchWindowSamples);
            if (copyEnd > copyStart)
                Array.Copy(analysis, copyStart, window, copyStart - windowStart, copyEnd - copyStart);

            int hopStart = index * hopSamples;
            int hopEnd = Math.Min(analysis.Length, hopStart + hopSamples);
            frameArray[index] = AnalyzeAnalysisRate(
                window, (double)center / AnalysisSampleRate, options,
                analysis.AsSpan(hopStart, Math.Max(0, hopEnd - hopStart)));
        });

        var frames = new List<AnalysisFrame>(frameArray);
        SmoothPitchTrack(frames);
        return frames;
    }

    /// <summary>
    /// Removes one-frame octave spikes: a voiced frame whose pitch is about
    /// double or half the median of its voiced neighbours is folded back,
    /// and a short median filter takes out remaining jitter.
    /// </summary>
    public static void SmoothPitchTrack(IList<AnalysisFrame> frames)
    {
        int count = frames.Count;
        if (count < 3) return;
        var original = new double?[count];
        for (int i = 0; i < count; i++) original[i] = frames[i].PitchHz;

        for (int i = 0; i < count; i++)
        {
            if (original[i] is not double pitch) continue;
            var neighbours = new List<double>();
            for (int j = Math.Max(0, i - 2); j <= Math.Min(count - 1, i + 2); j++)
            {
                if (j != i && original[j] is double neighbour) neighbours.Add(neighbour);
            }
            if (neighbours.Count < 2) continue;
            neighbours.Sort();
            double median = neighbours[neighbours.Count / 2];
            double ratio = pitch / median;
            if (ratio is > 1.8 and < 2.2) pitch /= 2;
            else if (ratio is > 0.45 and < 0.56) pitch *= 2;
            frames[i].PitchHz = pitch;
        }

        var folded = new double?[count];
        for (int i = 0; i < count; i++) folded[i] = frames[i].PitchHz;
        for (int i = 0; i < count; i++)
        {
            if (folded[i] is null) continue;
            var window = new List<double>();
            for (int j = Math.Max(0, i - 1); j <= Math.Min(count - 1, i + 1); j++)
            {
                if (folded[j] is double value) window.Add(value);
            }
            if (window.Count == 3)
            {
                window.Sort();
                frames[i].PitchHz = window[1];
            }
        }
    }
}
