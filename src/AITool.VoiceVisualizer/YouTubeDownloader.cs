using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using YoutubeExplode;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

namespace AITool.VoiceVisualizer;

/// <summary>
/// Audio downloaded from a YouTube video, ready for analysis, plus the
/// video-only MP4 shown in the popup window when one could be obtained
/// (YouTube no longer serves combined audio+video files for most videos,
/// so the two are downloaded as separate streams and played in sync).
/// </summary>
public sealed record YouTubeDownloadResult(
    string FilePath, string Title, string Author, TimeSpan? Duration,
    bool FromCache, string? VideoPath);

/// <summary>
/// Downloads the audio track of a YouTube video into
/// %LocalAppData%\AITool.VoiceVisualizer\downloads, preferring the M4A
/// (AAC) audio stream because Media Foundation decodes it reliably.
/// Previously downloaded videos are reused from that cache.
///
/// The primary engine is yt-dlp, which tracks YouTube's changes far more
/// closely than YoutubeExplode (whose stream URLs started returning 403).
/// A yt-dlp.exe on PATH is used if present; otherwise the official
/// standalone build is downloaded once into
/// %LocalAppData%\AITool.VoiceVisualizer\tools and kept up to date with
/// its self-update when a download fails. YoutubeExplode remains as a
/// fallback if yt-dlp cannot be obtained or fails.
/// </summary>
public static class YouTubeDownloader
{
    private const string YtDlpDownloadUrl =
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string FfmpegDownloadUrl =
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    private static string AppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AITool.VoiceVisualizer");

    private static string DownloadsDirectory =>
        Path.Combine(AppDataDirectory, "downloads");

