using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.ViewModels;

/// <summary>多歌单容器宿主 —— 组合文件夹同步、临时插队播放与孤立无缝预装协作者。</summary>
public sealed partial class PlaylistsViewModel : ObservableObject, IUpNextPlaybackHost, IIsolatedGaplessHost
{
    private readonly Func<Playlist, PlaylistViewModel> _factory;
    private readonly IReplayGainService? _replayGainService;
    private readonly FolderPlaylistSyncCoordinator _folderSync;
    private readonly IsolatedGaplessCoordinator _isolatedGapless;
    private readonly UpNextPlaybackCoordinator _upNext;

    private bool _isHydrating;
    private int _stateChangedSuppressDepth;
    private PlaylistViewModel? _libraryPlayback;

    /// <summary>库播放队列的保留 Id；不在可见歌单集合中。</summary>
    public const string LibraryPlaybackId = "__library-playback__";

    private readonly BatchObservableCollection<PlaylistViewModel> _playlists = new();
    public ObservableCollection<PlaylistViewModel> Playlists => _playlists;
    [ObservableProperty] private PlaylistViewModel? _viewedPlaylist;
    [ObservableProperty] private string _currentPlaylistId = string.Empty;
    [ObservableProperty] private bool _shuffleEnabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RepeatActive))] private RepeatMode _repeatMode = RepeatMode.Off;

    public PlaylistViewModel? LibraryPlayback => _libraryPlayback;
    public bool IsLibraryPlaybackActive => _libraryPlayback is not null && CurrentPlaylistId == _libraryPlayback.Id;
    public PlaylistViewModel? CurrentPlaylist => _libraryPlayback?.Id == CurrentPlaylistId
        ? _libraryPlayback : Playlists.FirstOrDefault(p => p.Id == CurrentPlaylistId);
    public bool RepeatActive => RepeatMode != RepeatMode.Off;

    // —— 插队队列门面属性 ——
    public ObservableCollection<Track> UpNextTracks => _upNext.UpNextTracks;
    public Track? ActiveUpNextTrack { get => _upNext.ActiveUpNextTrack; set => _upNext.ActiveUpNextTrack = value; }
    public bool IsPlayingUpNext => _upNext.IsPlayingUpNext;
    public bool HasUpNextTracks => UpNextTracks.Count > 0;
    public int UpNextCount => UpNextTracks.Count;
    public string UpNextBadgeText => UpNextTracks.Count switch { <= 0 => string.Empty, <= 99 => UpNextTracks.Count.ToString(), _ => "99+" };
    public bool IsCurrentPlaylistEditableInDrawer => CurrentPlaylist is not null && ReferenceEquals(CurrentPlaylist, _libraryPlayback);
    public string CurrentPlaylistDisplayName => CurrentPlaylist?.Name ?? string.Empty;
    public string? PendingActiveUpNextPath => _upNext.PendingActiveUpNextPath;
    public bool CanNextTrack => _upNext.CanNextTrack;
    public bool CanPreviousTrack => _upNext.CanPreviousTrack;

    // —— 内部测试/协作门面 ——
    internal ISmartPlaylistController? SmartPlaylistController { get; set; }
    internal bool IsLoadingUpNextTrack => _upNext.IsLoadingUpNextTrack;
    internal Task PendingIsolatedGaplessPreloadTask => _isolatedGapless.PendingPreloadTask;
    internal int CurrentPlaybackEpoch => _upNext.CurrentPlaybackEpoch;
    internal int AcquirePlaybackEpoch() => _upNext.AcquirePlaybackEpoch();
    internal bool IsPlaybackEpochCurrent(int epoch) => _upNext.IsPlaybackEpochCurrent(epoch);
    internal void RefreshActiveGaplessNextTrack() => _isolatedGapless.RefreshActiveNextTrack();
    internal void ConsumeArmedUpNextTrack(Track? armedTrack, Track actualTrack) => _isolatedGapless.ConsumeArmedUpNextTrack(armedTrack, actualTrack);
    internal void UpdateActiveUpNextMetadata(Track actualTrack) => _isolatedGapless.UpdateActiveUpNextMetadata(actualTrack);
    internal Task<bool> TryPlayNextUpNextAsync(int skipCount = 0) => _upNext.TryPlayNextUpNextAsync(skipCount);
    internal Task ReplayActiveUpNextAsync() => _upNext.ReplayActiveUpNextAsync();
    internal Task PlayPrevFromUpNextAsync() => _upNext.PlayPrevFromUpNextAsync();
    internal void ClearActiveUpNextTrack() => _upNext.ClearActiveUpNextTrack();
    internal Task<Track> ReadTrackMetadataForResumeAsync(string filePath) => _upNext.ReadTrackMetadataForResumeAsync(filePath);
    internal Task RescanFolderBoundPlaylistsAsync() => _folderSync.RescanFolderBoundPlaylistsAsync(Playlists.ToArray());

    // —— 宿主接口显式实现 ——
    bool IUpNextPlaybackHost.IsHydrating => _isHydrating;
    void IUpNextPlaybackHost.RaiseStateChanged() => RaiseStateChanged();
    void IUpNextPlaybackHost.RefreshCommandStates() => RefreshUpNextCommandStates();
    void IUpNextPlaybackHost.OnActiveUpNextTrackChanged()
    {
        OnPropertyChanged(nameof(ActiveUpNextTrack));
        OnPropertyChanged(nameof(IsPlayingUpNext));
        RefreshUpNextCommandStates();
    }
    void IUpNextPlaybackHost.OnUpNextCollectionDerivedChanged()
    {
        OnPropertyChanged(nameof(HasUpNextTracks));
        OnPropertyChanged(nameof(UpNextCount));
        OnPropertyChanged(nameof(UpNextBadgeText));
        RefreshUpNextCommandStates();
    }
    IReadOnlyList<Track> IIsolatedGaplessHost.UpNextTracks => _upNext.UpNextTracks;
    Track? IIsolatedGaplessHost.PopUpNextAtQuietly(int index) => _upNext.PopUpNextAtQuietly(index);

    public event EventHandler? StateChanged;

    public PlaylistsViewModel(
        Func<Playlist, PlaylistViewModel> factory,
        IPlaybackService player,
        IFileDialogService fileDialog,
        ILibraryScannerService scanner,
        ILibraryCache cache,
        ITrackMetadataReader metadataReader,
        IPlaylistFileService playlistFiles,
        ILibraryRootScanner rootScanner,
        IReplayGainService? replayGainService = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(fileDialog);
        ArgumentNullException.ThrowIfNull(scanner);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(playlistFiles);
        ArgumentNullException.ThrowIfNull(rootScanner);

        _factory = factory;
        _replayGainService = replayGainService;
        var syncContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _folderSync = new FolderPlaylistSyncCoordinator(
            fileDialog, scanner, cache, metadataReader, playlistFiles, rootScanner, syncContext);
        _isolatedGapless = new IsolatedGaplessCoordinator(this, player, metadataReader, replayGainService);
        _upNext = new UpNextPlaybackCoordinator(this, _isolatedGapless, player, metadataReader, replayGainService);

        Playlists.CollectionChanged += OnPlaylistsCollectionChanged;
        _upNext.Initialize();
    }

    public Task CleanupAsync() => _folderSync.CleanupAsync(_upNext.Cleanup);

    /// <summary>启动时用持久化快照初始化容器；重复调用先清空并解绑旧歌单。</summary>
    public void Hydrate(QueueState snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (_libraryPlayback is not null) { UnhookPlaylistVm(_libraryPlayback); _libraryPlayback = null; }
        foreach (var vm in Playlists) UnhookPlaylistVm(vm);

        _stateChangedSuppressDepth++;
        try
        {
            var hydrated = new List<PlaylistViewModel>(snapshot.Playlists.Count);
            _upNext.HydrateUpNext(snapshot);
            foreach (var p in snapshot.Playlists)
            {
                var vm = _factory(p);
                if (p.SmartRule is not null) SmartPlaylistController?.SyncSmartPlaylistFlags(vm);
                else if (p.SourceFolder is { } sourceFolder) _folderSync.ApplyCachedMetadataSync(vm, sourceFolder);
                else _folderSync.LoadMetadataForNormalPlaylistSync(vm);
                HookPlaylistVm(vm);
                hydrated.Add(vm);
            }
            _playlists.ReplaceAll(hydrated);

            if (snapshot.LibraryPlayback is { } libraryPlayback)
            {
                _libraryPlayback = _factory(libraryPlayback);
                HookPlaylistVm(_libraryPlayback);
            }

            var matchId = _libraryPlayback?.Id == snapshot.CurrentPlaylistId
                || Playlists.Any(p => p.Id == snapshot.CurrentPlaylistId)
                || _upNext.ShouldPreserveIsolatedCurrentPlaylistId(snapshot)
                    ? snapshot.CurrentPlaylistId
                    : (Playlists.Count > 0 ? Playlists[0].Id : string.Empty);
            CurrentPlaylistId = matchId;
            ViewedPlaylist = Playlists.FirstOrDefault(p => p.Id == matchId) ?? Playlists.FirstOrDefault();

            _isHydrating = true;
            try { ShuffleEnabled = snapshot.ShuffleEnabled; RepeatMode = snapshot.RepeatMode; }
            finally { _isHydrating = false; }

            RecomputeIsActiveFlags();
            NotifyCurrentPlaylistDerivedProperties();
            RefreshUpNextCommandStates();
        }
        finally
        {
            _stateChangedSuppressDepth--;
        }
    }

    /// <summary>查找顺序：当前播放上下文 → 可见歌单 → 库播放队列。</summary>
    public (PlaylistViewModel Playlist, Track Track)? FindPlaylistTrackByPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        static Track? FindIn(PlaylistViewModel? vm, string path) => vm?.Queue.FirstOrDefault(
            t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));

        var current = CurrentPlaylist;
        if (current is not null && FindIn(current, filePath) is { } currentTrack)
            return (current, currentTrack);
        foreach (var vm in Playlists)
        {
            if (!ReferenceEquals(vm, current) && FindIn(vm, filePath) is { } track)
                return (vm, track);
        }
        if (_libraryPlayback is not null && !ReferenceEquals(_libraryPlayback, current) &&
            FindIn(_libraryPlayback, filePath) is { } libraryTrack)
            return (_libraryPlayback, libraryTrack);
        return null;
    }

    /// <summary>从库中播放：懒创建隐藏队列，替换内容并启动播放，不改变 ViewedPlaylist。</summary>
    public async Task PlayLibraryTracksAsync(IReadOnlyList<Track> tracks, int startIndex, string contextName)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (tracks.Count == 0) return;

        if (_libraryPlayback is null)
        {
            _libraryPlayback = _factory(new Playlist(
                LibraryPlaybackId, "音乐库播放", Array.Empty<string>(), -1, false, RepeatMode.Off));
            HookPlaylistVm(_libraryPlayback);
        }

        _libraryPlayback.Name = string.IsNullOrWhiteSpace(contextName) ? "音乐库播放" : contextName;
        ClearActiveUpNextTrack();

        _libraryPlayback.BeginQueueBatch();
        try { _libraryPlayback.CurrentIndex = -1; _libraryPlayback.ReplaceQueue(tracks); }
        finally { _libraryPlayback.EndQueueBatch(); }

        var index = Math.Clamp(startIndex, 0, tracks.Count - 1);
        await _libraryPlayback.PlayTrackAtCommand.ExecuteAsync(index).ConfigureAwait(true);
        OnPropertyChanged(nameof(IsLibraryPlaybackActive));
        NotifyCurrentPlaylistDerivedProperties();
        RefreshUpNextCommandStates();
    }

    public void ApplyCachedMetadataToLibraryPlayback(IReadOnlyDictionary<string, LibraryCacheEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (_libraryPlayback is not null)
            FolderPlaylistSyncCoordinator.ApplyCachedMetadataToPlaylist(_libraryPlayback, entries);
    }

    public void ApplyCachedMetadataToSmartPlaylists(IReadOnlyDictionary<string, LibraryCacheEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var vm in Playlists)
        {
            if (vm.IsSmartPlaylist)
                FolderPlaylistSyncCoordinator.ApplyCachedMetadataToPlaylist(vm, entries);
        }
    }

    public QueueState BuildSnapshot() => new()
    {
        Playlists = Playlists.Select(vm => vm.ToRecord()).ToArray(),
        CurrentPlaylistId = CurrentPlaylistId,
        ShuffleEnabled = ShuffleEnabled,
        RepeatMode = RepeatMode,
        LibraryPlayback = _libraryPlayback?.ToRecord(),
        UpNextItems = UpNextTracks.Count > 0 ? UpNextTracks.Select(t => t.FilePath).ToArray() : null,
        ActiveUpNextPath = ActiveUpNextTrack?.FilePath ?? PendingActiveUpNextPath,
    };

    /// <summary>两壳共用的双击播放入口。</summary>
    public async Task HandleDoubleClickPlay(PlaylistViewModel target, int index)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Id != CurrentPlaylistId) CurrentPlaylistId = target.Id;
        if (index >= 0 && index < target.Queue.Count)
            await target.PlayTrackAtCommand.ExecuteAsync(index).ConfigureAwait(true);
    }

    public bool AppendTracks(PlaylistViewModel target, IReadOnlyList<Track> tracks)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tracks);
        if (tracks.Count == 0 || !target.CanManualAppend || !Playlists.Contains(target)) return false;
        target.AddTracksRange(tracks);
        return true;
    }

    public PlaylistViewModel CreateSmartPlaylist(string? name, SmartPlaylistRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var normalized = SmartPlaylistPresetCatalog.NormalizeRule(rule);
        var resolvedName = string.IsNullOrWhiteSpace(name)
            ? SmartPlaylistPresetCatalog.FormatSuggestedName(normalized)
            : name.Trim();

        PlaylistViewModel vm;
        _stateChangedSuppressDepth++;
        try
        {
            vm = _factory(new Playlist(
                Guid.NewGuid().ToString(),
                resolvedName,
                Array.Empty<string>(),
                -1,
                false,
                RepeatMode.Off,
                SmartRule: normalized));
            vm.SmartRule = normalized;
            HookPlaylistVm(vm);
            Playlists.Add(vm);
            SmartPlaylistController?.SyncSmartPlaylistFlags(vm);
            SmartPlaylistController?.EvaluateImmediate(vm, keepCurrentTrack: false);
            ViewedPlaylist = vm;
        }
        finally
        {
            _stateChangedSuppressDepth--;
        }

        RaiseStateChanged();
        return vm;
    }

    public void UpdateSmartPlaylist(PlaylistViewModel target, string? newName, SmartPlaylistRule newRule)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(newRule);
        if (!target.IsSmartPlaylist || !Playlists.Contains(target)) return;

        var normalized = SmartPlaylistPresetCatalog.NormalizeRule(newRule);
        if (target.SmartRule is { } oldRule
            && oldRule.Preset == normalized.Preset
            && normalized.SortColumn is null
            && oldRule.SortColumn is not null)
        {
            normalized = normalized with
            {
                SortColumn = oldRule.SortColumn,
                SortDescending = oldRule.SortDescending,
            };
        }
        var resolvedName = string.IsNullOrWhiteSpace(newName)
            ? SmartPlaylistPresetCatalog.FormatSuggestedName(normalized)
            : newName.Trim();

        _stateChangedSuppressDepth++;
        try
        {
            target.Name = resolvedName;
            target.SmartRule = normalized;
            SmartPlaylistController?.SyncSmartPlaylistFlags(target);
            SmartPlaylistController?.EvaluateImmediate(target, keepCurrentTrack: true);
        }
        finally
        {
            _stateChangedSuppressDepth--;
        }

        RaiseStateChanged();
    }

    public PlaylistViewModel? CreatePlaylistWithTracks(string? name, IReadOnlyList<Track> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (tracks.Count == 0) return null;
        PlaylistViewModel vm;
        _stateChangedSuppressDepth++;
        try
        {
            vm = CreatePlaylistCore(name);
            vm.AddTracksRange(tracks);
        }
        finally
        {
            _stateChangedSuppressDepth--;
        }
        RaiseStateChanged();
        return vm;
    }

    public void EnqueueNext(IReadOnlyList<Track> tracks) => _upNext.EnqueueNext(tracks);
    public void EnqueueLast(IReadOnlyList<Track> tracks) => _upNext.EnqueueLast(tracks);
    public void HydrateUpNextMetadata(IReadOnlyDictionary<string, LibraryCacheEntry> cachedEntries) => _upNext.HydrateUpNextMetadata(cachedEntries);
    public void RestoreActiveUpNextTrack(Track? track) => _upNext.RestoreActiveUpNextTrack(track);
    public Task<PlaylistImportReport?> ImportPlaylistFileAsync(string? presetPath = null) => _folderSync.ImportPlaylistFileAsync(presetPath, _factory, AttachAndViewPlaylist);

    [RelayCommand] private void AddPlaylist(string? name) => ViewedPlaylist = CreatePlaylistCore(name);
    [RelayCommand] private Task ImportFolderAsync() => _folderSync.ImportFolderAsync(_factory, AttachAndViewPlaylist);
    [RelayCommand]
    private Task RefreshPlaylistAsync(PlaylistViewModel? playlist)
    {
        if (playlist is { IsSmartPlaylist: true })
        {
            SmartPlaylistController?.EvaluateImmediate(playlist, keepCurrentTrack: true);
            return Task.CompletedTask;
        }
        return _folderSync.RefreshPlaylistAsync(playlist);
    }
    [RelayCommand] private void MoveUpNextTracks(MoveTracksArgs? args) => _upNext.MoveUpNextTracks(args);
    [RelayCommand] private void RemoveUpNextTrack(int index) => _upNext.RemoveUpNextTrack(index);
    [RelayCommand] private void ClearUpNext() => _upNext.ClearUpNext();
    [RelayCommand] private Task PlayUpNextAtAsync(int index) => _upNext.PlayUpNextAtAsync(index);
    [RelayCommand(CanExecute = nameof(CanNextTrack))] private Task NextTrackAsync() => _upNext.NextTrackAsync();
    [RelayCommand(CanExecute = nameof(CanPreviousTrack))] private Task PrevTrackAsync() => _upNext.PrevTrackAsync();

    [RelayCommand]
    private void RemovePlaylists(IReadOnlyList<PlaylistViewModel>? targets)
    {
        var plan = PlaylistCollectionEditor.BuildRemovalPlan(
            Playlists, targets, ViewedPlaylist, CurrentPlaylistId);
        if (plan is null) return;

        _stateChangedSuppressDepth++;
        try
        {
            PlaylistCollectionEditor.RemoveItems(Playlists, plan.SortedIndices, UnhookPlaylistVm);
            if (plan.RemovedActive) _upNext.StopAndClearPlaybackForRemovedActivePlaylist();

            if (Playlists.Count == 0)
            {
                var rebuilt = CreatePlaylistCore("默认歌单");
                if (!IsLibraryPlaybackActive) CurrentPlaylistId = rebuilt.Id;
                ViewedPlaylist = rebuilt;
            }
            else
            {
                if (plan.RemovedActive) CurrentPlaylistId = string.Empty;
                if (plan.RemovedViewed)
                    ViewedPlaylist = Playlists[Math.Clamp(plan.RemainingViewedIndex, 0, Playlists.Count - 1)];
            }
        }
        finally { _stateChangedSuppressDepth--; }
        RaiseStateChanged();
    }

    [RelayCommand]
    private void RemovePlaylist(PlaylistViewModel? target)
    {
        if (target is not null) RemovePlaylists([target]);
    }

    [RelayCommand]
    private void RenamePlaylist((PlaylistViewModel? Target, string? NewName) args)
    {
        if (args.Target is null) return;
        var trimmed = string.IsNullOrWhiteSpace(args.NewName) ? args.Target.Name : args.NewName.Trim();
        if (trimmed != args.Target.Name) args.Target.Name = trimmed;
    }

    [RelayCommand]
    private void MovePlaylists((IReadOnlyList<int> SourceIndices, int TargetIndex) args)
    {
        bool moved = false;
        _stateChangedSuppressDepth++;
        try
        {
            if (PlaylistCollectionEditor.TryMoveItems(Playlists, args.SourceIndices, args.TargetIndex, out var moving))
            {
                moved = true;
                if (moving.Count == 1 || ViewedPlaylist is null)
                    ViewedPlaylist = moving[0];
            }
        }
        finally { _stateChangedSuppressDepth--; }
        if (moved) RaiseStateChanged();
    }

    [RelayCommand]
    private void MovePlaylist((int SourceIndex, int TargetIndex) args)
        => MovePlaylists(([args.SourceIndex], args.TargetIndex));

    [RelayCommand]
    private void ToggleShuffle()
    {
        var current = CurrentPlaylist;
        ViewedPlaylist?.ClearShuffleHistory();
        if (current is not null && !ReferenceEquals(current, ViewedPlaylist))
            current.ClearShuffleHistory();
        ShuffleEnabled = !ShuffleEnabled;
    }

    [RelayCommand]
    private void CycleRepeat() => RepeatMode = RepeatMode switch
    {
        RepeatMode.Off => RepeatMode.List,
        RepeatMode.List => RepeatMode.One,
        _ => RepeatMode.Off,
    };

    partial void OnShuffleEnabledChanged(bool value)
    {
        if (_isHydrating) return;
        bool preferAlbum = !IsPlayingUpNext
            && CurrentPlaylist is { HasCurrentTrack: true } current
            && current.ComputePreferAlbumGainForIndex(current.CurrentIndex);
        _replayGainService?.NotifyActiveContextChanged(preferAlbum);
        RefreshActiveGaplessNextTrack();
    }

    partial void OnRepeatModeChanged(RepeatMode value)
    {
        if (!_isHydrating) RefreshActiveGaplessNextTrack();
    }

    partial void OnCurrentPlaylistIdChanged(string value)
    {
        RecomputeIsActiveFlags();
        OnPropertyChanged(nameof(CurrentPlaylist));
        OnPropertyChanged(nameof(IsLibraryPlaybackActive));
        NotifyCurrentPlaylistDerivedProperties();
        RefreshUpNextCommandStates();
        RaiseStateChanged();
    }

    internal void RefreshUpNextCommandStates()
    {
        OnPropertyChanged(nameof(CanNextTrack));
        OnPropertyChanged(nameof(CanPreviousTrack));
        NextTrackCommand.NotifyCanExecuteChanged();
        PrevTrackCommand.NotifyCanExecuteChanged();
        CurrentPlaylist?.NotifyUpNextStateChanged();
    }

    private PlaylistViewModel CreatePlaylistCore(string? name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? "新歌单" : name.Trim();
        var vm = _factory(new Playlist(Guid.NewGuid().ToString(), trimmed, Array.Empty<string>(), -1, false, RepeatMode.Off));
        HookPlaylistVm(vm);
        Playlists.Add(vm);
        return vm;
    }

    private void AttachAndViewPlaylist(PlaylistViewModel vm)
    {
        HookPlaylistVm(vm);
        Playlists.Add(vm);
        ViewedPlaylist = vm;
    }

    private void RecomputeIsActiveFlags()
    {
        foreach (var vm in Playlists) vm.IsActivePlaylist = vm.Id == CurrentPlaylistId;
        if (_libraryPlayback is not null) _libraryPlayback.IsActivePlaylist = _libraryPlayback.Id == CurrentPlaylistId;
    }

    private void NotifyCurrentPlaylistDerivedProperties()
    {
        OnPropertyChanged(nameof(IsCurrentPlaylistEditableInDrawer));
        OnPropertyChanged(nameof(CurrentPlaylistDisplayName));
    }

    private void HookPlaylistVm(PlaylistViewModel vm)
    {
        vm.Container = this;
        vm.PropertyChanged += OnPlaylistVmPropertyChanged;
        vm.Queue.CollectionChanged += OnPlaylistTracksChanged;
    }

    private void UnhookPlaylistVm(PlaylistViewModel vm)
    {
        vm.PropertyChanged -= OnPlaylistVmPropertyChanged;
        vm.Queue.CollectionChanged -= OnPlaylistTracksChanged;
        vm.CancelGaplessForExternalPlay(clearPlayer: false);
        vm.IsActivePlaylist = false;
        vm.Cleanup();
    }

    private void OnPlaylistVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaylistViewModel.IsActivePlaylist)
            or nameof(PlaylistViewModel.IsCurrentTrackHighlighted)
            or nameof(PlaylistViewModel.SortColumn)
            or nameof(PlaylistViewModel.SortDirection)) return;
        if (ReferenceEquals(sender, CurrentPlaylist))
        {
            if (e.PropertyName == nameof(PlaylistViewModel.Name))
                OnPropertyChanged(nameof(CurrentPlaylistDisplayName));
            else if (e.PropertyName is nameof(PlaylistViewModel.CurrentIndex) or nameof(PlaylistViewModel.HasCurrentTrack))
                RefreshUpNextCommandStates();
        }
        RaiseStateChanged();
    }

    private void OnPlaylistTracksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, CurrentPlaylist?.Queue)) RefreshUpNextCommandStates();
        RaiseStateChanged();
    }

    private void OnPlaylistsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(CurrentPlaylist));
        NotifyCurrentPlaylistDerivedProperties();
        RefreshUpNextCommandStates();
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        if (_stateChangedSuppressDepth == 0)
            StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
