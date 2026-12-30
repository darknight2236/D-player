using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// Phase 49 外部启动与单实例跨进程参数协调器：
/// - 空参二次启动 0ms 即时唤醒主窗口；
/// - 150ms 滑动聚合窗口 + 600ms 突发封顶，将资源管理器多进程连续拉起合并为单批次起播；
/// - 方案 A 非污染播放：外部音频/CUE/文件夹进隐藏队列「外部打开」，不改动用户歌单；.m3u/.m3u8/.pls 导入新建普通歌单并起播首曲；
/// - 串行执行队列保证连续批次按确定顺序落地。
/// </summary>
internal sealed class ExternalLaunchCoordinator
{
    internal static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(150);
    internal static readonly TimeSpan MaxBurstCap = TimeSpan.FromMilliseconds(600);
    internal const string ExternalOpenContextName = "外部打开";

    private readonly PlaylistsViewModel _playlists;
    private readonly MiniPlayerSessionController _miniPlayer;
    private readonly Action _switchToPlaylistView;
    private readonly ILibraryScannerService? _scanner;
    private readonly TimeProvider _clock;
    private readonly ExternalOpenPathResolver _pathResolver;
    private readonly SynchronizationContext? _syncContext;
    private readonly ITimer _coalesceTimer;
    private readonly Lock _gate = new();
    private readonly List<string> _pendingArgs = [];
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly OneShotCleanup _cleanup = new();

    private long? _burstStartTimestamp;
    private bool _isInitialized;
    private bool _pendingEmptyWake;
    private volatile bool _disposed;
    private Task _executionTail = Task.CompletedTask;

    internal event Action<ExternalLaunchWakeAction>? WakeRequested;

