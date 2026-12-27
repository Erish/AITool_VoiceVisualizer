namespace AITool.VoiceVisualizer.Core;

/// <summary>Settings shared by the live input and the loaded-file analysis.</summary>
public sealed class AnalysisOptions
{
    public double MinPitchHz { get; set; } = 50;
    public double MaxPitchHz { get; set; } = 1000;
    /// <summary>Formants above this frequency are not reported.</summary>
    public double MaxFormantHz { get; set; } = 5500;
    public int FormantCount { get; set; } = 4;
    /// <summary>Frames quieter than this RMS level are treated as silence.</summary>
    public double SilenceRms { get; set; } = 0.0025;
    /// <summary>Minimum NSDF peak height (0..1) for a frame to count as voiced.</summary>
    public double VoicedClarityThreshold { get; set; } = 0.72;

    public AnalysisOptions Clone() => (AnalysisOptions)MemberwiseClone();

    public void Validate()
    {
        MinPitchHz = Math.Clamp(MinPitchHz, 30, 400);
        MaxPitchHz = Math.Clamp(MaxPitchHz, MinPitchHz + 50, 2000);
        MaxFormantHz = Math.Clamp(MaxFormantHz, 2000, 7500);
        FormantCount = Math.Clamp(FormantCount, 1, 6);
        SilenceRms = Math.Clamp(SilenceRms, 0.0001, 0.1);
        VoicedClarityThreshold = Math.Clamp(VoicedClarityThreshold, 0.3, 0.98);
    }
}

/// <summary>One vocal-tract resonance found by LPC analysis.</summary>
public sealed record Formant(double FrequencyHz, double BandwidthHz);

/// <summary>Analysis result for one short slice of audio.</summary>
public sealed class AnalysisFrame
{
    public double TimeSeconds { get; set; }
    public double Rms { get; set; }
    public double Peak { get; set; }
    /// <summary>Minimum / maximum sample in this frame's hop, for the waveform strip.</summary>
    public float MinSample { get; set; }
    public float MaxSample { get; set; }
    /// <summary>Fundamental frequency, or null when the frame is unvoiced / silent.</summary>
    public double? PitchHz { get; set; }
    /// <summary>NSDF peak height of the pitch candidate, 0..1.</summary>
    public double PitchClarity { get; set; }
    public IReadOnlyList<Formant> Formants { get; set; } = Array.Empty<Formant>();

    public bool IsVoiced => PitchHz.HasValue;
    public double RmsDb => Rms <= 1e-9 ? -120 : 20 * Math.Log10(Rms);
}

/// <summary>Decoded mono audio.</summary>
public sealed class AudioBuffer
{
    public AudioBuffer(float[] samples, int sampleRate, int sourceChannels = 1)
    {
        Samples = samples;
        SampleRate = sampleRate;
        SourceChannels = sourceChannels;
    }

    public float[] Samples { get; }
    public int SampleRate { get; }
    public int SourceChannels { get; }
    public double DurationSeconds => SampleRate <= 0 ? 0 : (double)Samples.Length / SampleRate;
}

/// <summary>Musical note name for a frequency, e.g. 440 Hz -&gt; "A4".</summary>
public static class NoteName
{
    private static readonly string[] Names =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    public static string FromFrequency(double hz)
    {
        if (hz <= 0 || double.IsNaN(hz)) return "-";
        double midi = 69 + 12 * Math.Log2(hz / 440.0);
        int rounded = (int)Math.Round(midi);
        int cents = (int)Math.Round((midi - rounded) * 100);
        string name = Names[((rounded % 12) + 12) % 12];
        int octave = rounded / 12 - 1;
        string sign = cents > 0 ? "+" : "";
        return cents == 0 ? $"{name}{octave}" : $"{name}{octave} {sign}{cents}¢";
    }
}
