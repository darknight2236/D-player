using System.IO;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.ViewModels;

/// <summary>
/// 文件夹绑定歌单同步、缓存/普通歌单元数据水化、播放列表文件导入与关闭排空协作者。
/// </summary>
internal sealed class FolderPlaylistSyncCoordinator
{
    private readonly IFileDialogService _fileDialog;
    private readonly ILibraryScannerService _scanner;
    private readonly ILibraryCache _cache;
    private readonly ITrackMetadataReader _metadataReader;
    private readonly IPlaylistFileService _playlistFiles;
    private readonly ILibraryRootScanner _rootScanner;
    private readonly SynchronizationContext _syncContext;

    private readonly CancellationTokenSource _folderLifetimeCts = new();
    private readonly Lock _folderGate = new();
    private readonly HashSet<Task> _folderTasks = new();
    private readonly OneShotCleanup _cleanup = new();
    private bool _acceptingFolderTasks = true;

    internal FolderPlaylistSyncCoordinator(
        IFileDialogService fileDialog,
        ILibraryScannerService scanner,
        ILibraryCache cache,
        ITrackMetadataReader metadataReader,
        IPlaylistFileService playlistFiles,
        ILibraryRootScanner rootScanner,
        SynchronizationContext? syncContext = null)
    {
        ArgumentNullException.ThrowIfNull(fileDialog);
        ArgumentNullException.ThrowIfNull(scanner);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(playlistFiles);
        ArgumentNullException.ThrowIfNull(rootScanner);

        _fileDialog = fileDialog;
        _scanner = scanner;
        _cache = cache;
        _metadataReader = metadataReader;
        _playlistFiles = playlistFiles;
        _rootScanner = rootScanner;
        _syncContext = syncContext ?? SynchronizationContext.Current ?? new SynchronizationContext();
    }

    /// <summary>
    /// 幂等关闭：先拒收新任务，再取消并等待全部在途文件夹任务结束，
    /// 执行 <paramref name="beforeDispose"/> 回调后才释放 CTS。
    /// </summary>
    internal Task CleanupAsync(Action? beforeDispose = null)
        => _cleanup.RunAsync(async () =>
        {
            try
            {
                await DrainAsync().ConfigureAwait(false);
            }
            finally
            {
                beforeDispose?.Invoke();
                _folderLifetimeCts.Dispose();
            }
        }, onFirst: StopAcceptingTasks);

    internal Task TrackFolderTaskAsync(Func<CancellationToken, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        TaskCompletionSource completion;
        lock (_folderGate)
        {
            if (!_acceptingFolderTasks)
                return Task.CompletedTask;
            completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _folderTasks.Add(completion.Task);
        }
        _ = RunFolderTaskAsync(action, completion);
        return completion.Task;
    }

    /// <summary>选文件夹 → 根扫描 → 创建文件夹绑定歌单。缓存由根扫描事务保存。</summary>
    internal Task ImportFolderAsync(
        Func<Playlist, PlaylistViewModel> factory,
        Action<PlaylistViewModel> attachAndView)
        => TrackFolderTaskAsync(ct => ImportFolderCoreAsync(factory, attachAndView, ct));

    /// <summary>
    /// 导入 .m3u/.m3u8/.pls → 新建普通歌单并设为当前查看项。返回 null 表示用户取消。
    /// SourceFolder 刻意留 null，重启后由 Hydrate 走 LoadMetadataForNormalPlaylistSync。
    /// </summary>
    internal async Task<PlaylistImportReport?> ImportPlaylistFileAsync(
        string? presetPath,
        Func<Playlist, PlaylistViewModel> factory,
        Action<PlaylistViewModel> attachAndView)
    {
        var path = presetPath ?? (await _fileDialog.OpenFilesAsync(PlaylistFileFormats.OpenFilter)).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(path)) return null;

        var sourceFile = Path.GetFileName(path);
        var result = await _playlistFiles.ImportAsync(path).ConfigureAwait(true);

        if (result.AcceptedPaths.Count == 0)
        {
            return new PlaylistImportReport(sourceFile, null, false, 0,
                result.SkippedMissing, result.SkippedUnsupported, result.TotalEntries);
        }

        var tracks = await _scanner.ReadMetadataBatchAsync(result.AcceptedPaths).ConfigureAwait(true);
        if (tracks.Count == 0)
        {
            return new PlaylistImportReport(sourceFile, null, false, 0,
                result.SkippedMissing, result.SkippedUnsupported, result.TotalEntries);
        }

