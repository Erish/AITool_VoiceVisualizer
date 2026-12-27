using AITool.VoiceVisualizer.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AITool.VoiceVisualizer;

/// <summary>One WASAPI capture endpoint the user can pick.</summary>
public sealed record CaptureDeviceInfo(string Id, string Name, bool IsDefault)
{
    public override string ToString() => IsDefault ? $"{Name}（既定）" : Name;
}

/// <summary>
/// Live capture from a chosen WASAPI input device. Samples are converted to
/// mono float and handed to the callback on the capture thread.
/// </summary>
public sealed class LiveCapture : IDisposable
{
    private WasapiCapture? _capture;
    private MMDevice? _device;

    public bool IsCapturing => _capture is not null;
    public int SampleRate { get; private set; }
    public string FormatDescription { get; private set; } = "";

    /// <summary>Raised on the capture thread with mono float samples.</summary>
    public event Action<float[]>? SamplesAvailable;
    /// <summary>Raised when capture stops, with an error message if it failed.</summary>
    public event Action<string?>? Stopped;

    public static List<CaptureDeviceInfo> ListDevices()
    {
        var devices = new List<CaptureDeviceInfo>();
        using var enumerator = new MMDeviceEnumerator();
        string? defaultId = null;
        try
        {
            using MMDevice defaultDevice =
                enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            defaultId = defaultDevice.ID;
        }
        catch
        {
            // No default capture device; the list may still have entries.
        }

        foreach (MMDevice device in
                 enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
            {
                devices.Add(new CaptureDeviceInfo(
                    device.ID, device.FriendlyName, device.ID == defaultId));
            }
        }

        devices.Sort((a, b) => b.IsDefault.CompareTo(a.IsDefault));
        return devices;
    }

    public void Start(string deviceId)
    {
        Stop();
        using var enumerator = new MMDeviceEnumerator();
        _device = enumerator.GetDevice(deviceId);
        _capture = new WasapiCapture(_device)
        {
            ShareMode = AudioClientShareMode.Shared,
        };
        SampleRate = _capture.WaveFormat.SampleRate;
        FormatDescription =
            $"{_capture.WaveFormat.SampleRate} Hz / {_capture.WaveFormat.Channels}ch / " +
            $"{_capture.WaveFormat.BitsPerSample}bit {_capture.WaveFormat.Encoding}";
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
        _capture.StartRecording();
    }

    public void Stop()
    {
        if (_capture is null) return;
        WasapiCapture capture = _capture;
        _capture = null;
        capture.DataAvailable -= OnDataAvailable;
        capture.RecordingStopped -= OnRecordingStopped;
        try { capture.StopRecording(); } catch { }
        capture.Dispose();
        _device?.Dispose();
        _device = null;
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        Stopped?.Invoke(e.Exception?.Message);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_capture is null || e.BytesRecorded == 0) return;
        float[] mono = ConvertToMono(e.Buffer, e.BytesRecorded, _capture.WaveFormat);
        if (mono.Length > 0) SamplesAvailable?.Invoke(mono);
    }

    internal static float[] ConvertToMono(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        int channels = Math.Max(1, format.Channels);
        int bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample <= 0) return Array.Empty<float>();
        int frameCount = bytesRecorded / (bytesPerSample * channels);
        var mono = new float[frameCount];
        for (int frame = 0; frame < frameCount; frame++)
        {
            double sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                int position = (frame * channels + channel) * bytesPerSample;
                sum += format.Encoding == WaveFormatEncoding.IeeeFloat
                    ? BitConverter.ToSingle(buffer, position)
                    : format.BitsPerSample switch
                    {
                        16 => BitConverter.ToInt16(buffer, position) / 32768.0,
                        24 => (buffer[position] | buffer[position + 1] << 8 |
                               (sbyte)buffer[position + 2] << 16) / 8388608.0,
                        32 => BitConverter.ToInt32(buffer, position) / 2147483648.0,
                        _ => 0,
                    };
            }
            mono[frame] = (float)(sum / channels);
        }
        return mono;
    }

    public void Dispose() => Stop();
}

/// <summary>Decodes an audio file (or the audio track of an MP4/M4V
/// video file) to mono float samples.</summary>
public static class AudioFileLoader
{
    public static readonly string[] SupportedExtensions =
        { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".aiff", ".aif", ".ogg",
          ".mp4", ".m4v", ".webm" };

    public static AudioBuffer Load(string path)
    {
        // WAV goes through the core reader first: it handles float and
        // 24-bit files Media Foundation sometimes refuses.
        if (string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return WavFile.Read(path);
            }
            catch (InvalidDataException)
            {
                // Compressed WAV (e.g. ADPCM) falls through to Media Foundation.
            }
        }

        using var reader = new MediaFoundationReader(path);
        ISampleProvider provider = reader.ToSampleProvider();
        int channels = provider.WaveFormat.Channels;
        int sampleRate = provider.WaveFormat.SampleRate;
        var samples = new List<float>();
        var chunk = new float[sampleRate * channels];
        int read;
        while ((read = provider.Read(chunk, 0, chunk.Length)) > 0)
        {
            int frames = read / channels;
            for (int frame = 0; frame < frames; frame++)
            {
                double sum = 0;
                for (int channel = 0; channel < channels; channel++)
                    sum += chunk[frame * channels + channel];
                samples.Add((float)(sum / channels));
            }
        }

        if (samples.Count == 0)
            throw new InvalidDataException("音声データを読み取れませんでした。");
        return new AudioBuffer(samples.ToArray(), sampleRate, channels);
    }
}

/// <summary>
/// Plays back the decoded mono buffer with seek support. Samples are
/// handed to the output device as 16-bit PCM: feeding WaveOut an IEEE
/// float format makes NAudio route through an ACM conversion that fails
/// with "Source array type cannot be assigned to destination array type"
/// on some systems.
/// </summary>
public sealed class MonoSampleProvider : IWaveProvider
{
    private readonly float[] _samples;
    private readonly int _sampleRate;
    private int _position;

    public MonoSampleProvider(AudioBuffer buffer)
    {
        _samples = buffer.Samples;
        _sampleRate = buffer.SampleRate;
        WaveFormat = new WaveFormat(buffer.SampleRate, 16, 1);
    }

    public WaveFormat WaveFormat { get; }
    public double PositionSeconds =>
        _sampleRate <= 0 ? 0 : (double)_position / _sampleRate;
    public double DurationSeconds =>
        _sampleRate <= 0 ? 0 : (double)_samples.Length / _sampleRate;
    public bool AtEnd => _position >= _samples.Length;

    public void Seek(double seconds)
    {
        _position = Math.Clamp(
            (int)(seconds * _sampleRate), 0, _samples.Length);
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int frames = Math.Min(count / 2, _samples.Length - _position);
        if (frames <= 0) return 0;
        for (int i = 0; i < frames; i++)
        {
            short value = (short)Math.Clamp(
                Math.Round(_samples[_position + i] * 32767),
                short.MinValue, short.MaxValue);
            buffer[offset + i * 2] = (byte)(value & 0xFF);
            buffer[offset + i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }
        _position += frames;
        return frames * 2;
    }
}
