using System;
using System.Collections.Generic;
using DPlayer.Models;

namespace DPlayer.ViewModels;

public enum CurrentTrackLocateKind
{
    None = 0,
    PlaylistTrack = 1,
    LibraryAlbumTrack = 2,
    OpenPlayQueueFallback = 3,
}

public sealed record CurrentTrackLocateResult(
    CurrentTrackLocateKind Kind,
    PlaylistViewModel? Playlist = null,
    int TrackIndex = -1,
    LibraryAlbum? Album = null);

public static class CurrentTrackLocatePlanner
{
    public static CurrentTrackLocateResult Plan(
        Track? currentTrack,
        bool isPlayingUpNext,
        Track? activeUpNextTrack,
        bool isLibraryPlaybackActive,
        PlaylistViewModel? currentPlaylist,
        IReadOnlyList<LibraryAlbum> libraryAlbums)
    {
        ArgumentNullException.ThrowIfNull(libraryAlbums);

        if (currentTrack is null)
            return new CurrentTrackLocateResult(CurrentTrackLocateKind.None);

        if (!isPlayingUpNext && !isLibraryPlaybackActive)
        {
            return currentPlaylist is { HasCurrentTrack: true }
                ? new CurrentTrackLocateResult(
                    CurrentTrackLocateKind.PlaylistTrack,
                    Playlist: currentPlaylist,
                    TrackIndex: currentPlaylist.CurrentIndex)
                : new CurrentTrackLocateResult(CurrentTrackLocateKind.None);
        }

        if (!isPlayingUpNext)
        {
            return TryFindInLibraryAlbums(currentTrack, libraryAlbums, out var album, out var trackIndex)
                ? new CurrentTrackLocateResult(
                    CurrentTrackLocateKind.LibraryAlbumTrack,
                    Album: album,
                    TrackIndex: trackIndex)
                : new CurrentTrackLocateResult(CurrentTrackLocateKind.OpenPlayQueueFallback);
        }

        var targetTrack = activeUpNextTrack ?? currentTrack;

        // Tier 1: match in library albums
        if (TryFindInLibraryAlbums(targetTrack, libraryAlbums, out var upNextAlbum, out var upNextAlbumIndex))
        {
            return new CurrentTrackLocateResult(
                CurrentTrackLocateKind.LibraryAlbumTrack,
                Album: upNextAlbum,
                TrackIndex: upNextAlbumIndex);
        }

        // Tier 2: match in visible active playlist (exclude hidden LibraryPlayback queue)
        if (currentPlaylist is not null
            && !string.Equals(currentPlaylist.Id, PlaylistsViewModel.LibraryPlaybackId, StringComparison.Ordinal)
            && TryFindTrackIndex(currentPlaylist.Queue, targetTrack.FilePath, out var queueIndex))
        {
            return new CurrentTrackLocateResult(
                CurrentTrackLocateKind.PlaylistTrack,
                Playlist: currentPlaylist,
                TrackIndex: queueIndex);
        }

        // Tier 3: open play queue drawer fallback
        return new CurrentTrackLocateResult(CurrentTrackLocateKind.OpenPlayQueueFallback);
    }

    private static bool TryFindInLibraryAlbums(
        Track track,
        IReadOnlyList<LibraryAlbum> libraryAlbums,
        out LibraryAlbum? matchedAlbum,
        out int matchedTrackIndex)
    {
        matchedAlbum = null;
        matchedTrackIndex = -1;

        if (string.IsNullOrWhiteSpace(track.FilePath) || libraryAlbums.Count == 0)
            return false;

        var albumKey = LibraryIdentity.AlbumOf(track);
        var trackKey = TrackLocator.NormalizeKey(track.FilePath);

        for (var i = 0; i < libraryAlbums.Count; i++)
        {
            var candidate = libraryAlbums[i];
            if (!LibraryIdentity.AlbumComparer.Equals(LibraryIdentity.AlbumOf(candidate), albumKey))
                continue;

            if (TryFindTrackIndexByNormalizedKey(candidate.Tracks, trackKey, out var index))
            {
                matchedAlbum = candidate;
                matchedTrackIndex = index;
                return true;
            }
        }

        for (var i = 0; i < libraryAlbums.Count; i++)
        {
            var candidate = libraryAlbums[i];
            if (TryFindTrackIndexByNormalizedKey(candidate.Tracks, trackKey, out var index))
            {
                matchedAlbum = candidate;
                matchedTrackIndex = index;
                return true;
            }
        }

        return false;
    }

    private static bool TryFindTrackIndex(IReadOnlyList<Track> tracks, string filePath, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(filePath) || tracks.Count == 0)
            return false;

        var trackKey = TrackLocator.NormalizeKey(filePath);
        return TryFindTrackIndexByNormalizedKey(tracks, trackKey, out index);
    }

    private static bool TryFindTrackIndexByNormalizedKey(
        IReadOnlyList<Track> tracks,
        string normalizedTrackKey,
        out int index)
    {
        for (var i = 0; i < tracks.Count; i++)
        {
            var candidatePath = tracks[i].FilePath;
            if (string.IsNullOrWhiteSpace(candidatePath))
                continue;

            if (StringComparer.OrdinalIgnoreCase.Equals(
                TrackLocator.NormalizeKey(candidatePath),
                normalizedTrackKey))
            {
                index = i;
                return true;
            }
        }

        index = -1;
        return false;
    }
}