        var seed = new Playlist(
            Id: Guid.NewGuid().ToString(),
            Name: result.SuggestedName,
            Items: result.AcceptedPaths,
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off,
            SourceFolder: null);

        var vm = factory(seed);
        // 必须 ReplaceQueue：PlaylistViewModel 构造器会预填占位 Track，用真实元数据单次 Reset 覆盖。
        vm.ReplaceQueue(tracks);

        attachAndView(vm);

        return new PlaylistImportReport(sourceFile, result.SuggestedName, true, tracks.Count,
            result.SkippedMissing, result.SkippedUnsupported, result.TotalEntries);
    }

    /// <summary>同步加载缓存元数据并替换占位 Track；旧缓存缺 TrackNumber 时回读单文件补全。</summary>
    internal void ApplyCachedMetadataSync(PlaylistViewModel vm, string sourceFolder)
    {
        try
        {
            var normalized = Path.GetFullPath(sourceFolder);
            var cached = _cache.LoadAsync(normalized).GetAwaiter().GetResult();
            if (cached.Count == 0) return;

            var cacheDict = new Dictionary<string, LibraryCacheEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in cached)
                cacheDict[entry.FilePath] = entry;

            for (int i = 0; i < vm.Queue.Count; i++)
            {
                if (!cacheDict.TryGetValue(vm.Queue[i].FilePath, out var entry)) continue;

                var trackNumber = entry.TrackNumber;
                var discNumber = entry.DiscNumber;
                if (trackNumber is null)
                {
                    try
                    {
                        var full = ReadMetadataOnlyOrFallback(entry.FilePath);
                        trackNumber = full.TrackNumber;
                        discNumber ??= full.DiscNumber;
                    }
                    catch { /* 回读失败保持 null */ }
                }

                vm.Queue[i] = TrackFromEntry(entry) with
                {
                    TrackNumber = trackNumber,
                    DiscNumber = discNumber,
                };
            }
        }
        catch
        {
            // 缓存加载失败静默跳过，队列保持占位 Track
        }
    }

    /// <summary>
    /// 同步读取普通歌单元数据：优先走免封面 IMetadataOnlyTrackReader，未实现时回退 ReadAsync。
    /// 失败文件静默跳过，保持占位 Track。
    /// </summary>
    internal void LoadMetadataForNormalPlaylistSync(PlaylistViewModel vm)
    {
        for (int i = 0; i < vm.Queue.Count; i++)
        {
            try
            {
                var track = ReadMetadataOnlyOrFallback(vm.Queue[i].FilePath);
                if (track is not null)
                    vm.Queue[i] = track;
            }
            catch
            {
                // 文件损坏或不存在，保持占位 Track
            }
        }
    }

    private Track ReadMetadataOnlyOrFallback(string filePath)
        => (_metadataReader is IMetadataOnlyTrackReader fast
                ? fast.ReadMetadataOnlyAsync(filePath)
                : _metadataReader.ReadAsync(filePath))
            .GetAwaiter()
            .GetResult();

    internal Task RescanFolderBoundPlaylistsAsync(IReadOnlyList<PlaylistViewModel> playlists)
        => TrackFolderTaskAsync(async ct =>
        {
            foreach (var vm in playlists)
            {
                if (vm.SourceFolder is not { } sourceFolder)
                    continue;
                ct.ThrowIfCancellationRequested();
                await RescanSinglePlaylistAsync(vm, sourceFolder, ct).ConfigureAwait(false);
            }
        });

    internal Task RefreshPlaylistAsync(PlaylistViewModel? playlist)
    {
        if (playlist?.SourceFolder is not { } sourceFolder)
            return Task.CompletedTask;
        return TrackFolderTaskAsync(ct => RescanSinglePlaylistAsync(playlist, sourceFolder, ct));
    }

    internal async Task RescanSinglePlaylistAsync(
        PlaylistViewModel vm, string sourceFolder, CancellationToken ct)
    {
        var normalized = Path.GetFullPath(sourceFolder);
        _syncContext.Send(_ => { vm.IsScanning = true; vm.HasScanError = false; }, null);

        try
        {
            ct.ThrowIfCancellationRequested();
            using var lease = new LibraryScanLease(ct);
            var snapshot = await _rootScanner.ScanAsync(normalized, lease).ConfigureAwait(false);

            if (snapshot.IsUnavailable)
            {
                _syncContext.Send(_ => vm.HasScanError = true, null);
                return;
            }

            ct.ThrowIfCancellationRequested();
            _syncContext.Send(_ => ApplySnapshot(vm, snapshot, ct), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 容器关闭时放弃本轮刷新，不再改动队列。
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                _syncContext.Send(_ => vm.IsScanning = false, null);
        }
    }

    internal static void ApplySnapshot(
        PlaylistViewModel vm, LibraryRootSnapshot snapshot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var byPath = snapshot.Entries.ToDictionary(
            entry => TrackLocator.NormalizeKey(entry.FilePath), StringComparer.OrdinalIgnoreCase);

        vm.BeginQueueBatch();
        try
        {
            for (var i = vm.Queue.Count - 1; i >= 0; i--)
            {
                if (byPath.ContainsKey(TrackLocator.NormalizeKey(vm.Queue[i].FilePath))) continue;

                vm.Queue.RemoveAt(i);
                if (i == vm.CurrentIndex)
                    vm.CurrentIndex = -1;
                else if (i < vm.CurrentIndex)
                    vm.CurrentIndex--;
            }

            for (var i = 0; i < vm.Queue.Count; i++)
            {
                var path = TrackLocator.NormalizeKey(vm.Queue[i].FilePath);
                if (!byPath.TryGetValue(path, out var entry)) continue;

                var old = vm.Queue[i];
                var updated = TrackFromEntry(entry) with { FilePath = path, AlbumArt = old.AlbumArt };
                if (updated != old)
                    vm.Queue[i] = updated;
            }

            var present = new HashSet<string>(
                vm.Queue.Select(track => TrackLocator.NormalizeKey(track.FilePath)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var entry in snapshot.Entries)
            {
                var path = TrackLocator.NormalizeKey(entry.FilePath);
                if (present.Add(path))
                    vm.Queue.Add(TrackFromEntry(entry) with { FilePath = path });
            }
        }
        finally
        {
            vm.EndQueueBatch();
        }
    }

    internal static void ApplyCachedMetadataToPlaylist(
        PlaylistViewModel vm, IReadOnlyDictionary<string, LibraryCacheEntry> entries)
    {
        if (entries.Count == 0) return;

        vm.RunWithSuppressedCollectionRefresh(() =>
        {
            for (int i = 0; i < vm.Queue.Count; i++)
            {
                var old = vm.Queue[i];
                if (!entries.TryGetValue(old.FilePath, out var entry)) continue;
                vm.Queue[i] = TrackFromEntry(entry);
            }
        });
    }

    internal static Track TrackFromEntry(LibraryCacheEntry entry) => new(
        entry.FilePath, entry.Title, entry.Artist, entry.Album, entry.Genre,
        entry.Year, entry.SampleRate, null, entry.Duration, entry.TrackNumber,
        entry.DiscNumber);

    private void StopAcceptingTasks()
    {
        lock (_folderGate) _acceptingFolderTasks = false;
    }

    private async Task DrainAsync()
    {
        _folderLifetimeCts.Cancel();
        Task[] pending;
        lock (_folderGate)
            pending = _folderTasks.ToArray();

        foreach (var task in pending)
        {
            try { await task.ConfigureAwait(false); }
            catch { /* 关闭期间放弃在途文件夹任务 */ }
        }
    }

    private async Task ImportFolderCoreAsync(
        Func<Playlist, PlaylistViewModel> factory,
        Action<PlaylistViewModel> attachAndView,
        CancellationToken ct)
    {
        var folderPath = await _fileDialog.OpenFolderAsync().ConfigureAwait(true);
        if (folderPath is null) return;

        var normalized = LibraryPathNormalizer.Normalize(folderPath);
        if (normalized is null) return;

        using var lease = new LibraryScanLease(ct);
        var snapshot = await _rootScanner.ScanAsync(normalized, lease).ConfigureAwait(true);
        if (snapshot.IsUnavailable) return;

        var tracks = snapshot.Entries.Select(TrackFromEntry).ToArray();
        var folderName = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(folderName)) folderName = normalized;

        var seed = new Playlist(
            Id: Guid.NewGuid().ToString(),
            Name: folderName,
            Items: tracks.Select(t => t.FilePath).ToArray(),
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off,
            SourceFolder: normalized);

        var vm = factory(seed);
        vm.ReplaceQueue(tracks);

        attachAndView(vm);
    }

    private async Task RunFolderTaskAsync(
        Func<CancellationToken, Task> action, TaskCompletionSource completion)
    {
        try
        {
            await action(_folderLifetimeCts.Token).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException)
        {
            completion.TrySetCanceled();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
        finally
        {
            lock (_folderGate)
                _folderTasks.Remove(completion.Task);
        }
    }
}
