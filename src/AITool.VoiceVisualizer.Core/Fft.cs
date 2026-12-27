using System.Numerics;

namespace AITool.VoiceVisualizer.Core;

/// <summary>Iterative radix-2 FFT, used for autocorrelation-based pitch detection.</summary>
public static class Fft
{
    public static int NextPowerOfTwo(int value)
    {
        int result = 1;
        while (result < value) result <<= 1;
        return result;
    }

    /// <summary>In-place forward (inverse=false) or inverse FFT. Length must be a power of two.</summary>
    public static void Transform(Complex[] data, bool inverse)
    {
        int n = data.Length;
        if (n == 0 || (n & (n - 1)) != 0)
            throw new ArgumentException("FFT length must be a power of two.", nameof(data));

        // Bit-reversal permutation.
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }

        double direction = inverse ? 1 : -1;
        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = direction * 2 * Math.PI / length;
            var step = new Complex(Math.Cos(angle), Math.Sin(angle));
            int half = length >> 1;
            for (int start = 0; start < n; start += length)
            {
                var factor = Complex.One;
                for (int k = 0; k < half; k++)
                {
                    Complex even = data[start + k];
                    Complex odd = data[start + k + half] * factor;
                    data[start + k] = even + odd;
                    data[start + k + half] = even - odd;
                    factor *= step;
                }
            }
        }

        if (inverse)
        {
            for (int i = 0; i < n; i++) data[i] /= n;
        }
    }

    /// <summary>
    /// Autocorrelation r[tau] = sum_j x[j] * x[j+tau] for tau = 0..maxLag,
    /// computed through the FFT (Wiener-Khinchin).
    /// </summary>
    public static double[] Autocorrelation(ReadOnlySpan<float> samples, int maxLag)
    {
        int n = samples.Length;
        int size = NextPowerOfTwo(n + maxLag + 1);
        var spectrum = new Complex[size];
        for (int i = 0; i < n; i++) spectrum[i] = new Complex(samples[i], 0);
        Transform(spectrum, inverse: false);
        for (int i = 0; i < size; i++)
        {
            double magnitude = spectrum[i].Magnitude;
            spectrum[i] = new Complex(magnitude * magnitude, 0);
        }
        Transform(spectrum, inverse: true);

        var result = new double[maxLag + 1];
        for (int tau = 0; tau <= maxLag; tau++) result[tau] = spectrum[tau].Real;
        return result;
    }
}
