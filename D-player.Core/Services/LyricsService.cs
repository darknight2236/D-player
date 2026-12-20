using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.Services;

/// <summary>
/// 纯本地歌词加载实现：同目录同名 .lrc（复用 <see cref="PlaylistFileEncoding.Decode"/> 编码探测，
/// 限额 2 MB）优先于音频内嵌标签（ATL.Track.Lyrics）；全程离 UI 线程且零抛 IO/解析异常。
/// </summary>
public sealed class LyricsService : ILyricsService
{
    private const long MaxSidecarBytes = 2L * 1024L * 1024L;

    public Task<LyricsDocument> LoadAsync(string audioFilePath, CancellationToken ct = default)
        => Task.Run(() => LoadCore(audioFilePath, ct), ct);

    private static LyricsDocument LoadCore(string audioFilePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(audioFilePath))
            return LyricsDocument.Empty;

        var sidecar = TryLoadSidecar(audioFilePath, ct);
        if (sidecar.HasLyrics)
            return sidecar;

        ct.ThrowIfCancellationRequested();
        return TryLoadEmbedded(audioFilePath, ct);
    }

    private static LyricsDocument TryLoadSidecar(string audioFilePath, CancellationToken ct)
    {
        try
        {
            var lrcPath = Path.ChangeExtension(audioFilePath, ".lrc");
            if (string.IsNullOrWhiteSpace(lrcPath))
                return LyricsDocument.Empty;

            var info = new FileInfo(lrcPath);
            if (!info.Exists)
                return LyricsDocument.Empty;

            if (info.Length > MaxSidecarBytes)
            {
                Trace.TraceWarning($"Skipping oversized sidecar lyrics ({info.Length} bytes): {lrcPath}");
                return LyricsDocument.Empty;
            }

            ct.ThrowIfCancellationRequested();
            var bytes = File.ReadAllBytes(lrcPath);
            var text = PlaylistFileEncoding.Decode(bytes);
            return LyricsParser.ParseLrcOrPlainText(text, LyricsSource.SidecarLrc);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to load sidecar lyrics for '{audioFilePath}': {ex.Message}");
            return LyricsDocument.Empty;
        }
    }

    private static LyricsDocument TryLoadEmbedded(string audioFilePath, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(audioFilePath))
                return LyricsDocument.Empty;

            ct.ThrowIfCancellationRequested();
            var track = new ATL.Track(audioFilePath);
            return LyricsParser.ParseEmbedded(track.Lyrics);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to load embedded lyrics for '{audioFilePath}': {ex.Message}");
            return LyricsDocument.Empty;
        }
    }
}
