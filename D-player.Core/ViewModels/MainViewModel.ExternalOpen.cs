using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

public sealed partial class MainViewModel
{
    private ExternalLaunchCoordinator _externalLaunch = null!;

    public bool HasPendingExternalOpenTargets => _externalLaunch.HasPendingTargets;

    public Task PendingExternalLaunchTask => _externalLaunch.PendingExecutionTask;

    public event Action<ExternalLaunchWakeAction>? ExternalLaunchWakeRequested;

    public void SubmitExternalLaunchArguments(IReadOnlyList<string>? rawArgs)
        => _externalLaunch.SubmitArguments(rawArgs);

    private void InitializeExternalLaunch(TimeProvider timeProvider, ILibraryScannerService? scanner)
    {
        _externalLaunch = new ExternalLaunchCoordinator(
            Playlists,
            MiniPlayer,
            ShowPlaylist,
            scanner,
            timeProvider);
        _externalLaunch.WakeRequested += OnExternalLaunchWakeRequested;
    }

    private Task OnInitializedExternalLaunchAsync()
        => _externalLaunch.OnInitializedAsync();

    private Task CleanupExternalLaunchAsync()
    {
        _externalLaunch.WakeRequested -= OnExternalLaunchWakeRequested;
        return _externalLaunch.CleanupAsync();
    }

    private void OnExternalLaunchWakeRequested(ExternalLaunchWakeAction action)
        => ExternalLaunchWakeRequested?.Invoke(action);
}
