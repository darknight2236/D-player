using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlaylistViewModelFilterTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();

    private PlaylistViewModel CreateVm(
        string id = "filter-test",
        string name = "Filter Test",
        SmartPlaylistRule? smartRule = null)
    {
        var seed = new Playlist(
            Id: id,
            Name: name,
            Items: Array.Empty<string>(),
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off,
            SmartRule: smartRule);

        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0), ci.ArgAt<string>(0)));

        return new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles);
    }

    private static Track MakeTrack(
        string path,
        string title,
        string? artist = null,
        string? album = null,
        int? trackNumber = null)
        => new(path, title, artist, album, null, null, null, null, TimeSpan.FromSeconds(180), trackNumber);

    [Fact]
    public void InitialState_MirrorsEmptyQueueAndFilterIsCollapsed()
    {
        var vm = CreateVm();

        Assert.Empty(vm.DisplayTracks);
        Assert.Equal(string.Empty, vm.FilterQuery);
        Assert.False(vm.IsFilterBoxExpanded);
        Assert.False(vm.IsFilterActive);
        Assert.Equal(string.Empty, vm.FilterMatchSummaryText);
        Assert.False(vm.ShowFilterEmptyState);
        Assert.Equal(string.Empty, vm.FilterEmptyStateText);
        Assert.Equal(-1, vm.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(-1, vm.MapQueueIndexToDisplayIndex(0));
    }

    [Fact]
    public void FilterQuery_MatchesTitleArtistAlbumIgnoreCase_WithoutMutatingQueueOrToRecord()
    {
        var vm = CreateVm();
        var t0 = MakeTrack("a.mp3", "Dawn Chorus", "Alice", "Sunrise");
        var t1 = MakeTrack("b.mp3", "Midnight Train", "Bob", "Nocturne");
        var t2 = MakeTrack("c.mp3", "Echoes", "Charlie", "dawn light");
        vm.AddTracksRange([t0, t1, t2]);
        vm.CurrentIndex = 1;

        var recordBefore = vm.ToRecord();

        vm.FilterQuery = "  DAWN  ";

        Assert.True(vm.IsFilterBoxExpanded);
        Assert.True(vm.IsFilterActive);
        Assert.Equal(2, vm.DisplayTracks.Count);
        Assert.Same(t0, vm.DisplayTracks[0]);
        Assert.Same(t2, vm.DisplayTracks[1]);
        Assert.Equal("2 / 3", vm.FilterMatchSummaryText);
        Assert.False(vm.ShowFilterEmptyState);
        Assert.Equal(string.Empty, vm.FilterEmptyStateText);

        // Underlying Queue and ToRecord() stay untouched
        Assert.Equal(3, vm.Queue.Count);
        Assert.Equal(1, vm.CurrentIndex);
        var recordAfter = vm.ToRecord();
        Assert.Equal(recordBefore.Id, recordAfter.Id);
        Assert.Equal(recordBefore.Name, recordAfter.Name);
        Assert.Equal(recordBefore.Items, recordAfter.Items);
        Assert.Equal(recordBefore.CurrentIndex, recordAfter.CurrentIndex);
        Assert.Equal(recordBefore.ShuffleEnabled, recordAfter.ShuffleEnabled);
        Assert.Equal(recordBefore.RepeatMode, recordAfter.RepeatMode);
        Assert.Equal(recordBefore.SourceFolder, recordAfter.SourceFolder);
        Assert.Equal(recordBefore.SmartRule, recordAfter.SmartRule);

        // Bidirectional index mapping
        Assert.Equal(0, vm.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(2, vm.MapDisplayIndexToQueueIndex(1));
        Assert.Equal(-1, vm.MapDisplayIndexToQueueIndex(2));
        Assert.Equal(0, vm.MapQueueIndexToDisplayIndex(0));
        Assert.Equal(-1, vm.MapQueueIndexToDisplayIndex(1)); // CurrentIndex hidden by filter
        Assert.Equal(1, vm.MapQueueIndexToDisplayIndex(2));
        Assert.Equal(-1, vm.MapQueueIndexToDisplayIndex(3));
    }

    [Fact]
    public void FilterQuery_WhitespaceOnly_DoesNotActivateFilterOrForceExpand()
    {
        var vm = CreateVm();
        vm.AddTracksRange([MakeTrack("a.mp3", "Alpha", "Artist A", "Album A")]);

        vm.FilterQuery = "   ";

        Assert.False(vm.IsFilterBoxExpanded);
        Assert.False(vm.IsFilterActive);
        Assert.Single(vm.DisplayTracks);
        Assert.Equal(string.Empty, vm.FilterMatchSummaryText);
        Assert.False(vm.ShowFilterEmptyState);
    }

    [Fact]
    public void DuplicateTracks_MapAndRemoveExactMappedOccurrence()
    {
        var vm = CreateVm();
        var dup0 = MakeTrack("dup.mp3", "Same Song", "Same Artist", "Same Album");
        var other = MakeTrack("other.mp3", "Different", "Someone", "Elsewhere");
        var dup2 = dup0; // identical reference
        var dup3 = MakeTrack("dup.mp3", "Same Song", "Same Artist", "Same Album"); // structurally equal copy

        vm.AddTracksRange([dup0, other, dup2, dup3]);
        vm.FilterQuery = "same song";

        Assert.Equal(3, vm.DisplayTracks.Count);
        Assert.Equal(0, vm.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(2, vm.MapDisplayIndexToQueueIndex(1));
        Assert.Equal(3, vm.MapDisplayIndexToQueueIndex(2));
        Assert.Equal(0, vm.MapQueueIndexToDisplayIndex(0));
        Assert.Equal(-1, vm.MapQueueIndexToDisplayIndex(1));
        Assert.Equal(1, vm.MapQueueIndexToDisplayIndex(2));
        Assert.Equal(2, vm.MapQueueIndexToDisplayIndex(3));

        // Remove the second displayed match (queue index 2), NOT index 0
        int targetQueueIndex = vm.MapDisplayIndexToQueueIndex(1);
        Assert.Equal(2, targetQueueIndex);
        vm.CurrentIndex = 3;

        vm.RemoveTrackCommand.Execute(targetQueueIndex);

        Assert.Equal(3, vm.Queue.Count);
        Assert.Same(dup0, vm.Queue[0]);
        Assert.Same(other, vm.Queue[1]);
        Assert.Same(dup3, vm.Queue[2]);
        Assert.Equal(2, vm.CurrentIndex);
        Assert.Equal(2, vm.DisplayTracks.Count);
        Assert.Equal("2 / 3", vm.FilterMatchSummaryText);
        Assert.Equal(0, vm.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(2, vm.MapDisplayIndexToQueueIndex(1));
        Assert.Equal(1, vm.MapQueueIndexToDisplayIndex(vm.CurrentIndex));
    }

    [Fact]
    public void QueueMutations_SortByReplaceQueueAddAndReplaceItem_SyncDisplayProjection()
    {
        var vm = CreateVm();
        var t0 = MakeTrack("1.mp3", "Zeta Match", "Artist", "Album");
        var t1 = MakeTrack("2.mp3", "Skip Me", "Other", "Other");
        var t2 = MakeTrack("3.mp3", "Alpha Match", "Artist", "Album");

        vm.AddTracksRange([t0, t1, t2]);
        vm.FilterQuery = "match";

        Assert.Equal(["Zeta Match", "Alpha Match"], vm.DisplayTracks.Select(t => t.Title));
        Assert.Equal("2 / 3", vm.FilterMatchSummaryText);

        // SortBy physically sorts Queue and refreshes DisplayTracks projection
        vm.SortBy("Title");
        Assert.Equal(["Alpha Match", "Skip Me", "Zeta Match"], vm.Queue.Select(t => t.Title));
        Assert.Equal(["Alpha Match", "Zeta Match"], vm.DisplayTracks.Select(t => t.Title));
        Assert.Equal(0, vm.MapDisplayIndexToQueueIndex(0));
        Assert.Equal(2, vm.MapDisplayIndexToQueueIndex(1));

        // Add single item
        vm.Queue.Add(MakeTrack("4.mp3", "Beta Match", "Artist", "Album"));
        Assert.Equal(3, vm.DisplayTracks.Count);
        Assert.Equal("3 / 4", vm.FilterMatchSummaryText);

        // Replace item in place so it stops matching
        vm.Queue[0] = MakeTrack("3.mp3", "Renamed Out", "NoHit", "NoHit");
        Assert.Equal(2, vm.DisplayTracks.Count);
        Assert.Equal("2 / 4", vm.FilterMatchSummaryText);

        // ReplaceQueue (folder rescan / smart refresh path)
        vm.ReplaceQueue([MakeTrack("5.mp3", "Unrelated", "X", "Y")]);
        Assert.Empty(vm.DisplayTracks);
        Assert.Equal("0 / 1", vm.FilterMatchSummaryText);
        Assert.True(vm.ShowFilterEmptyState);
        Assert.Equal("没有匹配「match」的曲目", vm.FilterEmptyStateText);
    }

    [Fact]
    public void ClearOrCollapseFilter_IsTwoStep_AndClearAndCollapseFilter_IsOneStep()
    {
        var vm = CreateVm();
        vm.ExpandFilterBox();
        Assert.True(vm.IsFilterBoxExpanded);

        // Step 1 with query -> clears query, stays expanded, returns true
        vm.FilterQuery = "jazz";
        bool firstResult = vm.ClearOrCollapseFilter();
        Assert.True(firstResult);
        Assert.Equal(string.Empty, vm.FilterQuery);
        Assert.True(vm.IsFilterBoxExpanded);
        Assert.False(vm.IsFilterActive);

        // Step 2 with empty query -> collapses, returns false
        bool secondResult = vm.ClearOrCollapseFilter();
        Assert.False(secondResult);
        Assert.False(vm.IsFilterBoxExpanded);

        // Step 3 when already collapsed -> returns false
        Assert.False(vm.ClearOrCollapseFilter());

        // Whitespace-only query clears first before collapsing
        vm.ExpandFilterBox();
        vm.FilterQuery = "  ";
        Assert.True(vm.ClearOrCollapseFilter());
        Assert.Equal(string.Empty, vm.FilterQuery);
        Assert.True(vm.IsFilterBoxExpanded);
        Assert.False(vm.ClearOrCollapseFilter());
        Assert.False(vm.IsFilterBoxExpanded);

        // One-step clear and collapse
        vm.FilterQuery = "rock";
        Assert.True(vm.IsFilterBoxExpanded);
        vm.ClearAndCollapseFilter();
        Assert.Equal(string.Empty, vm.FilterQuery);
        Assert.False(vm.IsFilterBoxExpanded);
        Assert.False(vm.IsFilterActive);
    }

    [Fact]
    public void IsFilterBoxExpanded_HasNoPublicSetter()
    {
        var prop = typeof(PlaylistViewModel).GetProperty(nameof(PlaylistViewModel.IsFilterBoxExpanded));
        Assert.NotNull(prop);
        Assert.Null(prop!.GetSetMethod(nonPublic: false));
    }

    [Fact]
    public void PropertyChanged_RaisesFilterProperties_OnFilterQueryAndQueueChanges()
    {
        var vm = CreateVm();
        var changed = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                changed.Add(e.PropertyName);
        };

        vm.FilterQuery = "missing";
        Assert.Contains(nameof(PlaylistViewModel.IsFilterActive), changed);
        Assert.Contains(nameof(PlaylistViewModel.FilterMatchSummaryText), changed);
        Assert.Contains(nameof(PlaylistViewModel.ShowFilterEmptyState), changed);
        Assert.Contains(nameof(PlaylistViewModel.FilterEmptyStateText), changed);
        Assert.Contains(nameof(PlaylistViewModel.IsFilterBoxExpanded), changed);

        changed.Clear();
        vm.Queue.Add(MakeTrack("a.mp3", "Found Track", "Artist", "Album"));
        Assert.Contains(nameof(PlaylistViewModel.IsFilterActive), changed);
        Assert.Contains(nameof(PlaylistViewModel.FilterMatchSummaryText), changed);
        Assert.Contains(nameof(PlaylistViewModel.ShowFilterEmptyState), changed);
        Assert.Contains(nameof(PlaylistViewModel.FilterEmptyStateText), changed);
    }

    [Fact]
    public void SmartEmptyState_AndFilterEmptyState_AreStrictlyMutuallyExclusive()
    {
        var rule = new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary);
        var vm = CreateVm(smartRule: rule);

        // Empty smart playlist with active query: only smart empty state shows
        vm.FilterQuery = "xyz";
        Assert.True(vm.ShowSmartEmptyState);
        Assert.False(vm.ShowFilterEmptyState);
        Assert.Equal(string.Empty, vm.FilterEmptyStateText);

        // Populated smart playlist with zero filter matches: only filter empty state shows
        vm.AddTracksRange([MakeTrack("a.mp3", "Night Sky", "Luna", "Orbit")]);
        Assert.False(vm.ShowSmartEmptyState);
        Assert.True(vm.ShowFilterEmptyState);
        Assert.Equal("没有匹配「xyz」的曲目", vm.FilterEmptyStateText);

        // Clearing queue flips back to smart empty state only
        vm.ReplaceQueue(Array.Empty<Track>());
        Assert.True(vm.ShowSmartEmptyState);
        Assert.False(vm.ShowFilterEmptyState);
    }

    [Fact]
    public void DisplayTracks_FiresSingleResetPerQueueReplaceOrFilterChange()
    {
        var vm = CreateVm();
        vm.AddTracksRange([
            MakeTrack("1.mp3", "Alpha", "A", "Alb"),
            MakeTrack("2.mp3", "Beta", "B", "Alb"),
            MakeTrack("3.mp3", "Gamma", "A", "Alb"),
        ]);

        var actions = new List<NotifyCollectionChangedAction>();
        vm.DisplayTracks.CollectionChanged += (_, e) => actions.Add(e.Action);

        vm.FilterQuery = "Alpha";
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
    }
}