    internal ExternalLaunchCoordinator(
        PlaylistsViewModel playlists,
        MiniPlayerSessionController miniPlayer,
        Action switchToPlaylistView,
        ILibraryScannerService? scanner = null,
        TimeProvider? clock = null,
        ExternalOpenPathResolver? pathResolver = null)
    {
        ArgumentNullException.ThrowIfNull(playlists);
        ArgumentNullException.ThrowIfNull(miniPlayer);
        ArgumentNullException.ThrowIfNull(switchToPlaylistView);

        _playlists = playlists;
        _miniPlayer = miniPlayer;
        _switchToPlaylistView = switchToPlaylistView;
        _scanner = scanner;
        _clock = clock ?? TimeProvider.System;
        _pathResolver = pathResolver ?? new ExternalOpenPathResolver();
        _syncContext = SynchronizationContext.Current;
        _coalesceTimer = _clock.CreateTimer(
            OnCoalesceTimerElapsed,
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
    }

    internal bool HasPendingTargets
    {
        get
        {
            string[] snapshot;
            lock (_gate)
            {
                if (_disposed || _pendingArgs.Count == 0)
                    return false;
                snapshot = [.. _pendingArgs];
            }

            return _pathResolver.ContainsAnyResolvableTarget(snapshot);
        }
    }

    internal Task PendingExecutionTask
    {
        get
        {
            lock (_gate)
                return _executionTail;
        }
    }

    internal void SubmitArguments(IReadOnlyList<string>? rawArgs)
    {
        bool raiseImmediateEmptyWake = false;
        string[]? immediateBatch = null;
        Task? previous = null;
        TaskCompletionSource? completion = null;

        lock (_gate)
        {
            if (_disposed)
                return;

            if (rawArgs is null || rawArgs.Count == 0)
            {
                if (!_isInitialized)
                {
                    if (_pendingArgs.Count == 0)
                        _pendingEmptyWake = true;
                }
                else if (_pendingArgs.Count == 0)
                {
                    raiseImmediateEmptyWake = true;
                }
            }
            else
            {
                int added = 0;
                for (int i = 0; i < rawArgs.Count; i++)
                {
                    if (rawArgs[i] is { } arg)
                    {
                        _pendingArgs.Add(arg);
                        added++;
                    }
                }

                if (added == 0)
                    return;

                _pendingEmptyWake = false;

                if (_isInitialized)
                {
                    var now = _clock.GetTimestamp();
                    _burstStartTimestamp ??= now;

                    var elapsed = _clock.GetElapsedTime(_burstStartTimestamp.Value, now);
                    var remainingCap = MaxBurstCap - elapsed;
                    if (remainingCap <= TimeSpan.Zero)
                    {
                        immediateBatch = DrainPendingArgsLocked();
                        EnqueueBatchExecutionLocked(out previous, out completion);
                    }
                    else
                    {
                        var delay = remainingCap < CoalesceWindow ? remainingCap : CoalesceWindow;
                        _coalesceTimer.Change(delay, Timeout.InfiniteTimeSpan);
                    }
                }
            }
        }

        if (raiseImmediateEmptyWake)
        {
            RunOnCapturedContext(() => RaiseWakeRequested(ExternalLaunchWakeAction.RestoreMainWindow));
            return;
        }

        if (immediateBatch is { Length: > 0 } && previous is not null && completion is not null)
            _ = RunSerializedBatchAsync(previous, completion, immediateBatch);
    }

    internal Task OnInitializedAsync()
    {
        string[] batch = [];
        bool shouldRaiseEmptyWake = false;
        Task? previous = null;
        TaskCompletionSource? completion = null;

        lock (_gate)
        {
            if (_disposed || _isInitialized)
                return Task.CompletedTask;

            _isInitialized = true;
            if (_pendingArgs.Count > 0)
            {
                batch = DrainPendingArgsLocked();
                EnqueueBatchExecutionLocked(out previous, out completion);
            }
            else if (_pendingEmptyWake)
            {
                _pendingEmptyWake = false;
                shouldRaiseEmptyWake = true;
            }
        }

        if (shouldRaiseEmptyWake)
        {
            RunOnCapturedContext(() => RaiseWakeRequested(ExternalLaunchWakeAction.RestoreMainWindow));
            return Task.CompletedTask;
        }

        if (batch.Length > 0 && previous is not null && completion is not null)
        {
            _ = RunSerializedBatchAsync(previous, completion, batch);
            return completion.Task;
        }

        return Task.CompletedTask;
    }

    internal Task CleanupAsync()
        => _cleanup.RunAsync(async () =>
        {
            Task tail;
            lock (_gate)
                tail = _executionTail;

            try
            {
                await tail.ConfigureAwait(false);
            }
            catch
            {
                // Execution errors are already isolated inside RunSerializedAsync.
            }
            finally
            {
                _lifetimeCts.Dispose();
            }
        }, onFirst: () =>
        {
            lock (_gate)
            {
                _disposed = true;
                _pendingArgs.Clear();
                _pendingEmptyWake = false;
                _burstStartTimestamp = null;
                _coalesceTimer.Dispose();
            }

            try { _lifetimeCts.Cancel(); }
            catch (ObjectDisposedException) { }
        });

    internal static ExternalLaunchWakeAction DecideWakeAction(
        bool playedAudio,
        bool importedPlaylist,
        bool isMiniPlayerOpen)
    {
        if (importedPlaylist)
            return ExternalLaunchWakeAction.RestoreMainWindow;
        if (playedAudio)
            return isMiniPlayerOpen
                ? ExternalLaunchWakeAction.KeepMiniPlayer
                : ExternalLaunchWakeAction.RestoreMainWindow;
        return ExternalLaunchWakeAction.None;
    }

    private void OnCoalesceTimerElapsed(object? state)
    {
        string[] batch;
        Task previous;
        TaskCompletionSource completion;

        lock (_gate)
        {
            if (_disposed || !_isInitialized || _pendingArgs.Count == 0)
                return;

            batch = DrainPendingArgsLocked();
            EnqueueBatchExecutionLocked(out previous, out completion);
        }

        if (batch.Length > 0)
            _ = RunSerializedBatchAsync(previous, completion, batch);
    }

    private string[] DrainPendingArgsLocked()
    {
        _coalesceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _burstStartTimestamp = null;
        if (_pendingArgs.Count == 0)
            return [];

        var snapshot = _pendingArgs.ToArray();
        _pendingArgs.Clear();
        return snapshot;
    }

    private void EnqueueBatchExecutionLocked(out Task previous, out TaskCompletionSource completion)
    {
        previous = _executionTail;
        completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _executionTail = completion.Task;
    }

    private async Task RunSerializedBatchAsync(Task previous, TaskCompletionSource completion, string[] rawArgs)
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            {
                // Previous task failure must not break subsequent batches.
            }

            if (_disposed)
                return;

            ExternalOpenResolvedBatch batch;
            try
            {
                batch = await ResolveBatchAsync(rawArgs).ConfigureAwait(false);
            }
            catch
            {
                // Path resolution / shutdown cancellation errors must never crash caller or timer threads.
                return;
            }

            if (!batch.HasAnyTargets || _disposed)
                return;

            if (_syncContext is not null && !ReferenceEquals(SynchronizationContext.Current, _syncContext))
            {
                await RunOnSyncContextAsync(() => ApplyResolvedBatchAsync(batch)).ConfigureAwait(false);
                return;
            }

            try
            {
                await ApplyResolvedBatchAsync(batch).ConfigureAwait(true);
            }
            catch
            {
                // External launch failures must never crash the caller.
            }
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    private Task<ExternalOpenResolvedBatch> ResolveBatchAsync(string[] rawArgs)
    {
        // 无同步上下文（如单元测试）或当前已在后台线程（如 TimeProvider 计时器回调）：直接同步解析。
        if (_syncContext is null || !ReferenceEquals(SynchronizationContext.Current, _syncContext))
            return Task.FromResult(_pathResolver.Resolve(rawArgs));

        // 当前位于捕获的 UI SynchronizationContext（如冷启动收尾）：切到线程池解析目录递归与 CUE，避免阻塞 UI 线程。
        return Task.Run(() => _pathResolver.Resolve(rawArgs), _lifetimeCts.Token);
    }

    private async Task RunOnSyncContextAsync(Func<Task> work)
    {
        int started = 0;
        var marshalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelReg = _lifetimeCts.Token.Register(() =>
        {
            if (Interlocked.Exchange(ref started, 1) == 0)
                marshalled.TrySetResult();
        });

        _syncContext!.Post(async _ =>
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
                return;

            try
            {
                if (!_disposed)
                    await work().ConfigureAwait(true);
            }
            catch
            {
                // External launch failures must never crash the UI dispatcher.
            }
            finally
            {
                marshalled.TrySetResult();
            }
        }, null);

        await marshalled.Task.ConfigureAwait(false);
    }

