using DPlayer.Services;

namespace DPlayer.ViewModels;

internal sealed class LibraryCoverLoader
{
    private readonly ITrackMetadataReader _metadataReader;
    private readonly SynchronizationContext _syncContext;
    private readonly SemaphoreSlim _coverGate = new(1, 1);
    private readonly Lock _taskGate = new();
    private readonly HashSet<Task> _coverTasks = new();
    private readonly Dictionary<LibraryAlbum, Task> _inFlightByAlbum = new();

    private volatile bool _cleaned;
    private bool _disposed;

    internal LibraryCoverLoader(
        ITrackMetadataReader metadataReader,
        SynchronizationContext syncContext)
    {
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(syncContext);
        _metadataReader = metadataReader;
        _syncContext = syncContext;
    }

    internal Task EnsureCoverAsync(
        LibraryAlbum album,
        Func<long> getVersion,
        Func<LibraryAlbum, bool> isStillLive)
    {
        ArgumentNullException.ThrowIfNull(album);
        ArgumentNullException.ThrowIfNull(getVersion);
        ArgumentNullException.ThrowIfNull(isStillLive);

        Task task;
        lock (_taskGate)
        {
            if (_cleaned || album.CoverArt is not null)
                return Task.CompletedTask;

            if (_inFlightByAlbum.TryGetValue(album, out var existing))
                return existing;

            if (album.CoverAttempted)
                return Task.CompletedTask;

            album.CoverAttempted = true;
            var version = getVersion();
            task = EnsureCoverCoreAsync(album, version, getVersion, isStillLive);
            _coverTasks.Add(task);
            _inFlightByAlbum[album] = task;
        }

        return TrackOwnerTaskAsync(album, task);
    }

    internal void BeginCleanup()
    {
        lock (_taskGate)
            _cleaned = true;
    }

    internal async Task DrainAndDisposeAsync()
    {
        Task[] covers;
        lock (_taskGate)
        {
            _cleaned = true;
            covers = _coverTasks.ToArray();
        }

        foreach (var cover in covers)
        {
            try { await cover.ConfigureAwait(false); }
            catch { /* shutdown drains abandoned work */ }
        }

        var shouldDispose = false;
        lock (_taskGate)
        {
            if (!_disposed)
            {
                _disposed = true;
                shouldDispose = true;
            }
        }

        if (shouldDispose)
            _coverGate.Dispose();
    }

    private async Task TrackOwnerTaskAsync(LibraryAlbum album, Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        finally
        {
            lock (_taskGate)
            {
                _coverTasks.Remove(task);
                if (_inFlightByAlbum.TryGetValue(album, out var current) &&
                    ReferenceEquals(current, task))
                {
                    _inFlightByAlbum.Remove(album);
                }
            }
        }
    }

    private async Task EnsureCoverCoreAsync(
        LibraryAlbum album,
        long version,
        Func<long> getVersion,
        Func<LibraryAlbum, bool> isStillLive)
    {
        if (_cleaned) return;
        await _coverGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cleaned || album.Tracks.Count == 0) return;
            var track = await _metadataReader.ReadAsync(album.Tracks[0].FilePath)
                .ConfigureAwait(false);
            if (_cleaned || version != getVersion()) return;
            if (track.AlbumArt is { Length: > 0 } art)
            {
                _syncContext.Send(_ =>
                {
                    if (_cleaned || !isStillLive(album)) return;
                    album.CoverArt = art;
                }, null);
            }
        }
        catch
        {
            // 封面失败保持占位图。
        }
        finally
        {
            _coverGate.Release();
        }
    }
}
