using DPlayer.Models;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class NowPlayingSessionControllerTests
{
    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }

    private static (NowPlayingSessionController Controller, FakeTimeProvider Clock) CreateEligibleController(
        int idleSeconds = 180,
        bool enabled = true)
    {
        var clock = new FakeTimeProvider();
        var controller = new NowPlayingSessionController(clock);
        controller.ConfigureAutoOpen(enabled, idleSeconds);
        controller.UpdateHostEligibility(
            isWindowActiveAndVisible: true,
            hasModalOrPopupBlocking: false,
            isPlayQueueOpen: false,
            isPlayingWithTrack: true);
        return (controller, clock);
    }

    [Fact]
    public void ManualOpenToggleFullscreenAndClose_ManageStateAndNotifications()
    {
        var clock = new FakeTimeProvider();
        var controller = new NowPlayingSessionController(clock);
        var stateChanges = 0;
        controller.StateChanged += () => stateChanges++;

        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsOpen);
        Assert.False(controller.IsFullscreen);

        controller.ToggleManual();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsOpen);
        Assert.False(controller.IsFullscreen);
        Assert.Equal(1, stateChanges);

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);
        Assert.Equal(2, stateChanges);

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.False(controller.IsFullscreen);
        Assert.Equal(3, stateChanges);

        controller.ToggleFullscreen();
        Assert.True(controller.IsFullscreen);
        controller.Close();
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsOpen);
        Assert.False(controller.IsFullscreen);

        // Calling F11 from Closed enters Manual fullscreen directly;
        // pressing F11 a second time exits directly back to Closed (main UI).
        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsOpen);
        Assert.False(controller.IsFullscreen);

        // Entering fullscreen from Closed and closing via ToggleManual also resets cleanly.
        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);
        controller.ToggleManual();
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsFullscreen);

        // Redundant Close does not raise StateChanged.
        var beforeRedundantClose = stateChanges;
        controller.Close();
        Assert.Equal(beforeRedundantClose, stateChanges);
    }

    [Fact]
    public void ToggleFullscreen_SymmetricReturnDependsOnWhetherEnteredFromClosedOrInWindowManual()
    {
        var controller = new NowPlayingSessionController(new FakeTimeProvider());

        // Path 1: Closed -> F11 (true fullscreen) -> F11 => directly back to Closed
        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsFullscreen);

        // Path 2: Closed -> OpenManual (in-window) -> F11 (fullscreen) -> F11 => back to in-window Manual
        controller.OpenManual(fullscreen: false);
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.False(controller.IsFullscreen);

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.False(controller.IsFullscreen);
    }

    [Theory]
    [InlineData(false, true, false, false, true)]
    [InlineData(true, false, false, false, true)]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, true, false, true, true)]
    [InlineData(true, true, false, false, false)]
    public void IdleEligibility_WhenAnyConditionIsFalse_DoesNotAutoOpenAndResetsCountdown(
        bool enabled,
        bool isWindowActiveAndVisible,
        bool hasModalOrPopupBlocking,
        bool isPlayQueueOpen,
        bool isPlayingWithTrack)
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 60, enabled: true);
        clock.Advance(TimeSpan.FromSeconds(50));

        if (!enabled)
            controller.ConfigureAutoOpen(false, 60);
        controller.UpdateHostEligibility(
            isWindowActiveAndVisible,
            hasModalOrPopupBlocking,
            isPlayQueueOpen,
            isPlayingWithTrack);

        clock.Advance(TimeSpan.FromSeconds(120));
        Assert.False(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);

        // Re-enabling all conditions starts a fresh 60s countdown rather than firing immediately.
        if (!enabled)
            controller.ConfigureAutoOpen(true, 60);
        controller.UpdateHostEligibility(true, false, false, true);

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);
        Assert.False(controller.IsFullscreen);
    }

    [Fact]
    public void PointerJitterUnder2DipDoesNotResetIdle_MoveAtOrOver2DipResetsIdle()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 60);
        Assert.False(controller.NotifyPointerMoved(100, 100));

        clock.Advance(TimeSpan.FromSeconds(40));
        // 1.5 DIP jitter should NOT reset idle accumulation.
        Assert.False(controller.NotifyPointerMoved(101.5, 100));

        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        // Now verify >= 2 DIP resets countdown.
        var (controller2, clock2) = CreateEligibleController(idleSeconds: 60);
        Assert.False(controller2.NotifyPointerMoved(100, 100));

        clock2.Advance(TimeSpan.FromSeconds(50));
        Assert.False(controller2.NotifyPointerMoved(102.0, 100));

        clock2.Advance(TimeSpan.FromSeconds(59));
        Assert.False(controller2.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.Closed, controller2.OpenMode);

        clock2.Advance(TimeSpan.FromSeconds(1));
        Assert.True(controller2.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller2.OpenMode);
    }

    [Fact]
    public void AutoIdle_EofStopsPlayback_StaysOpenUntilUserInput()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        controller.UpdateHostEligibility(
            isWindowActiveAndVisible: true,
            hasModalOrPopupBlocking: false,
            isPlayQueueOpen: false,
            isPlayingWithTrack: false);

        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);
        Assert.True(controller.IsOpen);
    }

    [Fact]
    public void AutoIdle_PointerDrift8DipStaysOpen_Move12Point5DipClosesWithoutSwallowing()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        controller.NotifyPointerMoved(100, 100);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        Assert.False(controller.NotifyPointerMoved(108, 100));
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        Assert.False(controller.NotifyPointerMoved(112.5, 100));
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
    }

    [Fact]
    public void AutoIdle_SetAutoIdlePointerAnchorOverridesInitialAnchor()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        // No prior pointer move before entering AutoIdle.
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        controller.SetAutoIdlePointerAnchor(500, 300);

        Assert.False(controller.NotifyPointerMoved(508, 300));
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        Assert.False(controller.NotifyPointerMoved(512.5, 300));
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
    }

    [Fact]
    public void AutoIdle_FirstPointerMoveSetsAnchorWhenNoPriorCoordinateExists()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        Assert.False(controller.NotifyPointerMoved(400, 400));
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        Assert.False(controller.NotifyPointerMoved(408, 400));
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        Assert.False(controller.NotifyPointerMoved(412.5, 400));
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
    }

    [Fact]
    public void NotifyUserInput_SwallowsWakeInputInAutoIdle_IgnoresMediaTransportKeys()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());

        // Hardware media keys must NOT wake/exit AutoIdle and must return false.
        Assert.False(controller.NotifyUserInput(isMediaTransportKey: true));
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        // Normal key/click wakes/closes AutoIdle and returns true so caller swallows it.
        Assert.True(controller.NotifyUserInput());
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);

        // Media key in Closed does NOT reset idle countdown.
        clock.Advance(TimeSpan.FromSeconds(25));
        Assert.False(controller.NotifyUserInput(isMediaTransportKey: true));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);
    }

    [Fact]
    public void NotifyUserInput_InClosedResetsIdle_InManualReturnsFalse()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 60);
        clock.Advance(TimeSpan.FromSeconds(50));
        Assert.False(controller.NotifyUserInput());

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(controller.EvaluateIdleTick());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        controller.OpenManual(fullscreen: true);
        Assert.False(controller.NotifyUserInput());
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);
    }

    [Fact]
    public void ManualSession_NeverDowngradedByIdleTick_AndModalOnlyClosesAutoIdle()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        controller.OpenManual(fullscreen: true);
        clock.Advance(TimeSpan.FromSeconds(120));

        Assert.False(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);

        // Modal popup leaves Manual open.
        controller.UpdateHostEligibility(true, hasModalOrPopupBlocking: true, false, true);
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);

        // Close, clear modal, enter AutoIdle, then modal closes AutoIdle.
        controller.Close();
        controller.UpdateHostEligibility(true, hasModalOrPopupBlocking: false, false, true);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        var changes = 0;
        controller.StateChanged += () => changes++;
        controller.UpdateHostEligibility(true, hasModalOrPopupBlocking: true, false, true);
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsFullscreen);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void ToggleFullscreen_InAutoIdle_ClosesInsteadOfEnteringFullscreen()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(controller.EvaluateIdleTick());

        controller.ToggleFullscreen();
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsFullscreen);
    }

    [Fact]
    public void ConfigureAutoOpen_NormalizesInvalidValues_LiveUpdatesAndClosesAutoIdleWhenDisabled()
    {
        var (controller, clock) = CreateEligibleController(idleSeconds: 30, enabled: true);
        var stateChanges = 0;
        controller.StateChanged += () => stateChanges++;

        controller.ConfigureAutoOpen(true, 999);
        Assert.Equal(180, controller.AutoOpenIdleSeconds);
        Assert.True(controller.AutoOpenEnabled);
        Assert.Equal(1, stateChanges);

        clock.Advance(TimeSpan.FromSeconds(179));
        Assert.False(controller.EvaluateIdleTick());
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(controller.EvaluateIdleTick());
        Assert.Equal(NowPlayingOpenMode.AutoIdle, controller.OpenMode);

        // Disabling while AutoIdle closes AutoIdle and raises StateChanged.
        var beforeDisable = stateChanges;
        controller.ConfigureAutoOpen(false, -30);
        Assert.False(controller.AutoOpenEnabled);
        Assert.Equal(180, controller.AutoOpenIdleSeconds);
        Assert.Equal(NowPlayingOpenMode.Closed, controller.OpenMode);
        Assert.False(controller.IsFullscreen);
        Assert.Equal(beforeDisable + 1, stateChanges);

        // Disabling while Manual leaves Manual open and still updates config/notifies.
        controller.ConfigureAutoOpen(true, 60);
        controller.OpenManual(fullscreen: true);
        var beforeDisableInManual = stateChanges;
        controller.ConfigureAutoOpen(false, 0);
        Assert.False(controller.AutoOpenEnabled);
        Assert.Equal(180, controller.AutoOpenIdleSeconds);
        Assert.Equal(NowPlayingOpenMode.Manual, controller.OpenMode);
        Assert.True(controller.IsFullscreen);
        Assert.Equal(beforeDisableInManual + 1, stateChanges);
    }
}
