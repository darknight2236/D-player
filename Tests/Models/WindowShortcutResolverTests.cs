using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class WindowShortcutResolverTests
{
    private static ShortcutFocusContext DefaultContext(
        bool isBlockedByModalOrMenu = false,
        bool isTextInputFocused = false,
        bool isSliderFocused = false,
        bool isSpaceConsumerFocused = false,
        bool isLibraryViewActive = false,
        bool isRepeat = false,
        bool isPlayQueueOpen = false,
        bool isNowPlayingOpen = false,
        bool isPlaylistFilterExpanded = false)
        => new(
            IsBlockedByModalOrMenu: isBlockedByModalOrMenu,
            IsTextInputFocused: isTextInputFocused,
            IsSliderFocused: isSliderFocused,
            IsSpaceConsumerFocused: isSpaceConsumerFocused,
            IsLibraryViewActive: isLibraryViewActive,
            IsRepeat: isRepeat,
            IsPlayQueueOpen: isPlayQueueOpen,
            IsNowPlayingOpen: isNowPlayingOpen,
            IsPlaylistFilterExpanded: isPlaylistFilterExpanded);

    [Theory]
    [InlineData(ShortcutKey.Space, ShortcutModifiers.None, false, WindowShortcutAction.TogglePlayPause)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.None, false, WindowShortcutAction.SeekBackward)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.None, false, WindowShortcutAction.SeekForward)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.Control, false, WindowShortcutAction.PreviousTrack)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.Control, false, WindowShortcutAction.NextTrack)]
    [InlineData(ShortcutKey.Up, ShortcutModifiers.Control, false, WindowShortcutAction.VolumeUp)]
    [InlineData(ShortcutKey.Down, ShortcutModifiers.Control, false, WindowShortcutAction.VolumeDown)]
    [InlineData(ShortcutKey.M, ShortcutModifiers.Control, false, WindowShortcutAction.ToggleMute)]
    [InlineData(ShortcutKey.F, ShortcutModifiers.Control, true, WindowShortcutAction.FocusLibrarySearch)]
    [InlineData(ShortcutKey.F, ShortcutModifiers.Control, false, WindowShortcutAction.FocusPlaylistFilter)]
    [InlineData(ShortcutKey.J, ShortcutModifiers.Control, false, WindowShortcutAction.LocateCurrentTrack)]
    [InlineData(ShortcutKey.Comma, ShortcutModifiers.Control, false, WindowShortcutAction.OpenSettings)]
    public void Resolve_DefaultFocus_MapsAllNineShortcutsAccurately(
        ShortcutKey key,
        ShortcutModifiers modifiers,
        bool isLibraryViewActive,
        WindowShortcutAction expected)
    {
        var actual = WindowShortcutResolver.Resolve(
            key, modifiers, DefaultContext(isLibraryViewActive: isLibraryViewActive));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.None, WindowShortcutAction.SeekBackward)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.None, WindowShortcutAction.SeekForward)]
    [InlineData(ShortcutKey.Up, ShortcutModifiers.Control, WindowShortcutAction.VolumeUp)]
    [InlineData(ShortcutKey.Down, ShortcutModifiers.Control, WindowShortcutAction.VolumeDown)]
    [InlineData(ShortcutKey.Space, ShortcutModifiers.None, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.Control, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.Control, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.M, ShortcutModifiers.Control, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.F, ShortcutModifiers.Control, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Comma, ShortcutModifiers.Control, WindowShortcutAction.None)]
    public void Resolve_RepeatKeyPolicy_AllowsOnlySeekAndVolume_BlocksTogglesAndTrackSkips(
        ShortcutKey key,
        ShortcutModifiers modifiers,
        WindowShortcutAction expected)
    {
        var actual = WindowShortcutResolver.Resolve(
            key, modifiers, DefaultContext(isLibraryViewActive: true, isRepeat: true));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(ShortcutKey.Space, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.Space, ShortcutModifiers.Shift)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.Alt)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.Control | ShortcutModifiers.Shift)]
    [InlineData(ShortcutKey.Up, ShortcutModifiers.None)]
    [InlineData(ShortcutKey.Down, ShortcutModifiers.None)]
    public void Resolve_UnexpectedModifiers_ReturnNoneToPreserveListSelectionAndSystemCombos(
        ShortcutKey key,
        ShortcutModifiers modifiers)
    {
        var actual = WindowShortcutResolver.Resolve(
            key, modifiers, DefaultContext(isLibraryViewActive: true));
        Assert.Equal(WindowShortcutAction.None, actual);
    }

    [Theory]
    [InlineData(ShortcutKey.Space, ShortcutModifiers.None)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.None)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.None)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.Up, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.Down, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.M, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.F, ShortcutModifiers.Control)]
    [InlineData(ShortcutKey.Comma, ShortcutModifiers.Control)]
    public void Resolve_WhenBlockedByModalOrMenu_BlocksEveryShortcut(
        ShortcutKey key,
        ShortcutModifiers modifiers)
    {
        var actual = WindowShortcutResolver.Resolve(
            key, modifiers, DefaultContext(isBlockedByModalOrMenu: true, isLibraryViewActive: true));
        Assert.Equal(WindowShortcutAction.None, actual);
    }

    [Theory]
    [InlineData(ShortcutKey.Space, ShortcutModifiers.None, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.None, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.None, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Left, ShortcutModifiers.Control, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Right, ShortcutModifiers.Control, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Up, ShortcutModifiers.Control, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.Down, ShortcutModifiers.Control, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.M, ShortcutModifiers.Control, true, WindowShortcutAction.None)]
    [InlineData(ShortcutKey.F, ShortcutModifiers.Control, true, WindowShortcutAction.FocusLibrarySearch)]
    [InlineData(ShortcutKey.F, ShortcutModifiers.Control, false, WindowShortcutAction.FocusPlaylistFilter)]
    [InlineData(ShortcutKey.Comma, ShortcutModifiers.Control, true, WindowShortcutAction.OpenSettings)]
    public void Resolve_WhenTextInputFocused_BlocksTransportAndWordJump_AllowingOnlySearchAndSettings(
        ShortcutKey key,
        ShortcutModifiers modifiers,
        bool isLibraryViewActive,
        WindowShortcutAction expected)
    {
        var actual = WindowShortcutResolver.Resolve(
            key, modifiers, DefaultContext(isTextInputFocused: true, isLibraryViewActive: isLibraryViewActive));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Resolve_WhenSliderOrSpaceConsumerFocused_BlocksOnlyConflictingKeys()
    {
        var sliderCtx = DefaultContext(isSliderFocused: true);
        Assert.Equal(WindowShortcutAction.None, WindowShortcutResolver.Resolve(ShortcutKey.Space, ShortcutModifiers.None, sliderCtx));
        Assert.Equal(WindowShortcutAction.None, WindowShortcutResolver.Resolve(ShortcutKey.Left, ShortcutModifiers.None, sliderCtx));
        Assert.Equal(WindowShortcutAction.None, WindowShortcutResolver.Resolve(ShortcutKey.Right, ShortcutModifiers.None, sliderCtx));
        Assert.Equal(WindowShortcutAction.PreviousTrack, WindowShortcutResolver.Resolve(ShortcutKey.Left, ShortcutModifiers.Control, sliderCtx));
        Assert.Equal(WindowShortcutAction.VolumeUp, WindowShortcutResolver.Resolve(ShortcutKey.Up, ShortcutModifiers.Control, sliderCtx));
        Assert.Equal(WindowShortcutAction.ToggleMute, WindowShortcutResolver.Resolve(ShortcutKey.M, ShortcutModifiers.Control, sliderCtx));

        var buttonCtx = DefaultContext(isSpaceConsumerFocused: true);
        Assert.Equal(WindowShortcutAction.None, WindowShortcutResolver.Resolve(ShortcutKey.Space, ShortcutModifiers.None, buttonCtx));
        Assert.Equal(WindowShortcutAction.SeekBackward, WindowShortcutResolver.Resolve(ShortcutKey.Left, ShortcutModifiers.None, buttonCtx));
        Assert.Equal(WindowShortcutAction.SeekForward, WindowShortcutResolver.Resolve(ShortcutKey.Right, ShortcutModifiers.None, buttonCtx));
        Assert.Equal(WindowShortcutAction.PreviousTrack, WindowShortcutResolver.Resolve(ShortcutKey.Left, ShortcutModifiers.Control, buttonCtx));
    }

    [Fact]
    public void Resolve_PlayQueueShortcuts_HandleCtrlLAndEscapeWithDrawerAndTextFocus()
    {
        // Ctrl+L: 正常与搜索框聚焦时均允许，连发和模态阻断时拦截
        Assert.Equal(WindowShortcutAction.TogglePlayQueue,
            WindowShortcutResolver.Resolve(ShortcutKey.L, ShortcutModifiers.Control, DefaultContext()));
        Assert.Equal(WindowShortcutAction.TogglePlayQueue,
            WindowShortcutResolver.Resolve(ShortcutKey.L, ShortcutModifiers.Control, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.L, ShortcutModifiers.Control, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.L, ShortcutModifiers.Control, DefaultContext(isBlockedByModalOrMenu: true)));

        // Esc: 仅抽屉打开时关闭抽屉（即便焦点仍残留在搜索框也优先关闭抽屉，不穿透）
        Assert.Equal(WindowShortcutAction.ClosePlayQueue,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: true)));
        Assert.Equal(WindowShortcutAction.ClosePlayQueue,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isTextInputFocused: true, isPlayQueueOpen: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: false)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: true, isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: true, isBlockedByModalOrMenu: true)));
    }

    [Fact]
    public void Resolve_NowPlayingShortcuts_HandleCtrlIF11AndLayeredEscapePriority()
    {
        // Ctrl+I: 正常与文本聚焦时均允许，连发和模态阻断时拦截
        Assert.Equal(WindowShortcutAction.ToggleNowPlaying,
            WindowShortcutResolver.Resolve(ShortcutKey.I, ShortcutModifiers.Control, DefaultContext()));
        Assert.Equal(WindowShortcutAction.ToggleNowPlaying,
            WindowShortcutResolver.Resolve(ShortcutKey.I, ShortcutModifiers.Control, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.I, ShortcutModifiers.Control, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.I, ShortcutModifiers.Control, DefaultContext(isBlockedByModalOrMenu: true)));

        // F11: 正常与文本聚焦时均允许，连发和模态阻断时拦截
        Assert.Equal(WindowShortcutAction.ToggleNowPlayingFullscreen,
            WindowShortcutResolver.Resolve(ShortcutKey.F11, ShortcutModifiers.None, DefaultContext()));
        Assert.Equal(WindowShortcutAction.ToggleNowPlayingFullscreen,
            WindowShortcutResolver.Resolve(ShortcutKey.F11, ShortcutModifiers.None, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.F11, ShortcutModifiers.None, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.F11, ShortcutModifiers.None, DefaultContext(isBlockedByModalOrMenu: true)));

        // Layered Esc priority: PlayQueueDrawer takes precedence over Now Playing.
        Assert.Equal(WindowShortcutAction.ClosePlayQueue,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: true, isNowPlayingOpen: true)));
        Assert.Equal(WindowShortcutAction.CloseNowPlaying,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: false, isNowPlayingOpen: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: false, isNowPlayingOpen: true, isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, DefaultContext(isPlayQueueOpen: false, isNowPlayingOpen: true, isBlockedByModalOrMenu: true)));
    }

    [Fact]
    public void Resolve_CtrlF_WhenNowPlayingOpen_ReturnsNoneToAvoidStealingFocus()
    {
        Assert.Equal(WindowShortcutAction.FocusLibrarySearch,
            WindowShortcutResolver.Resolve(
                ShortcutKey.F,
                ShortcutModifiers.Control,
                DefaultContext(isLibraryViewActive: true, isNowPlayingOpen: false)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(
                ShortcutKey.F,
                ShortcutModifiers.Control,
                DefaultContext(isLibraryViewActive: true, isNowPlayingOpen: true)));
    }

    [Fact]
    public void Resolve_DesktopLyricsShortcut_HandlesCtrlDWithRepeatModalAndTextFocus()
    {
        Assert.Equal(WindowShortcutAction.ToggleDesktopLyrics,
            WindowShortcutResolver.Resolve(ShortcutKey.D, ShortcutModifiers.Control, DefaultContext()));
        Assert.Equal(WindowShortcutAction.ToggleDesktopLyrics,
            WindowShortcutResolver.Resolve(ShortcutKey.D, ShortcutModifiers.Control, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.D, ShortcutModifiers.Control, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.D, ShortcutModifiers.Control, DefaultContext(isBlockedByModalOrMenu: true)));
    }

    [Fact]
    public void Resolve_MiniPlayerShortcut_HandlesCtrlShiftMWithRepeatModalTextFocusAndModifierIsolation()
    {
        const ShortcutModifiers ctrlShift = ShortcutModifiers.Control | ShortcutModifiers.Shift;

        Assert.Equal(WindowShortcutAction.EnterMiniPlayer,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ctrlShift, DefaultContext()));
        Assert.Equal(WindowShortcutAction.EnterMiniPlayer,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ctrlShift, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ctrlShift, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ctrlShift, DefaultContext(isBlockedByModalOrMenu: true)));

        // Non-matching Shift / Alt combos remain None so list multi-select and system shortcuts are untouched.
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Space, ShortcutModifiers.Shift, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Left, ShortcutModifiers.Shift, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ShortcutModifiers.Alt, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ShortcutModifiers.Shift, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.M, ctrlShift | ShortcutModifiers.Alt, DefaultContext()));
    }

    [Fact]
    public void Resolve_AltEnterTrackProperties_AllowsDefaultSliderAndButtonContexts_BlocksTextRepeatModalAndOtherAltCombos()
    {
        Assert.Equal(WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext()));
        Assert.Equal(WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext(isSliderFocused: true)));
        Assert.Equal(WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext(isSpaceConsumerFocused: true)));
        Assert.Equal(WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext(isLibraryViewActive: true)));

        // Guarded focus / state conditions
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, DefaultContext(isBlockedByModalOrMenu: true)));

        // Bare Enter and all other Alt combinations must remain None
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.None, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Control, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.F, ShortcutModifiers.Alt, DefaultContext(isLibraryViewActive: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Space, ShortcutModifiers.Alt, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt | ShortcutModifiers.Shift, DefaultContext()));
    }

    [Fact]
    public void Resolve_CtrlF_SplitsBetweenLibrarySearchAndPlaylistFilter_AndBlocksWhenNowPlayingOpen()
    {
        Assert.Equal(WindowShortcutAction.FocusLibrarySearch,
            WindowShortcutResolver.Resolve(
                ShortcutKey.F,
                ShortcutModifiers.Control,
                DefaultContext(isLibraryViewActive: true, isNowPlayingOpen: false)));

        Assert.Equal(WindowShortcutAction.FocusPlaylistFilter,
            WindowShortcutResolver.Resolve(
                ShortcutKey.F,
                ShortcutModifiers.Control,
                DefaultContext(isLibraryViewActive: false, isNowPlayingOpen: false)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(
                ShortcutKey.F,
                ShortcutModifiers.Control,
                DefaultContext(isLibraryViewActive: false, isNowPlayingOpen: true)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(
                ShortcutKey.F,
                ShortcutModifiers.Control,
                DefaultContext(isLibraryViewActive: false, isRepeat: true)));
    }

    [Fact]
    public void Resolve_CtrlJ_MapsToLocateCurrentTrackAcrossFocusContexts_BlocksRepeatAndModal()
    {
        Assert.Equal(WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext()));
        Assert.Equal(WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext(isLibraryViewActive: true)));
        Assert.Equal(WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext(isTextInputFocused: true)));
        Assert.Equal(WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext(isSliderFocused: true)));
        Assert.Equal(WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext(isSpaceConsumerFocused: true)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext(isRepeat: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, DefaultContext(isBlockedByModalOrMenu: true)));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.None, DefaultContext()));
        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control | ShortcutModifiers.Shift, DefaultContext()));
    }

    [Fact]
    public void Resolve_Escape_EnforcesThreeLayerPriorityIncludingPlaylistFilter()
    {
        Assert.Equal(WindowShortcutAction.ClosePlayQueue,
            WindowShortcutResolver.Resolve(
                ShortcutKey.Escape,
                ShortcutModifiers.None,
                DefaultContext(
                    isPlayQueueOpen: true,
                    isNowPlayingOpen: true,
                    isLibraryViewActive: false,
                    isPlaylistFilterExpanded: true)));

        Assert.Equal(WindowShortcutAction.CloseNowPlaying,
            WindowShortcutResolver.Resolve(
                ShortcutKey.Escape,
                ShortcutModifiers.None,
                DefaultContext(
                    isPlayQueueOpen: false,
                    isNowPlayingOpen: true,
                    isLibraryViewActive: false,
                    isPlaylistFilterExpanded: true)));

        Assert.Equal(WindowShortcutAction.ClearOrClosePlaylistFilter,
            WindowShortcutResolver.Resolve(
                ShortcutKey.Escape,
                ShortcutModifiers.None,
                DefaultContext(
                    isPlayQueueOpen: false,
                    isNowPlayingOpen: false,
                    isLibraryViewActive: false,
                    isPlaylistFilterExpanded: true,
                    isTextInputFocused: true)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(
                ShortcutKey.Escape,
                ShortcutModifiers.None,
                DefaultContext(
                    isLibraryViewActive: true,
                    isPlaylistFilterExpanded: true)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(
                ShortcutKey.Escape,
                ShortcutModifiers.None,
                DefaultContext(
                    isLibraryViewActive: false,
                    isPlaylistFilterExpanded: false)));

        Assert.Equal(WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(
                ShortcutKey.Escape,
                ShortcutModifiers.None,
                DefaultContext(
                    isLibraryViewActive: false,
                    isPlaylistFilterExpanded: true,
                    isRepeat: true)));
    }
}
