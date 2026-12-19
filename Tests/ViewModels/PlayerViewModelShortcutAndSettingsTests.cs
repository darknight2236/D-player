using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NSubstitute;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayerViewModelShortcutAndSettingsTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _persistence = Substitute.For<ISettingsPersistence>();

    private static Track MakeTrack(double durationSeconds = 120)
        => new(@"C:\Music\sample.flac", "Sample", "Artist", "Album", null, 2024, 44100, null,
            TimeSpan.FromSeconds(durationSeconds), 1);

    private PlayerViewModel CreateVm(AppSettings? persisted = null)
    {
        _player.SpectrumConfig.Returns(new SpectrumConfig());
        _persistence.LoadAsync().Returns(Task.FromResult(persisted ?? new AppSettings()));
        return new PlayerViewModel(
            _player,
            _persistence,
            Options.Create(new AppSettings { DefaultVolume = 0.8f }));
    }

    [Fact]
    public void Initialize_AndApplyDialogSettings_SyncsCloseToTrayWithoutExtraDiskWrite()
    {
        var vm = CreateVm(new AppSettings { DefaultVolume = 0.6f, CloseToTray = true });
        Assert.True(vm.CloseToTray);

        _persistence.ClearReceivedCalls();

        vm.ApplyDialogSettings(
            volume: 0.7f,
            spectrumEnabled: false,
            sensitivity: 1.2,
            colorTheme: 1,
            smoothing: 0.75,
            closeToTray: false);

        Assert.False(vm.CloseToTray);
        Assert.Equal(0.7f, vm.Volume, 3);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // 验证既有 5 参调用方兼容（尾部默认参数 closeToTray = false）
        vm.ApplyDialogSettings(0.5f, true, 1.0, 0, 0.8, closeToTray: true);
        Assert.True(vm.CloseToTray);
        vm.ApplyDialogSettings(0.5f, true, 1.0, 0, 0.8);
        Assert.False(vm.CloseToTray);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void SeekByOffset_AccumulatesRapidStepsClampsBounds_AndSkipsWhileDraggingOrUnloaded()
    {
        var vm = CreateVm();
        var seekCalls = new List<TimeSpan>();
        _player.When(p => p.Seek(Arg.Any<TimeSpan>()))
            .Do(ci => seekCalls.Add(ci.ArgAt<TimeSpan>(0)));

        // 无曲目时跳过
        vm.SeekByOffset(TimeSpan.FromSeconds(5));
        Assert.Empty(seekCalls);

        // 加载曲目但 Duration == Zero 时跳过
        var track = MakeTrack(120);
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        vm.SeekByOffset(TimeSpan.FromSeconds(5));
        Assert.Empty(seekCalls);

        // 设定 Duration = 120s、当前 Position = 10s
        _player.DurationChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(120));
        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(10), vm.Position);

        // 同帧连续两次 +5s，必须精确累加到 15s -> 20s
        vm.SeekByOffset(TimeSpan.FromSeconds(5));
        vm.SeekByOffset(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(20), vm.Position);
        Assert.Equal(new[] { TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20) }, seekCalls);

        // 下限 0 与上限 Duration 钳制（含极端溢出保护）
        vm.SeekByOffset(TimeSpan.FromSeconds(-30));
        Assert.Equal(TimeSpan.Zero, vm.Position);
        vm.SeekByOffset(TimeSpan.FromSeconds(500));
        Assert.Equal(TimeSpan.FromSeconds(120), vm.Position);
        vm.SeekByOffset(TimeSpan.MaxValue);
        Assert.Equal(TimeSpan.FromSeconds(120), vm.Position);
        vm.SeekByOffset(TimeSpan.MinValue);
        Assert.Equal(TimeSpan.Zero, vm.Position);

        var countBeforeGuards = seekCalls.Count;

        // 零增量跳过
        vm.SeekByOffset(TimeSpan.Zero);
        Assert.Equal(countBeforeGuards, seekCalls.Count);

        // 鼠标拖拽进度条（IsSeeking == true）期间跳过
        vm.SeekStartedCommand.Execute(null);
        Assert.True(vm.IsSeeking);
        vm.SeekByOffset(TimeSpan.FromSeconds(5));
        Assert.Equal(countBeforeGuards, seekCalls.Count);
    }

    [Fact]
    public void SeekTo_ClampsTargetToTrackDuration_AndSkipsWhenUnloadedOrDragging()
    {
        var vm = CreateVm();
        var seekCalls = new List<TimeSpan>();
        _player.When(p => p.Seek(Arg.Any<TimeSpan>()))
            .Do(ci => seekCalls.Add(ci.ArgAt<TimeSpan>(0)));

        // 未加载曲目跳过
        vm.SeekTo(TimeSpan.FromSeconds(15));
        Assert.Empty(seekCalls);

        var track = MakeTrack(90);
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        _player.DurationChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(90));

        vm.SeekTo(TimeSpan.FromSeconds(-5));
        Assert.Equal(TimeSpan.Zero, vm.Position);

        vm.SeekTo(TimeSpan.FromSeconds(999));
        Assert.Equal(TimeSpan.FromSeconds(90), vm.Position);

        vm.SeekTo(TimeSpan.FromSeconds(42));
        Assert.Equal(TimeSpan.FromSeconds(42), vm.Position);
        Assert.Equal(
            new[] { TimeSpan.Zero, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(42) },
            seekCalls);

        vm.SeekStartedCommand.Execute(null);
        vm.SeekTo(TimeSpan.FromSeconds(10));
        Assert.Equal(3, seekCalls.Count);
    }

    [Fact]
    public void HandleTrackChanged_UpdatesAlbumArtBytesBeforeRaisingCurrentTrackChanged()
    {
        var vm = CreateVm();
        var cover1 = new byte[] { 1, 2, 3, 4 };
        var track1 = MakeTrack(120) with { FilePath = @"C:\Music\1.flac", Title = "One", AlbumArt = cover1 };
        var track2NoCover = MakeTrack(120) with { FilePath = @"C:\Music\2.flac", Title = "Two", AlbumArt = null };

        _player.CurrentTrack.Returns(track1);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track1);
        Assert.Same(cover1, vm.AlbumArtBytes);

        byte[]? observedArtOnTrackChange = cover1;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack))
                observedArtOnTrackChange = vm.AlbumArtBytes;
        };

        _player.CurrentTrack.Returns(track2NoCover);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track2NoCover);

        Assert.Null(observedArtOnTrackChange);
        Assert.Null(vm.AlbumArtBytes);
    }
}