    public static async Task<YouTubeDownloadResult> DownloadAudioAsync(
        string url, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        Action<string>? log = null)
    {
        VideoId? videoId = VideoId.TryParse(url.Trim());
        if (videoId is null)
        {
            throw new InvalidDataException(
                "YouTubeの動画URLとして認識できませんでした。" +
                "https://www.youtube.com/watch?v=... の形式で入力してください。");
        }
        string id = videoId.Value.ToString();
        string watchUrl = $"https://www.youtube.com/watch?v={id}";

        Directory.CreateDirectory(DownloadsDirectory);
        string? cachedMp4 = FindCachedCombinedMp4(id);
        if (cachedMp4 is not null)
        {
            progress?.Report(1);
            return CachedResult(cachedMp4, cachedMp4, id);
        }
        string? cachedAudio = FindCachedFile(id, video: false);
        string? cachedVideo = FindCachedFile(id, video: true);

        Exception? ytDlpError = null;
        try
        {
            return await DownloadWithYtDlpAsync(
                watchUrl, progress, cancellationToken, log);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw; // live stream etc.: retrying elsewhere will not help
        }
        catch (Exception ex)
        {
            ytDlpError = ex;
            log?.Invoke($"yt-dlpでの取得に失敗しました: {ex.Message}");
            log?.Invoke("YoutubeExplodeで再試行します…");
        }

        try
        {
            YouTubeDownloadResult fallback = await DownloadWithYoutubeExplodeAsync(
                videoId.Value, progress, cancellationToken);
            return fallback with { VideoPath = fallback.VideoPath ?? cachedVideo };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"YouTubeからの取得に失敗しました。yt-dlp: {ytDlpError?.Message} / " +
                $"YoutubeExplode: {ex.Message}" +
                "（年齢制限・非公開・地域制限の動画や、ログインが必要な動画は取得できません）",
                ex);
        }
    }

    private static YouTubeDownloadResult CachedResult(
        string audioPath, string? videoPath, string videoId)
    {
        string title = Path.GetFileNameWithoutExtension(audioPath);
        title = title[..Math.Max(0, title.Length - videoId.Length - 3)].TrimEnd();
        return new YouTubeDownloadResult(
            audioPath, title.Length > 0 ? title : videoId, "", null, true,
            videoPath);
    }

    /// <summary>
    /// Finds a cached download: the audio file ("title [id].m4a") or the
    /// video-only file ("title [id].video.mp4").
    /// </summary>
    private static string? FindCachedFile(string videoId, bool video)
    {
        foreach (string file in Directory.EnumerateFiles(DownloadsDirectory))
        {
            string name = Path.GetFileName(file);
            if (!name.Contains($"[{videoId}]") ||
                name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                new FileInfo(file).Length == 0)
                continue;
            bool isVideo = name.Contains($".video.", StringComparison.OrdinalIgnoreCase);
            if (isVideo == video) return file;
        }
        return null;
    }

    // ------------------------------------------------------------ yt-dlp

    private static async Task<YouTubeDownloadResult> DownloadWithYtDlpAsync(
        string watchUrl, IProgress<double>? progress,
        CancellationToken cancellationToken, Action<string>? log)
    {
        string ytDlp = await EnsureYtDlpAsync(progress, cancellationToken, log);
        try
        {
            return await RunYtDlpDownloadAsync(
                ytDlp, watchUrl, progress, cancellationToken, log);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
                                   and not InvalidDataException)
        {
            // YouTube changes break extractors regularly; self-update once
            // and retry before giving up on yt-dlp.
            log?.Invoke($"yt-dlpで失敗したため、yt-dlpを更新して再試行します: {ex.Message}");
            await RunProcessAsync(ytDlp, new[] { "-U" }, null, cancellationToken);
            return await RunYtDlpDownloadAsync(
                ytDlp, watchUrl, progress, cancellationToken, log);
        }
    }

    private static async Task<string> EnsureYtDlpAsync(
        IProgress<double>? progress, CancellationToken cancellationToken,
        Action<string>? log)
    {
        // Prefer a yt-dlp the user already has on PATH.
        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (pathVariable is not null)
        {
            foreach (string dir in pathVariable.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string candidate = Path.Combine(dir.Trim(), "yt-dlp.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        string toolsDirectory = Path.Combine(AppDataDirectory, "tools");
        Directory.CreateDirectory(toolsDirectory);
        string exePath = Path.Combine(toolsDirectory, "yt-dlp.exe");
        if (File.Exists(exePath) && new FileInfo(exePath).Length > 1_000_000)
            return exePath;

        log?.Invoke("yt-dlpをダウンロードしています（初回のみ、約18MB）…");
        string partialPath = exePath + ".part";
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AITool-VoiceVisualizer");
        using HttpResponseMessage response = await http.GetAsync(
            YtDlpDownloadUrl, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        await using (Stream source =
                     await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (FileStream destination = File.Create(partialPath))
        {
            byte[] buffer = new byte[81920];
            long copied = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(
                    buffer.AsMemory(0, read), cancellationToken);
                copied += read;
                if (total is > 0) progress?.Report((double)copied / total.Value);
            }
        }
        File.Move(partialPath, exePath, overwrite: true);
        progress?.Report(0);
        return exePath;
    }

    private static async Task<YouTubeDownloadResult> RunYtDlpDownloadAsync(
        string ytDlp, string watchUrl, IProgress<double>? progress,
        CancellationToken cancellationToken, Action<string>? log)
    {
        // Metadata first so live streams are rejected before downloading.
        (int metaExit, string metaOut, string metaErr) = await RunProcessAsync(
            ytDlp,
            new[] { "--no-playlist", "--no-warnings", "-J", watchUrl },
            null, cancellationToken);
        if (metaExit != 0)
            throw new InvalidOperationException(
                $"yt-dlpが動画情報を取得できませんでした: {LastLines(metaErr)}");

        string title = "";
        string author = "";
        TimeSpan? duration = null;
        using (JsonDocument json = JsonDocument.Parse(metaOut))
        {
            JsonElement root = json.RootElement;
            title = GetString(root, "title");
            author = GetString(root, "uploader");
            if (root.TryGetProperty("duration", out JsonElement durationElement) &&
                durationElement.ValueKind == JsonValueKind.Number)
                duration = TimeSpan.FromSeconds(durationElement.GetDouble());
            bool isLive =
                (root.TryGetProperty("is_live", out JsonElement liveElement) &&
                 liveElement.ValueKind == JsonValueKind.True) ||
                GetString(root, "live_status") == "is_live";
            if (isLive || duration is null)
            {
                throw new InvalidDataException(
                    "ライブ配信（または長さ不明の動画）は読み込めません。" +
                    "アーカイブ動画のURLを指定してください。");
            }
        }
        log?.Invoke($"yt-dlpで取得します: 「{title}」/ {author}");

        string videoId = watchUrl[(watchUrl.IndexOf("v=", StringComparison.Ordinal) + 2)..];

        // Preferred: one MP4 containing both video and audio. YouTube no
        // longer serves combined files, so yt-dlp merges the separate
        // H.264 video and AAC audio streams with ffmpeg; the result plays
        // as video in the popup and its audio track is analyzed.
        try
        {
            string ffmpeg = await EnsureFfmpegAsync(progress, cancellationToken, log);
            log?.Invoke("動画+音声のMP4として取得します…");
            string mp4Path = await RunYtDlpFormatAsync(
                ytDlp, watchUrl,
                "bv[ext=mp4][vcodec^=avc1][height<=720]+ba[ext=m4a]" +
                "/b[ext=mp4][vcodec!=none][acodec!=none]",
                "%(title)s [%(id)s].%(ext)s",
                progress, 0, 1, cancellationToken,
                new[] { "--ffmpeg-location", ffmpeg,
                        "--merge-output-format", "mp4" });
            progress?.Report(1);
            return new YouTubeDownloadResult(
                mp4Path, title, author, duration, false, mp4Path);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke($"MP4での取得に失敗したため、音声と映像を別々に取得します: {ex.Message}");
        }

        string? audioPath = FindCachedFile(videoId, video: false);
        if (audioPath is null)
        {
            audioPath = await RunYtDlpFormatAsync(
                ytDlp, watchUrl,
                "ba[ext=m4a]/ba[acodec^=mp4a]/ba",
                "%(title)s [%(id)s].%(ext)s",
                progress, 0, 0.6, cancellationToken);
        }

        // Video-only MP4 for the popup window (H.264 so Media Foundation
        // can play it; capped at 720p to keep downloads small). Failing to
        // get it must not lose the audio.
        string? videoPath = FindCachedFile(videoId, video: true);
        if (videoPath is null)
        {
            try
            {
                log?.Invoke("動画も取得します（ポップアップ表示用）…");
                videoPath = await RunYtDlpFormatAsync(
                    ytDlp, watchUrl,
                    "bv[ext=mp4][vcodec^=avc1][height<=720]/bv[ext=mp4][height<=720]",
                    "%(title)s [%(id)s].video.%(ext)s",
                    progress, 0.6, 1, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log?.Invoke($"動画の取得に失敗しました（音声のみで続行）: {ex.Message}");
            }
        }
        progress?.Report(1);
        return new YouTubeDownloadResult(
            audioPath, title, author, duration, false, videoPath);
    }

    private static async Task<string> RunYtDlpFormatAsync(
        string ytDlp, string watchUrl, string format, string templateName,
        IProgress<double>? progress, double progressFrom, double progressTo,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? extraArguments = null)
    {
        string outputTemplate = Path.Combine(DownloadsDirectory, templateName);
        string? downloadedPath = null;
        var arguments = new List<string>
        {
            "--no-playlist", "--no-warnings", "--newline", "--progress",
            "-f", format,
            "-o", outputTemplate,
            "--no-simulate", "--print", "after_move:filepath:%(filepath)s",
        };
        if (extraArguments is not null) arguments.AddRange(extraArguments);
        arguments.Add(watchUrl);
        (int exit, _, string stderr) = await RunProcessAsync(
            ytDlp,
            arguments,
            line =>
            {
                Match match = Regex.Match(line, @"\[download\]\s+([\d.]+)%");
                if (match.Success &&
                    double.TryParse(match.Groups[1].Value,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double percent))
                    progress?.Report(progressFrom +
                        Math.Clamp(percent / 100, 0, 1) * (progressTo - progressFrom));
                else if (line.StartsWith("filepath:", StringComparison.Ordinal))
                    downloadedPath = line["filepath:".Length..].Trim();
            },
            cancellationToken);
        if (exit != 0 || downloadedPath is null || !File.Exists(downloadedPath))
        {
            throw new InvalidOperationException(
                $"yt-dlpのダウンロードに失敗しました: {LastLines(stderr)}");
        }
        return downloadedPath;
    }

    /// <summary>A cached single MP4 with both video and audio.</summary>
    private static string? FindCachedCombinedMp4(string videoId)
    {
        foreach (string file in Directory.EnumerateFiles(DownloadsDirectory))
        {
            string name = Path.GetFileName(file);
            if (name.Contains($"[{videoId}]") &&
                name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains(".video.", StringComparison.OrdinalIgnoreCase) &&
                new FileInfo(file).Length > 0)
                return file;
        }
        return null;
    }

    /// <summary>
    /// Finds ffmpeg (needed by yt-dlp to merge video+audio into one MP4):
    /// PATH first, then the tools folder, downloading the essentials build
    /// once (only ffmpeg.exe is extracted) if neither exists.
    /// </summary>
    private static async Task<string> EnsureFfmpegAsync(
        IProgress<double>? progress, CancellationToken cancellationToken,
        Action<string>? log)
    {
        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (pathVariable is not null)
        {
            foreach (string dir in pathVariable.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        string toolsDirectory = Path.Combine(AppDataDirectory, "tools");
        Directory.CreateDirectory(toolsDirectory);
        string exePath = Path.Combine(toolsDirectory, "ffmpeg.exe");
        if (File.Exists(exePath) && new FileInfo(exePath).Length > 1_000_000)
            return exePath;

        log?.Invoke("ffmpegをダウンロードしています（初回のみ、約120MB）…");
        string zipPath = Path.Combine(toolsDirectory, "ffmpeg.zip.part");
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AITool-VoiceVisualizer");
        using HttpResponseMessage response = await http.GetAsync(
            FfmpegDownloadUrl, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        await using (Stream source =
                     await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (FileStream destination = File.Create(zipPath))
        {
            byte[] buffer = new byte[81920];
            long copied = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(
                    buffer.AsMemory(0, read), cancellationToken);
                copied += read;
                if (total is > 0)
                    progress?.Report((double)copied / total.Value * 0.5);
            }
        }
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("/bin/ffmpeg.exe",
                    StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                throw new InvalidOperationException(
                    "ffmpegのダウンロード内容にffmpeg.exeが含まれていませんでした。");
            entry.ExtractToFile(exePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(zipPath); } catch { }
        }
        progress?.Report(0.5);
        return exePath;
    }

    private static string GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string LastLines(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries |
                                           StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "(詳細なし)" : string.Join(" / ", lines.TakeLast(2));
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)>
        RunProcessAsync(
            string fileName, IReadOnlyList<string> arguments,
            Action<string>? onStdoutLine, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        using CancellationTokenRegistration registration =
            cancellationToken.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            });

        var stdoutLines = new List<string>();
        var stderrLines = new List<string>();
        Task readStdout = ReadLinesAsync(process.StandardOutput, line =>
        {
            lock (stdoutLines) stdoutLines.Add(line);
            onStdoutLine?.Invoke(line);
        });
        Task readStderr = ReadLinesAsync(process.StandardError, line =>
        {
            lock (stderrLines) stderrLines.Add(line);
        });
        await process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(readStdout, readStderr);
        cancellationToken.ThrowIfCancellationRequested();
        return (process.ExitCode,
                string.Join("\n", stdoutLines),
                string.Join("\n", stderrLines));
    }

    private static async Task ReadLinesAsync(
        StreamReader reader, Action<string> onLine)
    {
        string? line;
        while ((line = await reader.ReadLineAsync()) is not null)
            onLine(line);
    }

    // ----------------------------------------------------- YoutubeExplode

    private static async Task<YouTubeDownloadResult>
        DownloadWithYoutubeExplodeAsync(
            VideoId videoId, IProgress<double>? progress,
            CancellationToken cancellationToken)
    {
        var youtube = new YoutubeClient();
        Video video = await youtube.Videos.GetAsync(videoId, cancellationToken);
        if (video.Duration is null)
        {
            throw new InvalidDataException(
                "ライブ配信（または長さ不明の動画）は読み込めません。" +
                "アーカイブ動画のURLを指定してください。");
        }

        StreamManifest manifest =
            await youtube.Videos.Streams.GetManifestAsync(videoId, cancellationToken);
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

        Directory.CreateDirectory(DownloadsDirectory);
        string fileName = $"{SanitizeFileName(video.Title)} [{videoId}]{extension}";
        string filePath = Path.Combine(DownloadsDirectory, fileName);

        bool fromCache = File.Exists(filePath) &&
            new FileInfo(filePath).Length == stream.Size.Bytes && stream.Size.Bytes > 0;
        if (!fromCache)
        {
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
        }

        // Video-only MP4 for the popup window, best effort.
        string? videoPath = FindCachedFile(videoId.ToString(), video: true);
        if (videoPath is null)
        {
            try
            {
                VideoOnlyStreamInfo? videoStream = manifest.GetVideoOnlyStreams()
                    .Where(v => v.Container == Container.Mp4 &&
                                v.VideoQuality.MaxHeight <= 720)
                    .OrderByDescending(v => v.VideoQuality.MaxHeight)
                    .FirstOrDefault();
                if (videoStream is not null)
                {
                    string videoFilePath = Path.Combine(
                        DownloadsDirectory,
                        $"{SanitizeFileName(video.Title)} [{videoId}].video.mp4");
                    string videoPartial = videoFilePath + ".part";
                    await youtube.Videos.Streams.DownloadAsync(
                        videoStream, videoPartial, null, cancellationToken);
                    File.Move(videoPartial, videoFilePath, overwrite: true);
                    videoPath = videoFilePath;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Audio alone is still usable.
            }
        }

        progress?.Report(1);
        return new YouTubeDownloadResult(
            filePath, video.Title, video.Author.ChannelTitle, video.Duration,
            fromCache, videoPath);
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
