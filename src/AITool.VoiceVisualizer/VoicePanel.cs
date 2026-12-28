using AITool.VoiceVisualizer.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace AITool.VoiceVisualizer;

/// <summary>
/// One comparison panel: waveform strip on top, pitch + formant tracks on a
/// shared log-frequency axis below, numeric readouts in the header area.
/// The live input and the loaded file each get one of these, side by side.
/// </summary>
public sealed class VoicePanel : Grid
{
    // Fluent-style palette that follows the system light/dark theme.
    // _isDark is seeded from the app theme and updated by the main window
    // (reading ActualTheme before activation can recurse inside WinUI).
    private bool _isDark =
        Application.Current?.RequestedTheme == ApplicationTheme.Dark;

    private Color PitchColor => _isDark
        ? Color.FromArgb(255, 34, 211, 238)
        : Color.FromArgb(255, 2, 132, 199);
    private Color[] FormantColors => _isDark
        ? new[]
        {
            Color.FromArgb(255, 248, 113, 113), // F1 red
            Color.FromArgb(255, 251, 146, 60),  // F2 orange
            Color.FromArgb(255, 250, 204, 21),  // F3 yellow
            Color.FromArgb(255, 163, 230, 53),  // F4 lime
            Color.FromArgb(255, 232, 121, 249), // F5 magenta
            Color.FromArgb(255, 148, 163, 184), // F6 slate
        }
        : new[]
        {
            Color.FromArgb(255, 220, 38, 38),
            Color.FromArgb(255, 234, 88, 12),
            Color.FromArgb(255, 217, 119, 6),
            Color.FromArgb(255, 101, 163, 13),
            Color.FromArgb(255, 192, 38, 211),
            Color.FromArgb(255, 100, 116, 139),
        };
    private Color WaveColor => _isDark
        ? Color.FromArgb(255, 148, 163, 184)
        : Color.FromArgb(255, 100, 116, 139);
    private Color GridColor => _isDark
        ? Color.FromArgb(70, 148, 163, 184)
        : Color.FromArgb(60, 100, 116, 139);
    private Color LabelColor => _isDark
        ? Color.FromArgb(255, 168, 178, 193)
        : Color.FromArgb(255, 90, 101, 116);
    private Color CursorColor => _isDark
        ? Color.FromArgb(220, 255, 255, 255)
        : Color.FromArgb(200, 15, 23, 42);
    private Color PrimaryTextColor => _isDark
        ? Colors.White
        : Color.FromArgb(255, 27, 27, 27);
    private Color CardBackground => _isDark
        ? Color.FromArgb(150, 44, 44, 44)
        : Color.FromArgb(170, 255, 255, 255);
    private Color GraphBackground => _isDark
        ? Color.FromArgb(110, 0, 0, 0)
        : Color.FromArgb(140, 255, 255, 255);
    private Color CardStroke => _isDark
        ? Color.FromArgb(40, 255, 255, 255)
        : Color.FromArgb(35, 0, 0, 0);

    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitle;
    private readonly List<(TextBlock Text, int Series)> _legendItems = new();
    private readonly List<(Microsoft.UI.Xaml.Shapes.Ellipse Dot, int Series)> _legendDots = new();
    private FontIcon _headerIcon = null!;
    private FontIcon _emptyIcon = null!;
    private StackPanel _emptyState = null!;
    private Border _waveBorder = null!;
    private Border _graphBorder = null!;
    private readonly TextBlock _pitchText;
    private readonly TextBlock _formantText;
    private readonly TextBlock _levelText;
    private readonly Canvas _waveCanvas = new();
    private readonly Canvas _graphCanvas = new();
    private readonly TextBlock _emptyText;

    private IReadOnlyList<AnalysisFrame> _frames = Array.Empty<AnalysisFrame>();
    private double _windowStart;
    private double _windowEnd = 10;
    private double? _cursorSeconds;

