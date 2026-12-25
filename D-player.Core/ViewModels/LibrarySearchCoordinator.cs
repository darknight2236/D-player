using DPlayer.Models;

namespace DPlayer.ViewModels;

internal sealed class LibrarySearchCoordinator
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(200);
    private static readonly LibrarySearchResults EmptyResults = new(
        Array.Empty<LibraryArtist>(),
        Array.Empty<LibraryAlbum>(),
        Array.Empty<Track>());

    private readonly TimeProvider _clock;
    private readonly SynchronizationContext _syncContext;
    private readonly CancellationToken _lifetimeToken;
    private readonly Func<LibrarySearchSnapshot> _snapshotFactory;
    private readonly Func<long> _getLibraryVersion;
    private readonly Func<bool> _isSearchPage;
    private readonly Action<string> _onPropertyChanged;
    private readonly Lock _taskGate = new();

    private string _searchQuery = string.Empty;
    private LibrarySearchResults _searchResults = EmptyResults;
    private string _searchMessage = string.Empty;
    private long _queryVersion;
    private CancellationTokenSource? _queryCts;
    private Task? _queryTask;
    private volatile bool _searchDirty;
    private volatile bool _cleaned;

    internal LibrarySearchCoordinator(
        TimeProvider clock,
        SynchronizationContext syncContext,
        CancellationToken lifetimeToken,
        Func<LibrarySearchSnapshot> snapshotFactory,
        Func<long> getLibraryVersion,
        Func<bool> isSearchPage,
        Action<string> onPropertyChanged)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(syncContext);
        ArgumentNullException.ThrowIfNull(snapshotFactory);
        ArgumentNullException.ThrowIfNull(getLibraryVersion);
        ArgumentNullException.ThrowIfNull(isSearchPage);
        ArgumentNullException.ThrowIfNull(onPropertyChanged);

        _clock = clock;
        _syncContext = syncContext;
        _lifetimeToken = lifetimeToken;
        _snapshotFactory = snapshotFactory;
        _getLibraryVersion = getLibraryVersion;
        _isSearchPage = isSearchPage;
        _onPropertyChanged = onPropertyChanged;
    }

    internal string SearchQuery
    {
        get => _searchQuery;
        private set
        {
            if (string.Equals(_searchQuery, value, StringComparison.Ordinal)) return;
            _searchQuery = value;
            _onPropertyChanged(nameof(LibraryViewModel.SearchQuery));
        }
    }

    internal LibrarySearchResults SearchResults
    {
        get => _searchResults;
        private set
        {
            _searchResults = value;
            _onPropertyChanged(nameof(LibraryViewModel.SearchResults));
        }
    }

    internal string SearchMessage
    {
        get => _searchMessage;
        set
        {
            if (string.Equals(_searchMessage, value, StringComparison.Ordinal)) return;
            _searchMessage = value;
            _onPropertyChanged(nameof(LibraryViewModel.SearchMessage));
        }
    }

    internal Task UpdateQueryAsync(string query)
    {
        if (_cleaned) return Task.CompletedTask;
        query ??= string.Empty;

        if (string.IsNullOrWhiteSpace(query))
        {
            CancelAndClear();
            return Task.CompletedTask;
        }

        SearchQuery = query;
        SearchMessage = string.Empty;
        _searchDirty = false;

        var snapshot = _snapshotFactory();
        return StartSearch(query, snapshot, delay: true, forcedVersion: null);
    }

    internal void CancelAndClear()
    {
        lock (_taskGate)
        {
            if (_cleaned) return;
            Interlocked.Increment(ref _queryVersion);
            CancelQuietly(_queryCts);
            _searchDirty = false;
        }

        SearchQuery = string.Empty;
        SearchResults = EmptyResults;
        SearchMessage = string.Empty;
    }

    internal void RecomputeAfterLibraryChange()
    {
        if (_cleaned || !_isSearchPage() || string.IsNullOrWhiteSpace(SearchQuery))
            return;

        _searchDirty = true;
        Task? currentTask;
        long version;
        lock (_taskGate)
        {
            currentTask = _queryTask;
            version = Volatile.Read(ref _queryVersion);
        }
        if (currentTask is { IsCompleted: false }) return;
        RecomputeOnUi(version);
    }

    internal void BeginCleanup()
    {
        lock (_taskGate)
        {
            if (_cleaned) return;
            _cleaned = true;
            Interlocked.Increment(ref _queryVersion);
            CancelQuietly(_queryCts);
            _searchDirty = false;
        }
    }

    internal async Task DrainAndDisposeAsync()
    {
        Task? queryTask;
        lock (_taskGate)
            queryTask = _queryTask;

        if (queryTask is not null)
        {
            try { await queryTask.ConfigureAwait(false); }
            catch { /* shutdown drains abandoned work */ }
        }

        Interlocked.Exchange(ref _queryCts, null)?.Dispose();
    }

    private Task StartSearch(
        string query, LibrarySearchSnapshot snapshot, bool delay, long? forcedVersion)
    {
        lock (_taskGate)
        {
            if (_cleaned) return Task.CompletedTask;
            var version = forcedVersion ?? Interlocked.Increment(ref _queryVersion);
            CancelQuietly(_queryCts);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
            Volatile.Write(ref _queryCts, cts);
            var task = RunSearchAsync(query, version, snapshot, cts, delay);
            _queryTask = task;
            return task;
        }
    }

    private async Task RunSearchAsync(
        string query,
        long version,
        LibrarySearchSnapshot snapshot,
        CancellationTokenSource cts,
        bool delay)
    {
        var token = cts.Token;
        try
        {
            if (delay)
                await Task.Delay(DebounceDelay, _clock, token).ConfigureAwait(false);

            var result = await Task.Run(
                () => LibrarySearch.Match(snapshot, query, token), token)
                .ConfigureAwait(false);

            await RunOnUiAsync(() =>
            {
                if (_cleaned || token.IsCancellationRequested ||
                    version != Volatile.Read(ref _queryVersion) || !_isSearchPage())
                    return;

                if (snapshot.Version != _getLibraryVersion())
                {
                    _searchDirty = true;
                    return;
                }

                SearchResults = result;
                SearchMessage =
                    result.Artists.Count + result.Albums.Count + result.Tracks.Count == 0
                        ? "未找到匹配的艺术家、专辑或曲目"
                        : string.Empty;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 用户改词/清空或库关闭后，旧查询自行结束。
        }
        finally
        {
            if (_searchDirty && version == Volatile.Read(ref _queryVersion) && !_cleaned)
            {
                try
                {
                    _syncContext.Post(_ => RecomputeOnUi(version), null);
                }
                catch
                {
                    // UI 上下文已关闭。
                }
            }

            // 已被更新查询顶替的 CTS 归本任务所有；仍是当前查询时由 DrainAndDisposeAsync 释放。
            if (!ReferenceEquals(Volatile.Read(ref _queryCts), cts))
                cts.Dispose();
        }
    }

    private void RecomputeOnUi(long version)
    {
        if (_cleaned || !_searchDirty ||
            version != Volatile.Read(ref _queryVersion) ||
            !_isSearchPage() || string.IsNullOrWhiteSpace(SearchQuery))
            return;

        _searchDirty = false;
        var snapshot = _snapshotFactory();
        _ = StartSearch(SearchQuery, snapshot, delay: false, forcedVersion: version);
    }

    private Task RunOnUiAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _syncContext.Post(_ =>
        {
            try
            {
                action();
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }, null);
        return completion.Task;
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
