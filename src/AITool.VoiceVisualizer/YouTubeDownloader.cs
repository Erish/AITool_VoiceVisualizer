using YoutubeExplode;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

namespace AITool.VoiceVisualizer;

/// <summary>Audio downloaded from a YouTube video, ready for analysis.</summary>
public sealed record YouTubeDownloadResult(
    string FilePath, string Title, string Author, TimeSpan? Duration, bool FromCache);

/// <summary>
/// Downloads the audio track of a YouTube video (via YoutubeExplode) into
/// %LocalAppData%\AITool.VoiceVisualizer\downloads, preferring the MP4/M4A
/// audio stream because Media Foundation decodes it reliably. Previously
/// downloaded videos are reused from that cache.
/// </summary>
public static class YouTubeDownloader
{
    public static async Task<YouTubeDownloadResult> DownloadAudioAsync(
        string url, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        VideoId? videoId = VideoId.TryParse(url.Trim());
        if (videoId is null)
        {
            throw new InvalidDataException(
                "YouTubeの動画URLとして認識できませんでした。" +
                "https://www.youtube.com/watch?v=... の形式で入力してください。");
        }

        var youtube = new YoutubeClient();
        Video video = await youtube.Videos.GetAsync(videoId.Value, cancellationToken);
        if (video.Duration is null)
        {
            throw new InvalidDataException(
                "ライブ配信（または長さ不明の動画）は読み込めません。" +
                "アーカイブ動画のURLを指定してください。");
        }

        StreamManifest manifest =
            await youtube.Videos.Streams.GetManifestAsync(videoId.Value, cancellationToken);
        AudioOnlyStreamInfo[] audioStreams = manifest.GetAudioOnlyStreams().ToArray();
        if (audioStreams.Length == 0)
            throw new InvalidDataException("この動画には音声ストリームがありませんでした。");

        // Prefer MP4-container audio (AAC) for Media Foundation decoding;
        // fall back to the highest-bitrate stream of any container.
        AudioOnlyStreamInfo stream =
            audioStreams
                .Where(s => s.Container == Container.Mp4)
                .OrderByDescending(s => s.Bitrate)
                .FirstOrDefault()
            ?? audioStreams.OrderByDescending(s => s.Bitrate).First();

        string extension = stream.Container.Name.ToLowerInvariant() switch
        {
            "mp4" => ".m4a",
            "webm" => ".webm",
            var name => "." + name,
        };

        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AITool.VoiceVisualizer", "downloads");
        Directory.CreateDirectory(directory);
        string fileName = $"{SanitizeFileName(video.Title)} [{videoId.Value}]{extension}";
        string filePath = Path.Combine(directory, fileName);

        if (File.Exists(filePath) &&
            new FileInfo(filePath).Length == stream.Size.Bytes && stream.Size.Bytes > 0)
        {
            progress?.Report(1);
            return new YouTubeDownloadResult(
                filePath, video.Title, video.Author.ChannelTitle, video.Duration, true);
        }

        string partialPath = filePath + ".part";
        try
        {
            await youtube.Videos.Streams.DownloadAsync(
                stream, partialPath, progress, cancellationToken);
            File.Move(partialPath, filePath, overwrite: true);
        }
        catch
        {
            try { File.Delete(partialPath); } catch { }
            throw;
        }

        return new YouTubeDownloadResult(
            filePath, video.Title, video.Author.ChannelTitle, video.Duration, false);
    }

    private static string SanitizeFileName(string title)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string sanitized = new(title
            .Select(c => invalid.Contains(c) ? '_' : c)
            .ToArray());
        sanitized = sanitized.Trim().TrimEnd('.');
        if (sanitized.Length > 80) sanitized = sanitized[..80].TrimEnd();
        return sanitized.Length == 0 ? "youtube" : sanitized;
    }
}
