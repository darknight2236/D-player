using DPlayer.Configuration;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>设置弹窗实时预览与取消回滚使用的迷你悬浮窗状态快照。</summary>
public readonly record struct MiniPlayerDialogSnapshot(
    bool AutoOpenOnMinimize,
    double? Left,
    double? Top);

/// <summary>迷你悬浮窗互斥接力状态机与持久化协调器（无 WPF 依赖，无后台计时器）。</summary>
public sealed class MiniPlayerSessionController
{
    private readonly ISettingsPersistence _persistence;
    private double? _persistedLeft;
    private double? _persistedTop;

    public MiniPlayerSessionController(ISettingsPersistence persistence)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        _persistence = persistence;
    }

    public bool IsOpen { get; private set; }

    public bool AutoOpenOnMinimize { get; private set; }

    public double? SavedLeft { get; private set; }

    public double? SavedTop { get; private set; }

    public event Action? StateChanged;

    public event Action? BoundsResetRequested;

    public event Action? MinimizeMainWindowRequested;

    public event Action? RestoreMainWindowRequested;

    public void Initialize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        IsOpen = false;
        AutoOpenOnMinimize = settings.MiniPlayerAutoOpenOnMinimize;
        SavedLeft = SanitizeCoord(settings.MiniPlayerLeft);
        SavedTop = SanitizeCoord(settings.MiniPlayerTop);
        _persistedLeft = SavedLeft;
        _persistedTop = SavedTop;

        StateChanged?.Invoke();
    }

    public void SetAutoOpenOnMinimize(bool enabled)
    {
        if (AutoOpenOnMinimize == enabled)
            return;

        AutoOpenOnMinimize = enabled;
        StateChanged?.Invoke();
        Persist(s => s with { MiniPlayerAutoOpenOnMinimize = enabled });
    }

    public void EnterMiniMode()
    {
        if (!IsOpen)
        {
            IsOpen = true;
            StateChanged?.Invoke();
        }

        MinimizeMainWindowRequested?.Invoke();
    }

    public void NotifyMainWindowMinimized(bool isProgrammaticForMiniMode, bool hasBlockingModal)
    {
        if (isProgrammaticForMiniMode)
            return;

        if (AutoOpenOnMinimize && !hasBlockingModal && !IsOpen)
        {
            IsOpen = true;
            StateChanged?.Invoke();
        }
    }

    public void NotifyMainWindowRestored()
    {
        if (!IsOpen)
            return;

        IsOpen = false;
        StateChanged?.Invoke();
    }

    public void ExitMiniModeAndRestoreMainWindow()
    {
        if (IsOpen)
        {
            IsOpen = false;
            StateChanged?.Invoke();
        }

        RestoreMainWindowRequested?.Invoke();
    }

    public void DismissMiniWindow()
    {
        if (!IsOpen)
            return;

        IsOpen = false;
        StateChanged?.Invoke();
    }

    public void ToggleMiniMode()
    {
        if (IsOpen)
            DismissMiniWindow();
        else
            EnterMiniMode();
    }

    public void UpdateSavedPosition(double? left, double? top, bool persist = true)
    {
        var nextLeft = SanitizeCoord(left);
        var nextTop = SanitizeCoord(top);
        var memoryChanged = SavedLeft != nextLeft || SavedTop != nextTop;
        var persistedChanged = _persistedLeft != nextLeft || _persistedTop != nextTop;

        SavedLeft = nextLeft;
        SavedTop = nextTop;

        if (!persist)
            return;

        if (!memoryChanged && !persistedChanged)
            return;

        _persistedLeft = nextLeft;
        _persistedTop = nextTop;
        Persist(s => s with
        {
            MiniPlayerLeft = nextLeft,
            MiniPlayerTop = nextTop,
        });
    }

    public MiniPlayerDialogSnapshot CaptureSnapshot()
        => new(AutoOpenOnMinimize, SavedLeft, SavedTop);

    public void PreviewSettings(bool autoOpenOnMinimize, bool resetPosition = false)
        => ApplyTransientSettings(autoOpenOnMinimize, resetPosition, syncPersistedTracker: false);

    public void RestoreSnapshot(MiniPlayerDialogSnapshot snapshot)
    {
        var nextLeft = SanitizeCoord(snapshot.Left);
        var nextTop = SanitizeCoord(snapshot.Top);
        var boundsChanged = SavedLeft != nextLeft || SavedTop != nextTop;

        AutoOpenOnMinimize = snapshot.AutoOpenOnMinimize;
        SavedLeft = nextLeft;
        SavedTop = nextTop;

        if (boundsChanged)
            BoundsResetRequested?.Invoke();

        StateChanged?.Invoke();
    }

    public void ApplySavedSettings(bool autoOpenOnMinimize, bool resetPosition)
        => ApplyTransientSettings(autoOpenOnMinimize, resetPosition, syncPersistedTracker: true);

    private void ApplyTransientSettings(bool autoOpenOnMinimize, bool resetPosition, bool syncPersistedTracker)
    {
        AutoOpenOnMinimize = autoOpenOnMinimize;

        if (resetPosition)
        {
            SavedLeft = null;
            SavedTop = null;
            if (syncPersistedTracker)
            {
                _persistedLeft = null;
                _persistedTop = null;
            }

            BoundsResetRequested?.Invoke();
        }
        else if (syncPersistedTracker)
        {
            _persistedLeft = SavedLeft;
            _persistedTop = SavedTop;
        }

        StateChanged?.Invoke();
    }

    private void Persist(Func<AppSettings, AppSettings> mutator) => _ = PersistCoreAsync(mutator);

    private async Task PersistCoreAsync(Func<AppSettings, AppSettings> mutator)
    {
        try
        {
            await _persistence.UpdateAsync(mutator).ConfigureAwait(false);
        }
        catch
        {
            // Persistence failures must not disrupt floating mini player runtime updates.
        }
    }

    private static double? SanitizeCoord(double? value)
        => value is double d && double.IsFinite(d) ? d : null;
}
