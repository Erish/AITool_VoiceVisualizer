using AITool.VoiceVisualizer.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.UI;

namespace AITool.VoiceVisualizer;

public sealed partial class MainWindow : Window
{
    private readonly AnalysisOptions _options = new();
    private bool _updatingSettings;
    private Grid _root = null!;
    private TextBlock _headerSubtitle = null!;
    private FontIcon _titleBarIcon = null!;
    private TextBlock _titleBarTitle = null!;
    private bool _urlBoxFocused;
    private readonly List<Border> _cardBorders = new();
    private bool _statusIsError;
    // Seeded from the app theme; updated on ActualThemeChanged. Reading
    // ActualTheme before the window is activated can recurse inside WinUI.
    private bool _isDark =
        Application.Current?.RequestedTheme == ApplicationTheme.Dark;

    private VoicePanel _livePanel = null!;
    private VoicePanel _filePanel = null!;
    private ComboBox _deviceCombo = null!;
    private Button _startStopButton = null!;
    private ProgressBar _levelBar = null!;
    private TextBlock _liveStatusText = null!;

    private Button _openFileButton = null!;
    private TextBlock _fileNameText = null!;
    private Button _playButton = null!;
    private CheckBox _loopCheck = null!;
    private Slider _positionSlider = null!;
    private TextBlock _positionText = null!;
    private Button _csvButton = null!;
    private TextBox _youtubeUrlBox = null!;
    private Button _youtubeButton = null!;

    private TextBox _logTextBox = null!;
    private CheckBox _autoAdviceCheck = null!;

    private NumberBox _minPitchBox = null!;
    private NumberBox _maxPitchBox = null!;
    private NumberBox _maxFormantBox = null!;
    private ComboBox _windowCombo = null!;
    private TextBlock _statusText = null!;

    private readonly DispatcherTimer _timer = new()
    {
        Interval = TimeSpan.FromMilliseconds(50),
    };

