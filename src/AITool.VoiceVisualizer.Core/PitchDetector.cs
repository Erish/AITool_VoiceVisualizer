namespace AITool.VoiceVisualizer.Core;

/// <summary>
/// McLeod Pitch Method: normalized square difference function (NSDF) from the
/// FFT autocorrelation, then the first key maximum reaching 90% of the
/// highest peak, refined by parabolic interpolation.
/// </summary>
public static class PitchDetector
{
    public readonly record struct Result(double? PitchHz, double Clarity);

    public static Result Detect(ReadOnlySpan<float> samples, int sampleRate, AnalysisOptions options)
    {
        int n = samples.Length;
        int tauMin = Math.Max(2, (int)Math.Floor(sampleRate / options.MaxPitchHz));
        int tauMax = Math.Min(n / 2, (int)Math.Ceiling(sampleRate / options.MinPitchHz));
        if (n < 256 || tauMax <= tauMin) return new Result(null, 0);

        // Remove DC so a constant offset cannot fake periodicity.
        double mean = 0;
        for (int i = 0; i < n; i++) mean += samples[i];
        mean /= n;
        var window = new float[n];
        double energy = 0;
        for (int i = 0; i < n; i++)
        {
            window[i] = (float)(samples[i] - mean);
            energy += (double)window[i] * window[i];
        }
        if (energy <= 1e-12) return new Result(null, 0);

        double[] autocorrelation = Fft.Autocorrelation(window, tauMax + 1);

        // Prefix energy for the NSDF normalizer m(tau).
        var prefix = new double[n + 1];
        for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + (double)window[i] * window[i];

        var nsdf = new double[tauMax + 2];
        for (int tau = 0; tau <= tauMax + 1 && tau < n; tau++)
        {
            double m = (prefix[n - tau] - prefix[0]) + (prefix[n] - prefix[tau]);
            nsdf[tau] = m > 1e-12 ? 2 * autocorrelation[tau] / m : 0;
        }

        // Local maxima of the NSDF inside the pitch range.
        double highest = 0;
        for (int tau = tauMin; tau <= tauMax; tau++)
        {
            if (nsdf[tau] > 0 && nsdf[tau] >= nsdf[tau - 1] && nsdf[tau] >= nsdf[tau + 1])
                highest = Math.Max(highest, nsdf[tau]);
        }
        if (highest <= 0) return new Result(null, 0);

        double threshold = 0.9 * highest;
        int bestTau = -1;
        for (int tau = tauMin; tau <= tauMax; tau++)
        {
            if (nsdf[tau] >= threshold && nsdf[tau] >= nsdf[tau - 1] && nsdf[tau] >= nsdf[tau + 1])
            {
                bestTau = tau;
                break;
            }
        }
        if (bestTau < 0) return new Result(null, Math.Clamp(highest, 0, 1));

        double clarity = Math.Clamp(nsdf[bestTau], 0, 1);
        if (clarity < options.VoicedClarityThreshold)
            return new Result(null, clarity);

        // Parabolic interpolation for sub-sample period accuracy.
        double shift = 0;
        double a = nsdf[bestTau - 1], b = nsdf[bestTau], c = nsdf[bestTau + 1];
        double denominator = a - 2 * b + c;
        if (Math.Abs(denominator) > 1e-12)
            shift = Math.Clamp(0.5 * (a - c) / denominator, -1, 1);

        double pitch = sampleRate / (bestTau + shift);
        if (pitch < options.MinPitchHz * 0.9 || pitch > options.MaxPitchHz * 1.1)
            return new Result(null, clarity);
        return new Result(pitch, clarity);
    }
}
