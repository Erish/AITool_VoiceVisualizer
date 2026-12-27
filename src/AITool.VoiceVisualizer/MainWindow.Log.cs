using AITool.VoiceVisualizer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NAudio.Wave;

namespace AITool.VoiceVisualizer;

/// <summary>
/// Bottom log panel. While the user vocalizes with a reference file loaded,
/// it periodically compares the live voice against the file (pitch, F1/F2/F3
/// medians) and logs how to adjust the voice to get closer to the file's
/// sound. The comparison itself lives in the core (VoiceComparison).
/// </summary>
public sealed partial class MainWindow
{
    private DateTime _lastAutoAdviceAt = DateTime.MinValue;
    private DateTime _lastAdviceLogAt = DateTime.MinValue;
    private string _lastAdviceSignature = "";

    private Border BuildLogPanel()
    {
        var stack = new StackPanel { Spacing = 6 };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new TextBlock
        {
            Text = "ログ / 発声アドバイス",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        _autoAdviceCheck = new CheckBox
        {
            Content = "自動アドバイス",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(_autoAdviceCheck,
            "ファイル読み込み済みで発声中、約3秒ごとに比較結果をログへ出力します");
        Grid.SetColumn(_autoAdviceCheck, 1);
        header.Children.Add(_autoAdviceCheck);

        var compareButton = new Button { Content = "今すぐ比較" };
        compareButton.Click += (_, _) => CompareAndLog(manual: true);
        Grid.SetColumn(compareButton, 2);
        header.Children.Add(compareButton);

        var clearButton = new Button { Content = "ログをクリア" };
        clearButton.Click += (_, _) => _logTextBox.Text = "";
        Grid.SetColumn(clearButton, 3);
        header.Children.Add(clearButton);
        stack.Children.Add(header);

        _logTextBox = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Height = 104,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(
            _logTextBox, ScrollBarVisibility.Auto);
        stack.Children.Add(_logTextBox);

        return ControlBorder(stack);
    }

    /// <summary>Appends a timestamped line to the log panel and scrolls to it.</summary>
    private void Log(string message)
    {
        if (_logTextBox is null) return;
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        string text = _logTextBox.Text;
        if (text.Length > 30000)
        {
            int cut = text.IndexOf('\n', text.Length / 2);
            if (cut >= 0) text = text[(cut + 1)..];
        }
        _logTextBox.Text = text.Length == 0 ? line : text + "\n" + line;
        _logTextBox.Select(_logTextBox.Text.Length, 0);
    }

    /// <summary>Called from the UI timer; logs advice while vocalizing.</summary>
    private void MaybeAutoAdvice()
    {
        if (_autoAdviceCheck?.IsChecked != true) return;
        if (_fileBuffer is null || !_capture.IsCapturing) return;
        DateTime now = DateTime.Now;
        if (now - _lastAutoAdviceAt < TimeSpan.FromSeconds(3)) return;
        _lastAutoAdviceAt = now;

        // Stay silent until there is enough voiced live audio to judge.
        List<AnalysisFrame> live = RecentLiveFrames();
        if (live.Count(f => f.PitchHz.HasValue) < 15) return;

        CompareAndLog(manual: false);
    }

    private void CompareAndLog(bool manual)
    {
        if (_fileBuffer is null)
        {
            if (manual)
                Log("比較するには、まず比較用の音声ファイルを読み込んでください。");
            return;
        }

        (List<AnalysisFrame> reference, string referenceLabel) = ReferenceFrames();
        List<AnalysisFrame> live = RecentLiveFrames();
        ComparisonReport report = VoiceComparison.Compare(reference, live);

        if (!manual)
        {
            if (report.Score is null) return;
            // Avoid repeating the same advice every few seconds; re-log it
            // when the direction changes or after a longer interval.
            if (report.Signature == _lastAdviceSignature &&
                DateTime.Now - _lastAdviceLogAt < TimeSpan.FromSeconds(15))
                return;
        }

        _lastAdviceSignature = report.Signature;
        _lastAdviceLogAt = DateTime.Now;
        Log($"比較（{referenceLabel} vs ライブ直近）: {report.Summary}");
        foreach (string advice in report.Advice)
            Log($"　・{advice}");
    }

    /// <summary>
    /// Reference frames: around the playback position while the file is
    /// playing (so a phrase can be matched moment by moment), otherwise the
    /// whole file.
    /// </summary>
    private (List<AnalysisFrame>, string) ReferenceFrames()
    {
        if (_waveOut?.PlaybackState == PlaybackState.Playing &&
            _playbackProvider is not null)
        {
            double position = _playbackProvider.PositionSeconds;
            List<AnalysisFrame> around = _fileFrames
                .Where(f => Math.Abs(f.TimeSeconds - position) <= 0.75)
                .ToList();
            if (around.Count(f => f.PitchHz.HasValue) >=
                VoiceComparison.MinimumVoicedFrames)
                return (around, $"ファイル再生位置 {VoicePanel.FormatTime(position)} 付近");
        }
        return (_fileFrames, "ファイル全体の中央値");
    }

    /// <summary>Live frames from the last few seconds of input.</summary>
    private List<AnalysisFrame> RecentLiveFrames()
    {
        lock (_liveLock)
        {
            if (_liveFrames.Count == 0) return new List<AnalysisFrame>();
            double last = _liveFrames[^1].TimeSeconds;
            return _liveFrames.Where(f => f.TimeSeconds >= last - 3).ToList();
        }
    }
}