    public MainWindow()
    {
        Title = "AITool VoiceVisualizer";
        // Custom WinUI 3 title bar: content extends into it and the
        // acrylic backdrop shows through, caption buttons stay system-drawn.
        ExtendsContentIntoTitleBar = true;
        try { AppWindow.Resize(new SizeInt32(1400, 880)); } catch { }
        Content = BuildLayout();
        ApplyAppearance();
        Log("音声ファイルを読み込み、入力デバイスを開始して発声すると、" +
            "ファイルの音に近づけるための発声アドバイスをここに出力します。");
        RefreshDevices();
        _timer.Tick += (_, _) =>
        {
            if (_urlBoxFocused) return;
            UpdateLivePanel();
            UpdatePlaybackUi();
            MaybeAutoAdvice();
        };
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            StopCapture();
            StopPlayback();
        };
        StartupLog.Write("MainWindow layout built");
    }

    private UIElement BuildLayout()
    {
        var root = new Grid
        {
            Padding = new Thickness(12, 0, 12, 12),
            RowSpacing = 8,
            AllowDrop = true,
            // Transparent so the Desktop Acrylic backdrop shows through.
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _root = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // title bar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // controls
        root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });                  // panels
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // log
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // status

        root.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "音声・動画ファイルを開く";
        };
        root.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            if (items.FirstOrDefault() is StorageFile file)
                await LoadFileAsync(file.Path);
        };

        // Custom title bar (drag region): icon + app name, Fluent style.
        var titleBar = new Grid
        {
            Height = 48,
            Margin = new Thickness(-12, 0, -12, 0),
            Padding = new Thickness(16, 0, 148, 0),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        var titleBarContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleBarIcon = new FontIcon
        {
            Glyph = "\uE720", // Microphone
            FontSize = 18,
            Foreground = new SolidColorBrush(AccentColor),
        };
        titleBarContent.Children.Add(_titleBarIcon);
        _titleBarTitle = new TextBlock
        {
            Text = "AITool VoiceVisualizer",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBarContent.Children.Add(_titleBarTitle);
        titleBarContent.Children.Add(new TextBlock
        {
            Text = "v0.4.1",
            FontSize = 11,
            Foreground = new SolidColorBrush(SecondaryTextColor),
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleBar.Children.Add(titleBarContent);
        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);
        SetTitleBar(titleBar);

        // Header: description + shared analysis settings.
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _headerSubtitle = new TextBlock
        {
            Text = "オーディオ入力のピッチ・フォルマントをリアルタイム表示し、音声ファイルと並べて比較できます",
            FontSize = 12,
            Foreground = new SolidColorBrush(SecondaryTextColor),
        };
        titleStack.Children.Add(_headerSubtitle);
        header.Children.Add(titleStack);

        var settings = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _minPitchBox = MakeNumberBox("ピッチ下限 Hz", _options.MinPitchHz, 30, 400);
        _maxPitchBox = MakeNumberBox("ピッチ上限 Hz", _options.MaxPitchHz, 100, 2000);
        _maxFormantBox = MakeNumberBox("フォルマント上限 Hz", _options.MaxFormantHz, 2000, 7500);
        settings.Children.Add(_minPitchBox);
        settings.Children.Add(_maxPitchBox);
        settings.Children.Add(_maxFormantBox);

        var windowStack = new StackPanel { Spacing = 2 };
        windowStack.Children.Add(new TextBlock { Text = "ライブ表示幅", FontSize = 11 });
        _windowCombo = new ComboBox { Width = 92 };
        foreach (string label in new[] { "5秒", "10秒", "20秒", "30秒" })
            _windowCombo.Items.Add(label);
        _windowCombo.SelectedIndex = 1;
        _windowCombo.SelectionChanged += (_, _) => UpdateLivePanel(force: true);
        windowStack.Children.Add(_windowCombo);
        settings.Children.Add(windowStack);

        var showPitch = new CheckBox
        {
            Content = "ピッチ",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        showPitch.Checked += (_, _) => SetSeriesVisibility(pitch: true);
        showPitch.Unchecked += (_, _) => SetSeriesVisibility(pitch: false);
        settings.Children.Add(showPitch);

        var showFormants = new CheckBox
        {
            Content = "フォルマント",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        showFormants.Checked += (_, _) => SetSeriesVisibility(formants: true);
        showFormants.Unchecked += (_, _) => SetSeriesVisibility(formants: false);
        settings.Children.Add(showFormants);

        Grid.SetColumn(settings, 1);
        header.Children.Add(settings);
        Grid.SetRow(header, 1);
        root.Children.Add(header);

        // Controls row: live input (left) / file (right), matching the panels.
        var controls = new Grid { ColumnSpacing = 10 };
        controls.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        controls.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        controls.Children.Add(BuildLiveControls());
        Border fileControls = BuildFileControls();
        Grid.SetColumn(fileControls, 1);
        controls.Children.Add(fileControls);
        Grid.SetRow(controls, 2);
        root.Children.Add(controls);

        // Comparison panels.
        var panels = new Grid { ColumnSpacing = 10 };
        panels.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        panels.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        _livePanel = new VoicePanel(
            "ライブ入力",
            "入力デバイスを選んで「開始」を押すと、\nピッチとフォルマントがリアルタイム表示されます")
        {
            RelativeTimeAxis = true,
        };
        _filePanel = new VoicePanel(
            "ファイル",
            "音声ファイルを開くと（ドラッグ＆ドロップ可）、\n全体のピッチとフォルマントが表示されます");
        panels.Children.Add(_livePanel);
        Grid.SetColumn(_filePanel, 1);
        panels.Children.Add(_filePanel);
        Grid.SetRow(panels, 3);
        root.Children.Add(panels);

        Border logPanel = BuildLogPanel();
        Grid.SetRow(logPanel, 4);
        root.Children.Add(logPanel);

        _statusText = new TextBlock
        {
            Text = "入力デバイスを選んで開始するか、音声ファイルを開いてください。",
            FontSize = 12,
            Foreground = new SolidColorBrush(SecondaryTextColor),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(_statusText, 5);
        root.Children.Add(_statusText);

        ApplyOptionsToPanels();
        return root;
    }

    private Border BuildLiveControls()
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock
        {
            Text = "オーディオ入力デバイス",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });

        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _deviceCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "入力デバイスが見つかりません",
        };
        row.Children.Add(_deviceCombo);

        var refreshButton = new Button { Content = "更新" };
        refreshButton.Click += (_, _) => RefreshDevices();
        Grid.SetColumn(refreshButton, 1);
        row.Children.Add(refreshButton);

        _startStopButton = new Button { Content = "開始" };
        _startStopButton.Click += (_, _) => ToggleCapture();
        Grid.SetColumn(_startStopButton, 2);
        row.Children.Add(_startStopButton);

        var clearButton = new Button { Content = "クリア" };
        clearButton.Click += (_, _) => ClearLiveHistory();
        Grid.SetColumn(clearButton, 3);
        row.Children.Add(clearButton);
        stack.Children.Add(row);

        var levelRow = new Grid { ColumnSpacing = 8 };
        levelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        levelRow.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        levelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        levelRow.Children.Add(new TextBlock { Text = "入力レベル", FontSize = 11 });
        _levelBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_levelBar, 1);
        levelRow.Children.Add(_levelBar);
        _liveStatusText = new TextBlock
        {
            Text = "停止中",
            FontSize = 11,
            Foreground = new SolidColorBrush(SecondaryTextColor),
        };
        Grid.SetColumn(_liveStatusText, 2);
        levelRow.Children.Add(_liveStatusText);
        stack.Children.Add(levelRow);

        return ControlBorder(stack);
    }

    private Border BuildFileControls()
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock
        {
            Text = "音声ファイル（比較用）",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });

        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _openFileButton = new Button { Content = "ファイルを開く" };
        _openFileButton.Click += async (_, _) => await PickAndLoadFileAsync();
        row.Children.Add(_openFileButton);

        _fileNameText = new TextBlock
        {
            Text = "未選択（WAV / MP3 / M4A / MP4動画 / FLAC など）",
            FontSize = 12,
            Foreground = new SolidColorBrush(SecondaryTextColor),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(_fileNameText, 1);
        row.Children.Add(_fileNameText);

        _playButton = new Button { Content = "再生", IsEnabled = false };
        _playButton.Click += (_, _) => TogglePlayback();
        Grid.SetColumn(_playButton, 2);
        row.Children.Add(_playButton);

        _loopCheck = new CheckBox
        {
            Content = "ループ",
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_loopCheck, 3);
        row.Children.Add(_loopCheck);

        _csvButton = new Button { Content = "CSV保存", IsEnabled = false };
        _csvButton.Click += async (_, _) => await SaveCsvAsync();
        Grid.SetColumn(_csvButton, 4);
        row.Children.Add(_csvButton);
        stack.Children.Add(row);

        var urlRow = new Grid { ColumnSpacing = 6 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _youtubeUrlBox = new TextBox
        {
            PlaceholderText = "YouTubeのURLを貼り付け（https://www.youtube.com/watch?v=...）",
            IsReadOnly = false,
            IsEnabled = true,
            IsTabStop = true,
            MinHeight = 32,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _youtubeUrlBox.GotFocus += (_, _) =>
        {
            _urlBoxFocused = true;
            StartupLog.Write("YouTube URL box got focus");
        };
        _youtubeUrlBox.LostFocus += (_, _) => _urlBoxFocused = false;
        _youtubeUrlBox.Tapped += (_, _) =>
            _youtubeUrlBox.Focus(FocusState.Programmatic);
        _youtubeUrlBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await LoadYouTubeAsync();
            }
        };
        urlRow.Children.Add(_youtubeUrlBox);
        var pasteButton = new Button { Content = "貼り付け" };
        pasteButton.Click += async (_, _) =>
        {
            try
            {
                var content = Clipboard.GetContent();
                if (content.Contains(StandardDataFormats.Text))
                {
                    _youtubeUrlBox.Text = (await content.GetTextAsync()).Trim();
                    _youtubeUrlBox.Focus(FocusState.Programmatic);
                    _youtubeUrlBox.Select(_youtubeUrlBox.Text.Length, 0);
                }
                else
                {
                    SetStatus("クリップボードにテキストがありません。", isError: true);
                }
            }
            catch (Exception ex)
            {
                SetStatus($"貼り付けに失敗しました: {ex.Message}", isError: true);
            }
        };
        Grid.SetColumn(pasteButton, 1);
        urlRow.Children.Add(pasteButton);
        _youtubeButton = new Button { Content = "URLから読み込む" };
        _youtubeButton.Click += async (_, _) => await LoadYouTubeAsync();
        Grid.SetColumn(_youtubeButton, 2);
        urlRow.Children.Add(_youtubeButton);
        stack.Children.Add(urlRow);

        var positionRow = new Grid { ColumnSpacing = 8 };
        positionRow.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        positionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _positionSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            IsEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _positionSlider.ValueChanged += (_, e) => OnPositionSliderChanged(e.NewValue);
        positionRow.Children.Add(_positionSlider);
        _positionText = new TextBlock
        {
            Text = "0:00 / 0:00",
            FontSize = 11,
            Foreground = new SolidColorBrush(SecondaryTextColor),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_positionText, 1);
        positionRow.Children.Add(_positionText);
        stack.Children.Add(positionRow);

        return ControlBorder(stack);
    }

    private Border ControlBorder(UIElement child)
    {
        var border = new Border
        {
            Background = new SolidColorBrush(CardBackgroundColor),
            BorderBrush = new SolidColorBrush(CardStrokeColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Child = child,
        };
        _cardBorders.Add(border);
        return border;
    }

    // Fluent card colors, translucent so the acrylic backdrop tints them.
    private Color CardBackgroundColor => _isDark
        ? Color.FromArgb(150, 44, 44, 44)
        : Color.FromArgb(170, 255, 255, 255);
    private Color CardStrokeColor => _isDark
        ? Color.FromArgb(40, 255, 255, 255)
        : Color.FromArgb(35, 0, 0, 0);
    private Color AccentColor => _isDark
        ? Color.FromArgb(255, 76, 194, 255)
        : Color.FromArgb(255, 0, 103, 192);
    private Color SecondaryTextColor => _isDark
        ? Color.FromArgb(255, 197, 197, 197)
        : Color.FromArgb(255, 93, 93, 93);

    /// <summary>
    /// WinUI 3 appearance: follow the system light/dark theme live and put
    /// the Desktop Acrylic (frosted glass) backdrop behind the window,
    /// including a transparent title bar so it blends into the acrylic.
    /// </summary>
    private void ApplyAppearance()
    {
        _root.RequestedTheme = ElementTheme.Default; // system theme
        try
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
        catch
        {
            try { SystemBackdrop = new MicaBackdrop(); } catch { }
        }

        try
        {
            var titleBar = AppWindow.TitleBar;
            titleBar.PreferredHeightOption =
                Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
            titleBar.BackgroundColor = Colors.Transparent;
            titleBar.InactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
        catch { }

        _root.ActualThemeChanged += (_, _) =>
        {
            _isDark = _root.ActualTheme == ElementTheme.Dark;
            ApplyThemeColors();
        };
        ApplyThemeColors();
        StartupLog.Write($"Appearance applied dark={_isDark}");
    }

    private void ApplyThemeColors()
    {
        foreach (Border border in _cardBorders)
        {
            border.Background = new SolidColorBrush(CardBackgroundColor);
            border.BorderBrush = new SolidColorBrush(CardStrokeColor);
        }
        var secondary = new SolidColorBrush(SecondaryTextColor);
        if (_titleBarIcon is not null)
            _titleBarIcon.Foreground = new SolidColorBrush(AccentColor);
        if (_titleBarTitle is not null)
            _titleBarTitle.Foreground = new SolidColorBrush(
                _isDark ? Colors.White : Color.FromArgb(255, 27, 27, 27));
        if (_headerSubtitle is not null) _headerSubtitle.Foreground = secondary;
        if (_liveStatusText is not null) _liveStatusText.Foreground = secondary;
        if (_fileNameText is not null) _fileNameText.Foreground = secondary;
        if (_positionText is not null) _positionText.Foreground = secondary;
        if (_statusText is not null && !_statusIsError)
            _statusText.Foreground = secondary;
        _livePanel?.ApplyTheme(_isDark);
        _filePanel?.ApplyTheme(_isDark);

        try
        {
            Color foreground = _isDark ? Colors.White : Colors.Black;
            AppWindow.TitleBar.ForegroundColor = foreground;
            AppWindow.TitleBar.ButtonForegroundColor = foreground;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = SecondaryTextColor;
        }
        catch { }
    }

    private NumberBox MakeNumberBox(string label, double value, double minimum, double maximum)
    {
        var box = new NumberBox
        {
            Header = label,
            Value = value,
            Minimum = minimum,
            Maximum = maximum,
            Width = 118,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
        };
        box.ValueChanged += (_, _) => OnSettingsChanged();
        return box;
    }

    private void OnSettingsChanged()
    {
        if (_updatingSettings) return;
        if (double.IsNaN(_minPitchBox.Value) || double.IsNaN(_maxPitchBox.Value) ||
            double.IsNaN(_maxFormantBox.Value))
            return;
        _options.MinPitchHz = _minPitchBox.Value;
        _options.MaxPitchHz = _maxPitchBox.Value;
        _options.MaxFormantHz = _maxFormantBox.Value;
        _options.Validate();

        _updatingSettings = true;
        _minPitchBox.Value = _options.MinPitchHz;
        _maxPitchBox.Value = _options.MaxPitchHz;
        _maxFormantBox.Value = _options.MaxFormantHz;
        _updatingSettings = false;

        ApplyOptionsToPanels();
        ReanalyzeFileIfLoaded();
    }

    private void ApplyOptionsToPanels()
    {
        double maxFrequency = _options.MaxFormantHz + 500;
        if (_livePanel is not null) _livePanel.MaxFrequencyHz = maxFrequency;
        if (_filePanel is not null) _filePanel.MaxFrequencyHz = maxFrequency;
        _livePanel?.Redraw();
        _filePanel?.Redraw();
    }

    private void SetSeriesVisibility(bool? pitch = null, bool? formants = null)
    {
        if (pitch is bool showPitch)
        {
            _livePanel.ShowPitch = showPitch;
            _filePanel.ShowPitch = showPitch;
        }
        if (formants is bool showFormants)
        {
            _livePanel.ShowFormants = showFormants;
            _filePanel.ShowFormants = showFormants;
        }
        _livePanel.Redraw();
        _filePanel.Redraw();
    }

    private double LiveWindowSeconds => _windowCombo.SelectedIndex switch
    {
        0 => 5,
        2 => 20,
        3 => 30,
        _ => 10,
    };

    private void SetStatus(string text, bool isError = false)
    {
        _statusIsError = isError;
        _statusText.Text = text;
        _statusText.Foreground = new SolidColorBrush(
            isError ? Colors.IndianRed : SecondaryTextColor);
    }
}
