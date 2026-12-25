using DPlayer.Services;

namespace DPlayer.ViewModels;

internal sealed class LibraryCoverLoader
{
    internal const int DefaultMaxCachedCovers = 120;
    internal const int DefaultMaxConcurrency = 2;

    private readonly ITrackMetadataReader _metadataReader;
    private readonly SynchronizationContext _syncContext;
    private readonly SemaphoreSlim _coverGate;
    private readonly Func<LibraryAlbum, bool>? _isProtected;
    private readonly Lock _taskGate = new();
    private readonly HashSet<Task> _coverTasks = new();
    private readonly Dictionary<LibraryAlbum, Task> _inFlightByAlbum = new(ReferenceEqualityComparer.Instance);
    private readonly LinkedList<LibraryAlbum> _lruOrder = new();
    private readonly Dictionary<LibraryAlbum, LinkedListNode<LibraryAlbum>> _lruNodes = new(ReferenceEqualityComparer.Instance);

    private int _maxCachedCovers;
    private volatile bool _cleaned;
    private bool _disposed;

    internal int MaxCachedCovers
    {
        get { lock (_taskGate) return _maxCachedCovers; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            lock (_taskGate) _maxCachedCovers = value;
        }
    }

    internal LibraryCoverLoader(
        ITrackMetadataReader metadataReader,
        SynchronizationContext syncContext,
        int maxCachedCovers = DefaultMaxCachedCovers,
        int maxConcurrency = DefaultMaxConcurrency,
        Func<LibraryAlbum, bool>? isProtected = null)
    {
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(syncContext);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCachedCovers, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);

        _metadataReader = metadataReader;
        _syncContext = syncContext;
        _maxCachedCovers = maxCachedCovers;
        _coverGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        _isProtected = isProtected;
    }

    internal void Touch(LibraryAlbum album)
    {
        if (album is null) return;
        lock (_taskGate)
        {
            if (_cleaned) return;
            if (_lruNodes.ContainsKey(album) || album.CoverArt is not null)
                TouchLocked(album);
        }
    }

    internal void ReplaceTrackedAlbum(LibraryAlbum oldAlbum, LibraryAlbum newAlbum)
    {
        lock (_taskGate)
        {
            if (_lruNodes.Remove(oldAlbum, out var node))
            {
                node.Value = newAlbum;
                _lruNodes[newAlbum] = node;
            }
        }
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
            if (_cleaned)
                return Task.CompletedTask;

            if (album.CoverArt is not null)
            {
                TouchLocked(album);
                return Task.CompletedTask;
            }

            if (_inFlightByAlbum.TryGetValue(album, out var existing))
                return existing;

            if (album.CoverAttempted)
                return Task.CompletedTask;

            var version = getVersion();
            album.CoverAttempted = true;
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
            _lruOrder.Clear();
            _lruNodes.Clear();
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
                    List<LibraryAlbum>? evicted;
                    lock (_taskGate)
                    {
                        TouchLocked(album);
                        evicted = CollectEvictionsLocked(album);
                    }

                    if (evicted is not null)
                    {
                        foreach (var victim in evicted)
                        {
                            victim.CoverArt = null;
                            victim.CoverAttempted = false;
                        }
                    }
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

    private void TouchLocked(LibraryAlbum album)
    {
        if (_lruNodes.TryGetValue(album, out var existing))
        {
            if (!ReferenceEquals(_lruOrder.First, existing))
            {
                _lruOrder.Remove(existing);
                _lruOrder.AddFirst(existing);
            }
            return;
        }

        _lruNodes[album] = _lruOrder.AddFirst(album);
    }

    private List<LibraryAlbum>? CollectEvictionsLocked(LibraryAlbum justLoaded)
    {
        if (_lruOrder.Count <= _maxCachedCovers)
            return null;

        List<LibraryAlbum>? evicted = null;
        var node = _lruOrder.Last;
        while (_lruOrder.Count > _maxCachedCovers && node is not null)
        {
            var prev = node.Previous;
            var candidate = node.Value;
            if (!ReferenceEquals(candidate, justLoaded)
                && !_inFlightByAlbum.ContainsKey(candidate)
                && (_isProtected is null || !_isProtected(candidate)))
            {
                _lruOrder.Remove(node);
                _lruNodes.Remove(candidate);
                evicted ??= new List<LibraryAlbum>(1);
                evicted.Add(candidate);
            }
            node = prev;
        }
        return evicted;
    }
}
