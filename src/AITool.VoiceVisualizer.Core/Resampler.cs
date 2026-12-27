namespace AITool.VoiceVisualizer.Core;

/// <summary>
/// Windowed-sinc resampler with an anti-aliasing low-pass. Kernels are cached
/// per fractional phase so whole-file conversion stays a multiply-add loop.
/// Analysis runs at 16 kHz, so 44.1/48 kHz inputs pass through here once.
/// </summary>
public static class Resampler
{
    public static float[] Resample(ReadOnlySpan<float> samples, int inputRate, int outputRate)
    {
        if (inputRate <= 0 || outputRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(inputRate), "Sample rates must be positive.");
        if (samples.Length == 0) return Array.Empty<float>();
        if (inputRate == outputRate) return samples.ToArray();

        double ratio = (double)outputRate / inputRate;
        int outputLength = Math.Max(1, (int)Math.Round(samples.Length * ratio));
        var output = new float[outputLength];

        double scale = Math.Min(1.0, ratio);
        double cutoff = 0.5 * scale * 0.92; // cycles per input sample
        int halfWidth = (int)Math.Ceiling(16 / scale);
        var kernelCache = new Dictionary<int, double[]>();

        for (int n = 0; n < outputLength; n++)
        {
            double center = n / ratio;
            int intCenter = (int)Math.Floor(center);
            int phase = (int)Math.Round((center - intCenter) * 1024);
            if (phase == 1024)
            {
                intCenter++;
                phase = 0;
            }

            if (!kernelCache.TryGetValue(phase, out double[]? kernel))
            {
                kernel = BuildKernel(phase / 1024.0, cutoff, halfWidth);
                kernelCache[phase] = kernel;
            }

            double sum = 0;
            int start = intCenter - halfWidth;
            for (int k = 0; k < kernel.Length; k++)
            {
                int index = start + k;
                if ((uint)index < (uint)samples.Length)
                    sum += samples[index] * kernel[k];
            }
            output[n] = (float)sum;
        }

        return output;
    }

    private static double[] BuildKernel(double fraction, double cutoff, int halfWidth)
    {
        var kernel = new double[halfWidth * 2 + 1];
        double total = 0;
        for (int k = 0; k < kernel.Length; k++)
        {
            double distance = k - halfWidth - fraction;
            double sinc = distance == 0
                ? 2 * cutoff
                : Math.Sin(2 * Math.PI * cutoff * distance) / (Math.PI * distance);
            // Blackman window over the kernel span.
            double t = (double)k / (kernel.Length - 1);
            double window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * t) + 0.08 * Math.Cos(4 * Math.PI * t);
            kernel[k] = sinc * window;
            total += kernel[k];
        }
        if (Math.Abs(total) > 1e-12)
        {
            for (int k = 0; k < kernel.Length; k++) kernel[k] /= total;
        }
        return kernel;
    }
}