    private async Task ApplyResolvedBatchAsync(ExternalOpenResolvedBatch batch)
    {
        if (_disposed || !batch.HasAnyTargets)
            return;

        bool playedAudio = false;
        if (batch.PlayableTrackKeys.Count > 0)
        {
            var tracks = await ReadTracksAsync(batch.PlayableTrackKeys, _lifetimeCts.Token).ConfigureAwait(true);
            if (_disposed)
                return;

            if (tracks.Count > 0)
            {
                await _playlists.PlayLibraryTracksAsync(tracks, 0, ExternalOpenContextName).ConfigureAwait(true);
                playedAudio = true;
            }
        }

        if (_disposed)
            return;

        bool importedPlaylist = false;
        PlaylistViewModel? firstImportedNonEmpty = null;
        foreach (var playlistPath in batch.PlaylistFilePaths)
        {
            if (_disposed)
                return;

            var report = await _playlists.ImportPlaylistFileAsync(playlistPath).ConfigureAwait(true);
            if (report is { AnyImported: true })
            {
                importedPlaylist = true;
                if (firstImportedNonEmpty is null
                    && _playlists.ViewedPlaylist is { Queue.Count: > 0 } viewed)
                {
                    firstImportedNonEmpty = viewed;
                }
            }
        }

        if (_disposed)
            return;

        if (importedPlaylist)
        {
            _switchToPlaylistView();
            if (!playedAudio && firstImportedNonEmpty is not null)
                await _playlists.HandleDoubleClickPlay(firstImportedNonEmpty, 0).ConfigureAwait(true);
        }

        if (_disposed)
            return;

        var wakeAction = DecideWakeAction(playedAudio, importedPlaylist, _miniPlayer.IsOpen);
        if (wakeAction != ExternalLaunchWakeAction.None)
            RaiseWakeRequested(wakeAction);
    }

    private async Task<IReadOnlyList<Track>> ReadTracksAsync(
        IReadOnlyList<string> trackKeys,
        CancellationToken ct)
    {
        if (_scanner is not null)
            return await _scanner.ReadMetadataBatchAsync(trackKeys, ct).ConfigureAwait(true);

        var list = new List<Track>(trackKeys.Count);
        foreach (var key in trackKeys)
        {
            ct.ThrowIfCancellationRequested();
            var track = await _playlists.ReadTrackMetadataForResumeAsync(key).ConfigureAwait(true);
            list.Add(track);
        }

        return list;
    }

    private void RunOnCapturedContext(Action action)
    {
        if (_disposed)
            return;

        if (_syncContext is null || ReferenceEquals(SynchronizationContext.Current, _syncContext))
        {
            action();
            return;
        }

        _syncContext.Post(_ =>
        {
            if (!_disposed)
                action();
        }, null);
    }

    private void RaiseWakeRequested(ExternalLaunchWakeAction action)
    {
        if (!_disposed)
            WakeRequested?.Invoke(action);
    }
}
