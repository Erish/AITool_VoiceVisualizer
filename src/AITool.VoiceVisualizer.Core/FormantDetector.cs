using System.Numerics;

namespace AITool.VoiceVisualizer.Core;

/// <summary>
/// Formant estimation by linear predictive coding: pre-emphasis, Hamming
/// window, Levinson-Durbin LPC, then the roots of the LPC polynomial
/// (Durand-Kerner). Each root pair inside the unit circle is a resonance;
/// its angle gives the formant frequency and its radius the bandwidth.
/// This is the same family of method Praat's Burg analysis belongs to.
/// </summary>
public static class FormantDetector
{
    public static IReadOnlyList<Formant> Detect(
        ReadOnlySpan<float> samples, int sampleRate, AnalysisOptions options)
    {
        int n = samples.Length;
        if (n < 128) return Array.Empty<Formant>();

        // Order: roughly two poles per expected formant plus spare poles for
        // spectral tilt, scaled to the analysis bandwidth.
        int order = Math.Clamp(2 + (int)Math.Round(2 * options.MaxFormantHz / 1000.0) + 4, 10, 20);

        // Pre-emphasis + Hamming window.
        var windowed = new double[n];
        double previous = samples[0];
        for (int i = 0; i < n; i++)
        {
            double emphasized = samples[i] - 0.97 * previous;
            previous = samples[i];
            double hamming = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (n - 1));
            windowed[i] = emphasized * hamming;
        }

        // Autocorrelation up to the LPC order.
        var r = new double[order + 1];
        for (int lag = 0; lag <= order; lag++)
        {
            double sum = 0;
            for (int i = 0; i + lag < n; i++) sum += windowed[i] * windowed[i + lag];
            r[lag] = sum;
        }
        if (r[0] <= 1e-12) return Array.Empty<Formant>();

        double[]? coefficients = LevinsonDurbin(r, order);
        if (coefficients is null) return Array.Empty<Formant>();

        // Polynomial z^order + a1 z^(order-1) + ... + a_order.
        var polynomial = new Complex[order + 1];
        polynomial[0] = Complex.One;
        for (int i = 1; i <= order; i++) polynomial[i] = new Complex(coefficients[i - 1], 0);

        Complex[] roots = FindRoots(polynomial);

        var candidates = new List<Formant>();
        foreach (Complex root in roots)
        {
            if (root.Imaginary <= 0.01) continue; // keep one of each conjugate pair
            double frequency = Math.Atan2(root.Imaginary, root.Real) * sampleRate / (2 * Math.PI);
            double magnitude = root.Magnitude;
            if (magnitude <= 0 || magnitude >= 1) continue;
            double bandwidth = -Math.Log(magnitude) * sampleRate / Math.PI;
            if (frequency < 90 || frequency > options.MaxFormantHz) continue;
            if (bandwidth < 10 || bandwidth > 550) continue;
            candidates.Add(new Formant(frequency, bandwidth));
        }

        candidates.Sort((x, y) => x.FrequencyHz.CompareTo(y.FrequencyHz));

        // Merge near-duplicates, keeping the narrower (more resonant) root.
        var merged = new List<Formant>();
        foreach (Formant candidate in candidates)
        {
            int last = merged.Count - 1;
            if (last >= 0 && candidate.FrequencyHz - merged[last].FrequencyHz < 90)
            {
                if (candidate.BandwidthHz < merged[last].BandwidthHz)
                    merged[last] = candidate;
            }
            else
            {
                merged.Add(candidate);
            }
        }

        if (merged.Count > options.FormantCount)
            merged.RemoveRange(options.FormantCount, merged.Count - options.FormantCount);
        return merged;
    }

    /// <summary>Solves the Yule-Walker equations; returns a1..a_order or null if unstable.</summary>
    private static double[]? LevinsonDurbin(double[] r, int order)
    {
        var a = new double[order];
        double error = r[0];
        for (int i = 0; i < order; i++)
        {
            double acc = r[i + 1];
            for (int j = 0; j < i; j++) acc += a[j] * r[i - j];
            double reflection = -acc / error;
            if (Math.Abs(reflection) >= 1) return null;

            var next = new double[order];
            Array.Copy(a, next, order);
            next[i] = reflection;
            for (int j = 0; j < i; j++)
                next[j] = a[j] + reflection * a[i - 1 - j];
            a = next;
            error *= 1 - reflection * reflection;
            if (error <= 0) return null;
        }
        return a;
    }

    /// <summary>Durand-Kerner root finding for a monic polynomial (descending coefficients).</summary>
    private static Complex[] FindRoots(Complex[] polynomial)
    {
        int degree = polynomial.Length - 1;
        var roots = new Complex[degree];
        for (int i = 0; i < degree; i++)
        {
            double angle = 2 * Math.PI * i / degree + 0.35;
            roots[i] = Complex.FromPolarCoordinates(0.92, angle);
        }

        for (int iteration = 0; iteration < 120; iteration++)
        {
            double maxDelta = 0;
            for (int i = 0; i < degree; i++)
            {
                Complex value = Evaluate(polynomial, roots[i]);
                Complex denominator = Complex.One;
                for (int j = 0; j < degree; j++)
                {
                    if (j == i) continue;
                    Complex difference = roots[i] - roots[j];
                    if (difference.Magnitude < 1e-14)
                        difference = new Complex(1e-7, 1e-7);
                    denominator *= difference;
                }
                Complex delta = value / denominator;
                roots[i] -= delta;
                maxDelta = Math.Max(maxDelta, delta.Magnitude);
            }
            if (maxDelta < 1e-9) break;
        }
        return roots;
    }

    private static Complex Evaluate(Complex[] polynomial, Complex x)
    {
        Complex result = polynomial[0];
        for (int i = 1; i < polynomial.Length; i++)
            result = result * x + polynomial[i];
        return result;
    }
}
