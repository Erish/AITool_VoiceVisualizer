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
            // Detach without disposing: disposing a MediaPlayer that is
            // still playing can crash the whole process. The player is
            // left for the GC once playback has stopped.
            try
            {
                _player.Pause();
                _element.SetMediaPlayer(null);
                _player.Source = null;
            }
            catch { }
        };
    }

    public string CurrentPath { get; private set; } = "";

    public void SetSource(string path)
    {
        CurrentPath = path;
        _player.Source = MediaSource.CreateFromUri(new Uri(path));
        _player.Pause();
    }

    public double PositionSeconds
    {
        get
        {
            try { return _player.PlaybackSession.Position.TotalSeconds; }
            catch { return 0; }
        }
    }

    public void PlayAt(double seconds)
    {
        Seek(seconds);
        try { _player.Play(); } catch { }
    }

    public void Pause()
    {
        try { _player.Pause(); } catch { }
    }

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
