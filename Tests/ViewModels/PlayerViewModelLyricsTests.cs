using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NSubstitute;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayerViewModelLyricsTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _persistence = Substitute.For<ISettingsPersistence>();
    private readonly ILyricsService _lyricsService = Substitute.For<ILyricsService>();

    private static Track MakeTrack(string path, string title = "Song", string artist = "Artist", int sampleRate = 44100)
        => new(path, title, artist, "Album", null, 2024, sampleRate, null, TimeSpan.FromMinutes(3), 1);

    private static LyricsDocument MakeSyncedLyrics(params (double Seconds, string Text)[] lines)
    {
        var list = new LyricLine[lines.Length];
        for (int i = 0; i < lines.Length; i++)
            list[i] = new LyricLine(TimeSpan.FromSeconds(lines[i].Seconds), lines[i].Text);
        return new LyricsDocument(LyricsKind.Synced, LyricsSource.SidecarLrc, list);
    }

    private PlayerViewModel CreateVm(AppSettings? persisted = null, bool includeLyricsService = true)
    {
        _player.SpectrumConfig.Returns(new SpectrumConfig());
        _persistence.LoadAsync().Returns(Task.FromResult(persisted ?? new AppSettings()));
        return new PlayerViewModel(
            _player,
            _persistence,
            Options.Create(new AppSettings()),
            deviceManager: null,
            lyricsService: includeLyricsService ? _lyricsService : null);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Timed out waiting for async lyrics condition.");
            await Task.Delay(10, ct);
        }
    }

    [Fact]
    public async Task HandleTrackChanged_LoadsLyricsAndSyncsActiveLineImmediatelyForBreakpointResume()
    {
        var ct = TestContext.Current.CancellationToken;
        var tcs = new TaskCompletionSource<LyricsDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        var track = MakeTrack(@"C:\Music\resume.flac");
        _lyricsService.LoadAsync(track.FilePath, Arg.Any<CancellationToken>()).Returns(tcs.Task);

        var vm = CreateVm();
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(12));

        Assert.False(vm.HasLyrics);

        tcs.SetResult(MakeSyncedLyrics((5, "L0"), (10, "L1"), (20, "L2")));
        await WaitUntilAsync(() => vm.HasLyrics, ct);

        Assert.True(vm.IsSyncedLyrics);
        Assert.Equal(LyricsSource.SidecarLrc, vm.LyricsSource);
        Assert.Equal(1, vm.ActiveLyricIndex);
        Assert.False(vm.LyricItems[0].IsActive);
        Assert.True(vm.LyricItems[1].IsActive);
        Assert.False(vm.LyricItems[2].IsActive);
    }

    [Fact]
    public async Task HandleTrackChanged_RapidSwitch_DiscardsStaleLyricsFromPreviousTrack()
    {
        var ct = TestContext.Current.CancellationToken;
        var trackA = MakeTrack(@"C:\Music\a.flac", "A");
        var trackB = MakeTrack(@"C:\Music\b.flac", "B");
        var tcsA = new TaskCompletionSource<LyricsDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcsB = new TaskCompletionSource<LyricsDocument>(TaskCreationOptions.RunContinuationsAsynchronously);

        _lyricsService.LoadAsync(trackA.FilePath, Arg.Any<CancellationToken>()).Returns(tcsA.Task);
        _lyricsService.LoadAsync(trackB.FilePath, Arg.Any<CancellationToken>()).Returns(tcsB.Task);

        var vm = CreateVm();
        _player.CurrentTrack.Returns(trackA);
        _player.TrackChanged += Raise.Event<Action<Track?>>(trackA);

        _player.CurrentTrack.Returns(trackB);
        _player.TrackChanged += Raise.Event<Action<Track?>>(trackB);

        tcsB.SetResult(MakeSyncedLyrics((1, "Track B line")));
        await WaitUntilAsync(() => vm.HasLyrics, ct);
        Assert.Equal("Track B line", vm.LyricItems[0].PrimaryText);

        tcsA.SetResult(MakeSyncedLyrics((1, "Stale Track A line")));
        await Task.Delay(50, ct);

        Assert.Equal("Track B line", Assert.Single(vm.LyricItems).PrimaryText);
    }

    [Fact]
    public async Task HandleTrackChanged_SameFilePath_DoesNotReloadLyrics()
    {
        var ct = TestContext.Current.CancellationToken;
        var track1 = MakeTrack(@"C:\Music\same.flac");
        var track2 = MakeTrack(@"c:\music\SAME.flac");
        _lyricsService.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSyncedLyrics((1, "Once"))));

        var vm = CreateVm();
        _player.CurrentTrack.Returns(track1);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track1);
        await WaitUntilAsync(() => vm.HasLyrics, ct);

        _player.CurrentTrack.Returns(track2);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track2);
        await Task.Delay(30, ct);

        await _lyricsService.Received(1).LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleTrackChanged_NullTrack_ClearsLyricsState()
    {
        var ct = TestContext.Current.CancellationToken;
        var track = MakeTrack(@"C:\Music\clear.flac");
        _lyricsService.LoadAsync(track.FilePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSyncedLyrics((0, "Line 0"))));

        var vm = CreateVm();
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        await WaitUntilAsync(() => vm.HasLyrics, ct);

        _player.CurrentTrack.Returns((Track?)null);
        _player.TrackChanged += Raise.Event<Action<Track?>>([(Track?)null]);

        Assert.Empty(vm.LyricItems);
        Assert.False(vm.HasLyrics);
        Assert.False(vm.IsSyncedLyrics);
        Assert.Equal(-1, vm.ActiveLyricIndex);
        Assert.Equal(LyricsSource.None, vm.LyricsSource);
    }

    [Fact]
    public void HandleTrackChanged_AlbumArtBytesStillUpdatedBeforeCurrentTrack()
    {
        var vm = CreateVm();
        var order = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.AlbumArtBytes) or nameof(PlayerViewModel.CurrentTrack))
                order.Add(e.PropertyName);
        };

        var track = new Track(@"C:\Music\art.flac", "Art", "Artist", "Album", null, 2024, 44100, [1, 2, 3], TimeSpan.FromMinutes(2), 1);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);

        Assert.Equal([nameof(PlayerViewModel.AlbumArtBytes), nameof(PlayerViewModel.CurrentTrack)], order);
    }

    [Fact]
    public async Task PositionChanged_SameActiveLine_DoesNotRaisePropertyChanges_AndTransitionFlipsOnlyOldAndNewLines()
    {
        var ct = TestContext.Current.CancellationToken;
        var track = MakeTrack(@"C:\Music\flip.flac");
        _lyricsService.LoadAsync(track.FilePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSyncedLyrics((0, "L0"), (10, "L1"), (20, "L2"))));

        var vm = CreateVm();
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        await WaitUntilAsync(() => vm.HasLyrics, ct);

        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(1));
        Assert.Equal(0, vm.ActiveLyricIndex);

        int activeIndexChanges = 0;
        var itemChanges = new List<int>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.ActiveLyricIndex))
                activeIndexChanges++;
        };
        foreach (var item in vm.LyricItems)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LyricLineItem.IsActive))
                    itemChanges.Add(item.Index);
            };
        }

        // Same active line (0) → zero notifications
        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(5));
        Assert.Equal(0, activeIndexChanges);
        Assert.Empty(itemChanges);

        // Transition 0 → 2 flips only lines 0 and 2
        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(22));
        Assert.Equal(2, vm.ActiveLyricIndex);
        Assert.Equal(1, activeIndexChanges);
        Assert.Equal([0, 2], itemChanges);
    }

    [Fact]
    public async Task SeekToLyricLineCommand_SyncedLineSeeks_UnsyncedOrNullIgnored()
    {
        var ct = TestContext.Current.CancellationToken;
        var track = MakeTrack(@"C:\Music\seek.flac");
        _lyricsService.LoadAsync(track.FilePath, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(MakeSyncedLyrics((5, "L0"), (42, "L1"))));

        var vm = CreateVm();
        _player.CurrentTrack.Returns(track);
        _player.DurationChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromMinutes(3));
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        await WaitUntilAsync(() => vm.HasLyrics, ct);

        vm.SeekToLyricLineCommand.Execute(null);
        vm.SeekToLyricLineCommand.Execute(new LyricLineItem(0, null, "Unsynced", null));
        _player.DidNotReceive().Seek(Arg.Any<TimeSpan>());

        vm.SeekToLyricLineCommand.Execute(vm.LyricItems[1]);
        _player.Received(1).Seek(TimeSpan.FromSeconds(42));
    }

    [Fact]
    public void IsCoverCollapsed_LoadsWithoutWrite_AndTogglePersists()
    {
        var vm = CreateVm(new AppSettings { TrackInfoCoverCollapsed = true });
        Assert.True(vm.IsCoverCollapsed);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        Func<AppSettings, AppSettings>? updater = null;
        _persistence.When(p => p.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>()))
            .Do(ci => updater = ci.ArgAt<Func<AppSettings, AppSettings>>(0));

        vm.ToggleCoverCollapsedCommand.Execute(null);

        Assert.False(vm.IsCoverCollapsed);
        _persistence.Received(1).UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
        Assert.NotNull(updater);
        Assert.False(updater!(new AppSettings { TrackInfoCoverCollapsed = true }).TrackInfoCoverCollapsed);
    }

    [Fact]
    public void CollapsedSubtitleText_FormatsArtistAndSampleRateWithoutDanglingSeparator()
    {
        var vm = CreateVm();
        Assert.Equal("", vm.CollapsedSubtitleText);

        _player.TrackChanged += Raise.Event<Action<Track?>>(
            new Track(@"C:\Music\1.flac", "T", "夜鹿", "A", null, null, 96000, null, TimeSpan.FromMinutes(3), 1));
        Assert.Equal("夜鹿 · 96,000 Hz", vm.CollapsedSubtitleText);

        var notifications = new List<string?>();
        vm.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        vm.OutputMode = AudioOutputMode.WasapiExclusive;
        Assert.Equal("夜鹿 · 96,000 Hz · 独占", vm.CollapsedSubtitleText);
        Assert.Contains(nameof(PlayerViewModel.CollapsedSubtitleText), notifications);

        _player.TrackChanged += Raise.Event<Action<Track?>>(
            new Track(@"C:\Music\2.flac", "T", "", "A", null, null, 44100, null, TimeSpan.FromMinutes(3), 1));
        Assert.Equal("44,100 Hz · 独占", vm.CollapsedSubtitleText);

        _player.TrackChanged += Raise.Event<Action<Track?>>(
            new Track(@"C:\Music\3.flac", "T", "ArtistOnly", "A", null, null, null, null, TimeSpan.FromMinutes(3), 1));
        Assert.Equal("ArtistOnly", vm.CollapsedSubtitleText);
    }

    [Fact]
    public void NullLyricsService_DoesNotThrow_AndReportsNoLyrics()
    {
        var vm = CreateVm(includeLyricsService: false);
        _player.TrackChanged += Raise.Event<Action<Track?>>(MakeTrack(@"C:\Music\nolyrics.flac"));

        Assert.False(vm.HasLyrics);
        Assert.Empty(vm.LyricItems);
        Assert.Equal(-1, vm.ActiveLyricIndex);
    }

    [Fact]
    public async Task ReloadCurrentLyrics_ForcesReloadForSameTrackPath_AndSyncsActiveLine()
    {
        var ct = TestContext.Current.CancellationToken;
        var track = MakeTrack(@"C:\Music\reload.flac");
        var calls = 0;
        _lyricsService.LoadAsync(track.FilePath, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                calls++;
                return Task.FromResult(calls == 1
                    ? LyricsDocument.Empty
                    : MakeSyncedLyrics((2, "L0"), (10, "L1")));
            });

        var vm = CreateVm();
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
        _player.PositionChanged += Raise.Event<Action<TimeSpan>>(TimeSpan.FromSeconds(12));
        await WaitUntilAsync(() => calls == 1, ct);
        Assert.False(vm.HasLyrics);

        vm.ReloadCurrentLyrics();
        await WaitUntilAsync(() => vm.HasLyrics, ct);

        Assert.Equal(2, calls);
        Assert.Equal(1, vm.ActiveLyricIndex);
        Assert.True(vm.LyricItems[1].IsActive);
    }
}
