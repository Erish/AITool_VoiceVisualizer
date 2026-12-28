using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace AITool.VoiceVisualizer;

/// <summary>
/// Popup window showing the video of the loaded source (YouTube downloads
/// and local MP4/M4V files). The video is muted and driven by the main
/// window's playback controls, so it stays in sync with the audio whose
/// pitch/formants are being analyzed.
/// </summary>
public sealed class VideoWindow : Window
{
    private readonly MediaPlayerElement _element;
    private readonly MediaPlayer _player;

    public VideoWindow(string path, string title)
    {
        Title = title;
        _player = new MediaPlayer { IsMuted = true };
        _element = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
        };
        _element.SetMediaPlayer(_player);
        Content = _element;
        SetSource(path);
        try
        {
            AppWindow.Resize(new SizeInt32(800, 500));
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(true, true);
            }
        }
        catch
        {
            // Sizing is cosmetic; ignore failures.
        }
        Closed += (_, _) =>
        {
            try { _player.Pause(); } catch { }
            _player.Source = null;
            _player.Dispose();
        };
    }

    public string CurrentPath { get; private set; } = "";

    public void SetSource(string path)
    {
        CurrentPath = path;
        _player.Source = MediaSource.CreateFromUri(new Uri(path));
        _player.Pause();
    }

    public double PositionSeconds => _player.PlaybackSession.Position.TotalSeconds;

    public void PlayAt(double seconds)
    {
        Seek(seconds);
        _player.Play();
    }

    public void Pause() => _player.Pause();

    public void Seek(double seconds)
    {
        try
        {
            _player.PlaybackSession.Position =
                TimeSpan.FromSeconds(Math.Max(0, seconds));
        }
        catch
        {
            // Seeking before the media is ready can throw; the periodic
            // drift correction in the main window will catch up.
        }
    }
}
