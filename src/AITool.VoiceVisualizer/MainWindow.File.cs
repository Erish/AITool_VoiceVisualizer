using AITool.VoiceVisualizer.Core;
using Microsoft.UI.Xaml.Controls;
using NAudio.Wave;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace AITool.VoiceVisualizer;

public sealed partial class MainWindow
{
    private AudioBuffer? _fileBuffer;
    private List<AnalysisFrame> _fileFrames = new();
    private string? _filePath;
    private WaveOutEvent? _waveOut;
    private MonoSampleProvider? _playbackProvider;
    private bool _updatingSlider;
    private int _fileAnalysisVersion;
    private CancellationTokenSource? _youtubeDownloadCts;
    private VideoWindow? _videoWindow;
    private string? _videoPath;
    private string _videoTitle = "";

    private async Task PickAndLoadFileAsync()
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
        };
        foreach (string extension in AudioFileLoader.SupportedExtensions)
            picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
            await LoadFileAsync(file.Path);
    }

    private async Task LoadFileAsync(string path, string? videoPath = null)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (!AudioFileLoader.SupportedExtensions.Contains(extension))
        {
            SetStatus($"未対応のファイル形式です: {extension}（WAV / MP3 / M4A / MP4動画 / FLAC などに対応）",
                isError: true);
            return;
        }

        int version = ++_fileAnalysisVersion;
        StopPlayback();
        _openFileButton.IsEnabled = false;
        _playButton.IsEnabled = false;
        _csvButton.IsEnabled = false;
        _fileNameText.Text = Path.GetFileName(path);
        SetStatus($"「{Path.GetFileName(path)}」を読み込んで解析中です…");
        AnalysisOptions options = _options.Clone();

        try
        {
            (AudioBuffer buffer, List<AnalysisFrame> frames) = await Task.Run(() =>
            {
                AudioBuffer decoded = AudioFileLoader.Load(path);
                List<AnalysisFrame> analyzed = VoiceAnalyzer.AnalyzeBuffer(decoded, options);
                return (decoded, analyzed);
            });
            if (version != _fileAnalysisVersion) return;

            _fileBuffer = buffer;
            _fileFrames = frames;
            _filePath = path;
            _playbackProvider = null;

            _filePanel.SetSubtitle(
                $"{Path.GetFileName(path)} / {buffer.SampleRate} Hz / {buffer.SourceChannels}ch");
            _updatingSlider = true;
            _positionSlider.Maximum = Math.Max(0.1, buffer.DurationSeconds);
            _positionSlider.Value = 0;
            _positionSlider.IsEnabled = true;
            _updatingSlider = false;
            _playButton.IsEnabled = true;
            _playButton.Content = IconContent("\uE768", "再生");
            _csvButton.IsEnabled = true;
            _videoPath = videoPath ??
                (extension is ".mp4" or ".m4v" ? path : null);
            _videoTitle = Path.GetFileNameWithoutExtension(path);
            _videoButton.IsEnabled = _videoPath is not null;
            if (_videoPath is null)
            {
                _videoWindow?.Close();
            }
            else if (_videoWindow is not null &&
                     _videoWindow.CurrentPath != _videoPath)
            {
                _videoWindow.SetSource(_videoPath);
                _videoWindow.Title = _videoTitle;
            }
            UpdateFilePanel(0);

            int voiced = frames.Count(f => f.PitchHz.HasValue);
            string median = voiced > 0
                ? $"、ピッチ中央値 {MedianPitch(frames):F0} Hz"
                : "";
            Log($"ファイルを読み込みました: {Path.GetFileName(path)}" +
                $"（{VoicePanel.FormatTime(buffer.DurationSeconds)}、有声フレーム {voiced}/{frames.Count}" +
                (voiced > 0 ? $"、ピッチ中央値 {MedianPitch(frames):F0} Hz" : "") + "）");
            SetStatus($"解析完了: {Path.GetFileName(path)}（{VoicePanel.FormatTime(buffer.DurationSeconds)}、" +
                      $"有声フレーム {voiced}/{frames.Count}{median}）。" +
                      "再生するとライブ入力と同じ表示幅でスクロールし、並べて比較できます。");
        }
        catch (Exception ex)
        {
            if (version == _fileAnalysisVersion)
                SetStatus($"ファイルの読み込みに失敗しました: {ex.Message}", isError: true);
        }
        finally
        {
            if (version == _fileAnalysisVersion)
                _openFileButton.IsEnabled = true;
        }
    }

    private static double MedianPitch(List<AnalysisFrame> frames)
    {
        double[] pitches = frames
            .Where(f => f.PitchHz.HasValue)
            .Select(f => f.PitchHz!.Value)
            .OrderBy(p => p)
            .ToArray();
        return pitches.Length == 0 ? 0 : pitches[pitches.Length / 2];
    }

    /// <summary>Re-runs the file analysis after pitch/formant settings change.</summary>
    private void ReanalyzeFileIfLoaded()
    {
        if (_fileBuffer is null) return;
        AudioBuffer buffer = _fileBuffer;
        AnalysisOptions options = _options.Clone();
        int version = ++_fileAnalysisVersion;
        SetStatus("設定変更に合わせてファイルを再解析中です…");
        _ = Task.Run(() => VoiceAnalyzer.AnalyzeBuffer(buffer, options))
            .ContinueWith(task =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (version != _fileAnalysisVersion || task.IsFaulted) return;
                    _fileFrames = task.Result;
                    UpdateFilePanel(_playbackProvider?.PositionSeconds ?? 0);
                    SetStatus("再解析が完了しました。");
                });
            }, TaskScheduler.Default);
    }

    /// <summary>
    /// Shows the file in the same scrolling window as the live panel
    /// (shared display-width setting): the window ends at the playback
    /// position once it passes the first window, so playback and seek-bar
    /// scrubbing scroll the pitch/formant tracks like live input.
    /// </summary>
    private void UpdateFilePanel(double cursorSeconds)
    {
        if (_fileBuffer is null) return;
        double duration = Math.Max(0.1, _fileBuffer.DurationSeconds);
        double position = Math.Clamp(cursorSeconds, 0, duration);
        double width = LiveWindowSeconds;
        double end = Math.Clamp(position, width, Math.Max(width, duration));
        _filePanel.SetData(_fileFrames, end - width, end, position);
        _filePanel.SetCurrentFrame(FrameAt(position));
        _positionText.Text =
            $"{VoicePanel.FormatTime(position)} / {VoicePanel.FormatTime(duration)}";
    }

    private AnalysisFrame? FrameAt(double seconds)
    {
        if (_fileFrames.Count == 0) return null;
        int low = 0, high = _fileFrames.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_fileFrames[middle].TimeSeconds < seconds) low = middle + 1;
            else high = middle;
        }
        return _fileFrames[low];
    }

    private MonoSampleProvider EnsurePlaybackProvider()
    {
        _playbackProvider ??= new MonoSampleProvider(_fileBuffer!);
        return _playbackProvider;
    }

    private void TogglePlayback()
    {
        if (_fileBuffer is null) return;
        try
        {
            if (_waveOut?.PlaybackState == PlaybackState.Playing)
            {
                _waveOut.Pause();
                _videoWindow?.Pause();
                _playButton.Content = IconContent("\uE768", "再生");
                return;
            }

            MonoSampleProvider provider = EnsurePlaybackProvider();
            if (provider.AtEnd) provider.Seek(0);
            if (_waveOut is null)
            {
                _waveOut = new WaveOutEvent();
                _waveOut.Init(provider);
                _waveOut.PlaybackStopped += OnPlaybackStopped;
            }
            _waveOut.Play();
            _videoWindow?.PlayAt(provider.PositionSeconds);
            _playButton.Content = IconContent("\uE769", "一時停止");
        }
        catch (Exception ex)
        {
            SetStatus($"再生に失敗しました: {ex.Message}", isError: true);
            Log($"再生に失敗しました: {ex}");
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_playbackProvider is { AtEnd: true } && _loopCheck.IsChecked == true &&
                _waveOut is not null)
            {
                _playbackProvider.Seek(0);
                _waveOut.Play();
                _videoWindow?.PlayAt(0);
                return;
            }
            _videoWindow?.Pause();
            _playButton.Content = IconContent("\uE768", "再生");
            if (e.Exception is not null)
            {
                SetStatus($"再生が停止しました: {e.Exception.Message}", isError: true);
                Log($"再生が停止しました: {e.Exception}");
            }
        });
    }

    private void StopPlayback()
    {
        if (_waveOut is not null)
        {
            _waveOut.PlaybackStopped -= OnPlaybackStopped;
            try { _waveOut.Stop(); } catch { }
            _waveOut.Dispose();
            _waveOut = null;
        }
        _playbackProvider = null;
        if (_playButton is not null) _playButton.Content = IconContent("\uE768", "再生");
    }

    private void UpdatePlaybackUi()
    {
        if (_fileBuffer is null || _playbackProvider is null) return;
        if (_waveOut?.PlaybackState != PlaybackState.Playing) return;
        double position = _playbackProvider.PositionSeconds;
        _updatingSlider = true;
        _positionSlider.Value = Math.Min(position, _positionSlider.Maximum);
        _updatingSlider = false;
        UpdateFilePanel(position);
        if (_videoWindow is not null &&
            Math.Abs(_videoWindow.PositionSeconds - position) > 0.35)
            _videoWindow.Seek(position);
    }

    private void OnPositionSliderChanged(double value)
    {
        if (_updatingSlider || _fileBuffer is null) return;
        EnsurePlaybackProvider().Seek(value);
        _videoWindow?.Seek(value);
        UpdateFilePanel(value);
    }

    private async Task SaveCsvAsync()
    {
        if (_fileFrames.Count == 0) return;
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName =
                Path.GetFileNameWithoutExtension(_filePath ?? "voice") + "_pitch_formant",
        };
        picker.FileTypeChoices.Add("CSV", new List<string> { ".csv" });
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            await File.WriteAllTextAsync(file.Path, TrackCsv.ToCsv(_fileFrames));
            SetStatus($"解析結果をCSVに保存しました: {file.Path}");
        }
        catch (Exception ex)
        {
            SetStatus($"CSVの保存に失敗しました: {ex.Message}", isError: true);
        }
    }

    /// <summary>
    /// Downloads the audio of the YouTube URL in the text box and loads it
    /// like a local file. Clicking the button again cancels the download.
    /// </summary>
    private async Task LoadYouTubeAsync()
    {
        if (_youtubeDownloadCts is not null)
        {
            _youtubeDownloadCts.Cancel();
            return;
        }

        string url = _youtubeUrlBox.Text.Trim();
        if (url.Length == 0)
        {
            SetStatus("YouTubeのURLを入力してください。", isError: true);
            _youtubeUrlBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            return;
        }

        _youtubeDownloadCts = new CancellationTokenSource();
        _youtubeButton.Content = IconContent("\uE711", "キャンセル");
        _openFileButton.IsEnabled = false;
        SetStatus("YouTubeからダウンロード中です…");
        Log($"YouTube URLを読み込みます: {url}");
        var progress = new Progress<double>(value =>
            SetStatus($"YouTubeからダウンロード中です… {value:P0}"));

        try
        {
            YouTubeDownloadResult result = await YouTubeDownloader.DownloadAudioAsync(
                url, progress, _youtubeDownloadCts.Token, message => Log(message));
            Log($"YouTubeから取得しました: 「{result.Title}」/ {result.Author}" +
                (result.Duration is TimeSpan duration
                    ? $"（{VoicePanel.FormatTime(duration.TotalSeconds)}）"
                    : "") +
                (result.FromCache ? "（キャッシュ使用）" : ""));
            await LoadFileAsync(result.FilePath, result.VideoPath);
            if (result.VideoPath is not null)
                ShowVideoWindow();
            else
                Log("動画を取得できなかったため、動画ウインドウは表示されません。");
        }
        catch (OperationCanceledException)
        {
            SetStatus("YouTubeからのダウンロードをキャンセルしました。");
            Log("YouTubeからのダウンロードをキャンセルしました。");
        }
        catch (Exception ex)
        {
            SetStatus($"YouTubeからの読み込みに失敗しました: {ex.Message}" +
                      "（年齢制限・非公開・地域制限の動画は取得できない場合があります）",
                isError: true);
            Log($"YouTubeからの読み込みに失敗しました: {ex.Message}");
        }
        finally
        {
            _youtubeDownloadCts.Dispose();
            _youtubeDownloadCts = null;
            _youtubeButton.Content = IconContent("\uE896", "URLから読み込む");
            _openFileButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Opens (or brings to front) the popup video window for the loaded
    /// source and aligns it with the current playback position/state.
    /// </summary>
    private void ShowVideoWindow()
    {
        if (_videoPath is null) return;
        if (_videoWindow is null)
        {
            _videoWindow = new VideoWindow(_videoPath, _videoTitle);
            _videoWindow.Closed += (_, _) => _videoWindow = null;
        }
        else if (_videoWindow.CurrentPath != _videoPath)
        {
            _videoWindow.SetSource(_videoPath);
            _videoWindow.Title = _videoTitle;
        }
        _videoWindow.Activate();
        double position = _playbackProvider?.PositionSeconds
                          ?? _positionSlider.Value;
        if (_waveOut?.PlaybackState == PlaybackState.Playing)
            _videoWindow.PlayAt(position);
        else
            _videoWindow.Seek(position);
    }
}
