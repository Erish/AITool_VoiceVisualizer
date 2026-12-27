using AITool.VoiceVisualizer.Core;
using Microsoft.UI.Xaml.Controls;

namespace AITool.VoiceVisualizer;

public sealed partial class MainWindow
{
    private readonly LiveCapture _capture = new();
    private bool _captureWired;
    private bool _deviceComboWired;

    private readonly object _liveLock = new();
    private readonly List<AnalysisFrame> _liveFrames = new();
    private readonly List<float> _liveSamples = new();
    private long _liveTotalSamples;
    private long _samplesSinceAnalysis;
    private int _liveSampleRate;
    private bool _liveDirty;

    private void RefreshDevices()
    {
        string? selectedId = (_deviceCombo.SelectedItem as CaptureDeviceInfo)?.Id;
        try
        {
            List<CaptureDeviceInfo> devices = LiveCapture.ListDevices();
            _deviceCombo.Items.Clear();
            foreach (CaptureDeviceInfo device in devices)
                _deviceCombo.Items.Add(device);

            int index = devices.FindIndex(d => d.Id == selectedId);
            if (index < 0) index = devices.FindIndex(d => d.IsDefault);
            if (index < 0 && devices.Count > 0) index = 0;
            _deviceCombo.SelectedIndex = index;

            if (devices.Count == 0)
                SetStatus("オーディオ入力デバイスが見つかりません。マイクを接続して「更新」を押してください。", isError: true);
        }
        catch (Exception ex)
        {
            SetStatus($"入力デバイス一覧の取得に失敗しました: {ex.Message}", isError: true);
        }

        if (!_deviceComboWired)
        {
            _deviceComboWired = true;
            _deviceCombo.SelectionChanged += (_, _) =>
            {
                if (_capture.IsCapturing)
                {
                    StopCapture();
                    SetStatus("デバイスが変更されたため入力を停止しました。「開始」で再開できます。");
                }
            };
        }
    }

    private void ToggleCapture()
    {
        if (_capture.IsCapturing)
        {
            StopCapture();
            SetStatus("ライブ入力を停止しました。");
            return;
        }

        if (_deviceCombo.SelectedItem is not CaptureDeviceInfo device)
        {
            SetStatus("入力デバイスを選択してください。", isError: true);
            return;
        }

        try
        {
            WireCapture();
            ClearLiveHistory();
            _capture.Start(device.Id);
            _liveSampleRate = _capture.SampleRate;
            _startStopButton.Content = IconContent("\uE71A", "停止");
            _liveStatusText.Text = "入力中";
            _livePanel.SetSubtitle($"{device.Name} / {_capture.FormatDescription}");
            Log($"ライブ入力を開始しました: {device.Name}（{_capture.FormatDescription}）");
            SetStatus($"「{device.Name}」から入力中です。声を出すとピッチとフォルマントが表示されます。" +
                      "反応がない場合はWindowsのマイクのプライバシー設定を確認してください。");
        }
        catch (Exception ex)
        {
            StopCapture();
            SetStatus($"入力の開始に失敗しました: {ex.Message}", isError: true);
        }
    }

    private void WireCapture()
    {
        if (_captureWired) return;
        _captureWired = true;
        _capture.SamplesAvailable += OnLiveSamples;
        _capture.Stopped += error =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (error is not null)
                {
                    StopCapture();
                    SetStatus($"入力が停止しました: {error}", isError: true);
                }
            });
        };
    }

    private void StopCapture()
    {
        _capture.Stop();
        if (_startStopButton is not null)
            _startStopButton.Content = IconContent("\uE768", "開始");
        if (_liveStatusText is not null) _liveStatusText.Text = "停止中";
        if (_levelBar is not null) _levelBar.Value = 0;
    }

    private void ClearLiveHistory()
    {
        lock (_liveLock)
        {
            _liveFrames.Clear();
            _liveSamples.Clear();
            _liveTotalSamples = 0;
            _samplesSinceAnalysis = 0;
            _liveDirty = true;
        }
        _livePanel?.SetCurrentFrame(null);
        UpdateLivePanel(force: true);
    }

    /// <summary>Runs on the WASAPI capture thread.</summary>
    private void OnLiveSamples(float[] mono)
    {
        int sampleRate = _liveSampleRate;
        if (sampleRate <= 0) return;

        int windowSamples = (int)(sampleRate * 0.128);
        int hopSamples = Math.Max(1, (int)(sampleRate * 0.02));
        float[]? window = null;
        float[]? hopTail = null;
        double frameTime = 0;

        lock (_liveLock)
        {
            _liveSamples.AddRange(mono);
            _liveTotalSamples += mono.Length;
            _samplesSinceAnalysis += mono.Length;

            // Keep only what the next analysis window needs.
            int keep = windowSamples + hopSamples * 2;
            if (_liveSamples.Count > keep)
                _liveSamples.RemoveRange(0, _liveSamples.Count - keep);

            if (_samplesSinceAnalysis >= hopSamples && _liveSamples.Count >= windowSamples)
            {
                _samplesSinceAnalysis = 0;
                window = _liveSamples
                    .GetRange(_liveSamples.Count - windowSamples, windowSamples)
                    .ToArray();
                int tailCount = Math.Min(hopSamples, _liveSamples.Count);
                hopTail = _liveSamples
                    .GetRange(_liveSamples.Count - tailCount, tailCount)
                    .ToArray();
                frameTime = (double)_liveTotalSamples / sampleRate;
            }
        }

        if (window is null || hopTail is null) return;

        AnalysisOptions options = _options.Clone();
        AnalysisFrame frame = VoiceAnalyzer.AnalyzeFrame(window, sampleRate, frameTime, options);
        // Waveform bucket from just the newest hop, not the whole window.
        frame.MinSample = hopTail.Min();
        frame.MaxSample = hopTail.Max();
        frame.Peak = Math.Max(Math.Abs(frame.MinSample), Math.Abs(frame.MaxSample));

        lock (_liveLock)
        {
            _liveFrames.Add(frame);
            double cutoff = frameTime - 65;
            int remove = _liveFrames.FindIndex(f => f.TimeSeconds >= cutoff);
            if (remove > 0) _liveFrames.RemoveRange(0, remove);
            _liveDirty = true;
        }
    }

    private void UpdateLivePanel(bool force = false)
    {
        if (_livePanel is null) return;
        List<AnalysisFrame> snapshot;
        lock (_liveLock)
        {
            if (!_liveDirty && !force) return;
            _liveDirty = false;
            snapshot = new List<AnalysisFrame>(_liveFrames);
        }

        double windowSeconds = LiveWindowSeconds;
        double end = snapshot.Count > 0
            ? Math.Max(snapshot[^1].TimeSeconds, windowSeconds)
            : windowSeconds;
        _livePanel.SetData(snapshot, end - windowSeconds, end);
        AnalysisFrame? last = snapshot.Count > 0 ? snapshot[^1] : null;
        _livePanel.SetCurrentFrame(last);
        if (_capture.IsCapturing && last is not null)
            _levelBar.Value = Math.Clamp((last.RmsDb + 60) / 60, 0, 1);
    }
}