    public bool ShowPitch { get; set; } = true;
    public bool ShowFormants { get; set; } = true;
    public double MaxFrequencyHz { get; set; } = 6000;
    /// <summary>Live panels label the time axis as "-10s ... now".</summary>
    public bool RelativeTimeAxis { get; set; }

    public VoicePanel(string title, string emptyMessage, string iconGlyph = "\uE720")
    {
        Background = FluentTheme.CardBackground(_isDark);
        BorderBrush = FluentTheme.CardStroke(_isDark);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(16, 12, 16, 12);
        RowSpacing = 8;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        _headerIcon = new FontIcon
        {
            Glyph = iconGlyph,
            FontSize = 16,
            Foreground = FluentTheme.AccentText(_isDark),
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.Children.Add(_headerIcon);
        _titleText = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = FluentTheme.PrimaryText(_isDark),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var titleText = _titleText;
        Grid.SetColumn(titleText, 1);
        _subtitle = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = FluentTheme.SecondaryText(_isDark),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(_subtitle, 2);
        header.Children.Add(titleText);
        header.Children.Add(_subtitle);
        Children.Add(header);

        var readouts = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 18,
        };
        _pitchText = Readout("ピッチ: -", PitchColor, 20);
        _pitchText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _formantText = Readout("F1: -  F2: -  F3: -  F4: -", PrimaryTextColor, 13);
        _levelText = Readout("", LabelColor, 11);
        readouts.Children.Add(_pitchText);
        readouts.Children.Add(_formantText);
        readouts.Children.Add(_levelText);
        Grid.SetRow(readouts, 1);
        Children.Add(readouts);

        _waveBorder = GraphBorder(_waveCanvas);
        var waveBorder = _waveBorder;
        Grid.SetRow(waveBorder, 2);
        Children.Add(waveBorder);

        _graphBorder = GraphBorder(_graphCanvas);
        var graphBorder = _graphBorder;
        Grid.SetRow(graphBorder, 3);
        Children.Add(graphBorder);

        _emptyText = new TextBlock
        {
            Text = emptyMessage,
            FontSize = 13,
            Foreground = FluentTheme.SecondaryText(_isDark),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        _emptyIcon = new FontIcon
        {
            Glyph = iconGlyph,
            FontSize = 28,
            Foreground = FluentTheme.SecondaryText(_isDark),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _emptyState = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _emptyState.Children.Add(_emptyIcon);
        _emptyState.Children.Add(_emptyText);
        Grid.SetRow(_emptyState, 3);
        Children.Add(_emptyState);

        var legend = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
        };
        legend.Children.Add(LegendChip("ピッチ", -1));
        for (int i = 0; i < 4; i++)
            legend.Children.Add(LegendChip($"F{i + 1}", i));
        var axisLegend = Readout("縦軸: 周波数 Hz（対数）", LabelColor, 11);
        _legendItems.Add((axisLegend, -2));
        legend.Children.Add(axisLegend);
        Grid.SetRow(legend, 4);
        Children.Add(legend);

        _waveCanvas.SizeChanged += (_, _) => Redraw();
        _graphCanvas.SizeChanged += (_, _) => Redraw();
    }

    private StackPanel LegendChip(string label, int series)
    {
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(
                series < 0 ? PitchColor : FormantColors[series]),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _legendDots.Add((dot, series));
        var text = Readout(label,
            series < 0 ? PitchColor : FormantColors[series], 11);
        _legendItems.Add((text, series));
        var chip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        chip.Children.Add(dot);
        chip.Children.Add(text);
        return chip;
    }

    private static TextBlock Readout(string text, Color color, double fontSize) => new()
    {
        FontFamily = FluentTheme.NumericFont,
        Text = text,
        FontSize = fontSize,
        Foreground = new SolidColorBrush(color),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private Border GraphBorder(Canvas canvas) => new()
    {
        Background = new SolidColorBrush(GraphBackground),
        BorderBrush = new SolidColorBrush(CardStroke),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Child = canvas,
    };

    /// <summary>Recolors the panel for the system light/dark theme.</summary>
    public void ApplyTheme(bool isDark)
    {
        _isDark = isDark;
        Background = FluentTheme.CardBackground(isDark);
        BorderBrush = FluentTheme.CardStroke(isDark);
        foreach (Border border in new[] { _waveBorder, _graphBorder })
        {
            if (border is null) continue;
            border.Background = new SolidColorBrush(GraphBackground);
            border.BorderBrush = new SolidColorBrush(CardStroke);
        }
        _headerIcon.Foreground = FluentTheme.AccentText(isDark);
        _titleText.Foreground = FluentTheme.PrimaryText(isDark);
        _subtitle.Foreground = FluentTheme.SecondaryText(isDark);
        _pitchText.Foreground = new SolidColorBrush(PitchColor);
        _formantText.Foreground = new SolidColorBrush(PrimaryTextColor);
        _levelText.Foreground = new SolidColorBrush(LabelColor);
        _emptyText.Foreground = FluentTheme.SecondaryText(isDark);
        _emptyIcon.Foreground = FluentTheme.SecondaryText(isDark);
        foreach ((Microsoft.UI.Xaml.Shapes.Ellipse dot, int series) in _legendDots)
            dot.Fill = new SolidColorBrush(
                series < 0 ? PitchColor : FormantColors[series]);
        foreach ((TextBlock text, int series) in _legendItems)
        {
            text.Foreground = new SolidColorBrush(series switch
            {
                -1 => PitchColor,
                -2 => LabelColor,
                _ => FormantColors[series],
            });
        }
        Redraw();
    }

    public void SetSubtitle(string text) => _subtitle.Text = text;

    /// <summary>Points the panel at a frame track and time window, then redraws.</summary>
    public void SetData(
        IReadOnlyList<AnalysisFrame> frames, double windowStart, double windowEnd,
        double? cursorSeconds = null)
    {
        _frames = frames;
        _windowStart = windowStart;
        _windowEnd = Math.Max(windowEnd, windowStart + 0.1);
        _cursorSeconds = cursorSeconds;
        _emptyState.Visibility = frames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Redraw();
    }

    /// <summary>Updates the numeric readouts from one frame (null clears them).</summary>
    public void SetCurrentFrame(AnalysisFrame? frame)
    {
        if (frame is null)
        {
            _pitchText.Text = "ピッチ: -";
            _formantText.Text = "F1: -  F2: -  F3: -  F4: -";
            _levelText.Text = "";
            return;
        }

        _pitchText.Text = frame.PitchHz is double pitch
            ? $"ピッチ: {pitch:F1} Hz ({NoteName.FromFrequency(pitch)})"
            : "ピッチ: -（無声）";
        var parts = new string[4];
        for (int i = 0; i < 4; i++)
        {
            parts[i] = i < frame.Formants.Count
                ? $"F{i + 1}: {frame.Formants[i].FrequencyHz:F0}"
                : $"F{i + 1}: -";
        }
        _formantText.Text = string.Join("  ", parts) + " Hz";
        _levelText.Text = $"レベル {frame.RmsDb:F0} dB";
    }

    /// <summary>Frames inside the visible window, via binary search.</summary>
    private IReadOnlyList<AnalysisFrame> VisibleFrames()
    {
        int low = 0, high = _frames.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_frames[middle].TimeSeconds < _windowStart) low = middle + 1;
            else high = middle;
        }
        int start = low;
        high = _frames.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_frames[middle].TimeSeconds <= _windowEnd) low = middle + 1;
            else high = middle;
        }
        int count = low - start;
        if (count <= 0) return Array.Empty<AnalysisFrame>();
        if (_frames is List<AnalysisFrame> list)
            return list.GetRange(start, count);
        var slice = new AnalysisFrame[count];
        for (int i = 0; i < count; i++) slice[i] = _frames[start + i];
        return slice;
    }

    private double X(double time, double width) =>
        (time - _windowStart) / (_windowEnd - _windowStart) * width;

    private double Y(double frequency, double height)
    {
        const double minFrequency = 50;
        double maxFrequency = Math.Max(MaxFrequencyHz, 1000);
        double ratio = Math.Log(Math.Clamp(frequency, minFrequency, maxFrequency) / minFrequency)
                       / Math.Log(maxFrequency / minFrequency);
        return height - ratio * height;
    }

    public void Redraw()
    {
        DrawWaveform();
        DrawGraph();
    }

    private void DrawWaveform()
    {
        _waveCanvas.Children.Clear();
        double width = _waveCanvas.ActualWidth;
        double height = _waveCanvas.ActualHeight;
        if (width < 10 || height < 10) return;
        _waveCanvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };

        double middle = height / 2;
        _waveCanvas.Children.Add(new Line
        {
            X1 = 0, X2 = width, Y1 = middle, Y2 = middle,
            Stroke = new SolidColorBrush(GridColor),
            StrokeThickness = 1,
        });

        int columns = Math.Max(1, (int)width);
        var mins = new float[columns];
        var maxs = new float[columns];
        var filled = new bool[columns];
        foreach (AnalysisFrame frame in VisibleFrames())
        {
            int column = Math.Clamp((int)X(frame.TimeSeconds, width), 0, columns - 1);
            if (!filled[column])
            {
                mins[column] = frame.MinSample;
                maxs[column] = frame.MaxSample;
                filled[column] = true;
            }
            else
            {
                mins[column] = Math.Min(mins[column], frame.MinSample);
                maxs[column] = Math.Max(maxs[column], frame.MaxSample);
            }
        }

        var points = new PointCollection();
        for (int column = 0; column < columns; column++)
        {
            if (!filled[column]) continue;
            double scale = height / 2 * 0.95;
            points.Add(new Point(column, middle - Math.Clamp(maxs[column], -1, 1) * scale));
            points.Add(new Point(column, middle - Math.Clamp(mins[column], -1, 1) * scale));
        }
        if (points.Count >= 2)
        {
            _waveCanvas.Children.Add(new Polyline
            {
                Points = points,
                Stroke = new SolidColorBrush(WaveColor),
                StrokeThickness = 1,
            });
        }

        AddCursor(_waveCanvas, width, height);
    }

    private void DrawGraph()
    {
        _graphCanvas.Children.Clear();
        double width = _graphCanvas.ActualWidth;
        double height = _graphCanvas.ActualHeight;
        if (width < 10 || height < 10) return;
        _graphCanvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };

        // Frequency grid (log scale).
        foreach (double frequency in new[] { 50.0, 100, 200, 300, 500, 1000, 2000, 3000, 5000 })
        {
            if (frequency > MaxFrequencyHz) continue;
            double y = Y(frequency, height);
            _graphCanvas.Children.Add(new Line
            {
                X1 = 0, X2 = width, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(GridColor),
                StrokeThickness = 1,
            });
            var label = new TextBlock
            {
                Text = frequency >= 1000 ? $"{frequency / 1000:0.#}k" : $"{frequency:0}",
                FontSize = 10,
                Foreground = new SolidColorBrush(LabelColor),
            };
            Canvas.SetLeft(label, 4);
            Canvas.SetTop(label, Math.Max(0, y - 13));
            _graphCanvas.Children.Add(label);
        }

        // Time grid.
        double duration = _windowEnd - _windowStart;
        double step = duration <= 15 ? 1 : duration <= 60 ? 5 : duration <= 300 ? 30 : 60;
        double firstTick = Math.Ceiling(_windowStart / step) * step;
        for (double tick = firstTick; tick <= _windowEnd; tick += step)
        {
            double x = X(tick, width);
            _graphCanvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = 0, Y2 = height,
                Stroke = new SolidColorBrush(GridColor),
                StrokeThickness = 1,
            });
            string text = RelativeTimeAxis
                ? (tick >= _windowEnd - step / 2 ? "現在" : $"-{_windowEnd - tick:0}s")
                : FormatTime(tick);
            var label = new TextBlock
            {
                Text = text,
                FontSize = 10,
                Foreground = new SolidColorBrush(LabelColor),
            };
            Canvas.SetLeft(label, Math.Min(x + 3, width - 36));
            Canvas.SetTop(label, height - 15);
            _graphCanvas.Children.Add(label);
        }

        double gapLimit = Math.Max(0.08, duration / 150);
        if (ShowFormants)
        {
            for (int formantIndex = 0; formantIndex < 6; formantIndex++)
            {
                int index = formantIndex;
                AddSeries(
                    frame => index < frame.Formants.Count
                        ? frame.Formants[index].FrequencyHz
                        : null,
                    FormantColors[index], 2, width, height, gapLimit,
                    maxJumpRatio: 1.5);
            }
        }
        if (ShowPitch)
        {
            AddSeries(frame => frame.PitchHz, PitchColor, 2.5, width, height, gapLimit,
                maxJumpRatio: 1.6);
        }

        AddCursor(_graphCanvas, width, height);
    }

    private void AddCursor(Canvas canvas, double width, double height)
    {
        if (_cursorSeconds is not double cursor) return;
        if (cursor < _windowStart || cursor > _windowEnd) return;
        double x = X(cursor, width);
        canvas.Children.Add(new Line
        {
            X1 = x, X2 = x, Y1 = 0, Y2 = height,
            Stroke = new SolidColorBrush(CursorColor),
            StrokeThickness = 1.5,
        });
    }

    private void AddSeries(
        Func<AnalysisFrame, double?> value, Color color, double thickness,
        double width, double height, double gapLimit, double maxJumpRatio)
    {
        IReadOnlyList<AnalysisFrame> visible = VisibleFrames();
        int inWindow = visible.Count;
        int stride = Math.Max(1, inWindow / Math.Max(1, (int)(width * 1.5)));

        PointCollection? segment = null;
        double previousTime = double.NaN;
        double previousValue = double.NaN;
        int counter = 0;

        void Flush()
        {
            if (segment is { Count: >= 2 })
            {
                _graphCanvas.Children.Add(new Polyline
                {
                    Points = segment,
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = thickness,
                    StrokeLineJoin = PenLineJoin.Round,
                });
            }
            else if (segment is { Count: 1 })
            {
                var dot = new Ellipse
                {
                    Width = thickness + 2,
                    Height = thickness + 2,
                    Fill = new SolidColorBrush(color),
                };
                Canvas.SetLeft(dot, segment[0].X - (thickness + 2) / 2);
                Canvas.SetTop(dot, segment[0].Y - (thickness + 2) / 2);
                _graphCanvas.Children.Add(dot);
            }
            segment = null;
        }

        foreach (AnalysisFrame frame in visible)
        {
            if (counter++ % stride != 0 && value(frame) is not null) continue;

            double? current = value(frame);
            bool breaks = current is null
                          || double.IsNaN(previousTime)
                          || frame.TimeSeconds - previousTime > gapLimit * stride
                          || (!double.IsNaN(previousValue) && current is double v &&
                              (v / previousValue > maxJumpRatio ||
                               previousValue / v > maxJumpRatio));
            if (breaks) Flush();

            if (current is double frequency && frequency > 0)
            {
                segment ??= new PointCollection();
                segment.Add(new Point(X(frame.TimeSeconds, width), Y(frequency, height)));
                previousValue = frequency;
            }
            else
            {
                previousValue = double.NaN;
            }
            previousTime = frame.TimeSeconds;
        }
        Flush();
    }

    internal static string FormatTime(double seconds)
    {
        if (seconds < 0) seconds = 0;
        int total = (int)Math.Round(seconds);
        return $"{total / 60}:{total % 60:00}";
    }
}
