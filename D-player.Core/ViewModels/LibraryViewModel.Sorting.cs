using System.Collections.ObjectModel;
using System.Diagnostics;
using DPlayer.Configuration;
using DPlayer.Models;

namespace DPlayer.ViewModels;

public sealed partial class LibraryViewModel
{
    private sealed record SortPreferencesSnapshot(
        LibraryArtistSortBy ArtistSortBy,
        bool ArtistSortAscending,
        LibraryAlbumSortBy AlbumSortBy,
        bool AlbumSortAscending,
        LibraryArtistDetailSortBy ArtistDetailSortBy,
        bool ArtistDetailSortAscending);

    private readonly BatchObservableCollection<LibraryAlbum> _selectedArtistAlbums = new();
    private IReadOnlyList<LibraryArtist> _rawArtists = [];
    private IReadOnlyList<LibraryAlbum> _rawAlbums = [];
    private SortPreferencesSnapshot? _pendingHydratedSort;

    private LibraryArtistSortBy _artistSortBy = LibraryArtistSortBy.Name;
    private bool _artistSortAscending = true;
    private LibraryAlbumSortBy _albumSortBy = LibraryAlbumSortBy.Title;
    private bool _albumSortAscending = true;
    private LibraryArtistDetailSortBy _artistDetailSortBy = LibraryArtistDetailSortBy.Title;
    private bool _artistDetailSortAscending = true;
    private bool _artistSortModifiedByUser;
    private bool _albumSortModifiedByUser;
    private bool _artistDetailSortModifiedByUser;
    private volatile bool _usesRecentlyAddedSort;

    public LibraryArtistSortBy ArtistSortBy => _artistSortBy;
    public bool ArtistSortAscending => _artistSortAscending;
    public string ArtistSortDisplayText => LibrarySortCatalog.GetDisplayName(_artistSortBy);
    public string ArtistSortDirectionToolTip =>
        LibrarySortCatalog.FormatDirectionToolTip(_artistSortBy, _artistSortAscending);

    public LibraryAlbumSortBy AlbumSortBy => _albumSortBy;
    public bool AlbumSortAscending => _albumSortAscending;
    public string AlbumSortDisplayText => LibrarySortCatalog.GetDisplayName(_albumSortBy);
    public string AlbumSortDirectionToolTip =>
        LibrarySortCatalog.FormatDirectionToolTip(_albumSortBy, _albumSortAscending);

    public LibraryArtistDetailSortBy ArtistDetailSortBy => _artistDetailSortBy;
    public bool ArtistDetailSortAscending => _artistDetailSortAscending;
    public string ArtistDetailSortDisplayText => LibrarySortCatalog.GetDisplayName(_artistDetailSortBy);
    public string ArtistDetailSortDirectionToolTip =>
        LibrarySortCatalog.FormatDirectionToolTip(_artistDetailSortBy, _artistDetailSortAscending);

    public bool ShowTopBarSortControls => Page is LibraryPage.Artists or LibraryPage.Albums;
    public string ActiveTopBarSortDisplayText => IsArtistsPage ? ArtistSortDisplayText : AlbumSortDisplayText;
    public bool ActiveTopBarSortAscending => IsArtistsPage ? ArtistSortAscending : AlbumSortAscending;
    public string ActiveTopBarSortDirectionToolTip =>
        IsArtistsPage ? ArtistSortDirectionToolTip : AlbumSortDirectionToolTip;

    public ObservableCollection<LibraryAlbum> SelectedArtistAlbums => _selectedArtistAlbums;

    public void SetArtistSort(LibraryArtistSortBy sortBy)
    {
        var ascending = LibrarySortCatalog.GetDefaultAscending(sortBy);
        _artistSortModifiedByUser = true;
        _artistSortBy = sortBy;
        _artistSortAscending = ascending;
        NotifyArtistSortProperties();
        ApplyArtistSort();
        _ = PersistSortPreferenceAsync(s => s with
        {
            LibraryArtistSortBy = LibrarySortCatalog.ToKey(sortBy),
            LibraryArtistSortAscending = ascending,
        });
    }

    public void ToggleArtistSortDirection()
    {
        _artistSortModifiedByUser = true;
        _artistSortAscending = !_artistSortAscending;
        NotifyArtistSortProperties();
        ApplyArtistSort();
        var sortBy = _artistSortBy;
        var ascending = _artistSortAscending;
        _ = PersistSortPreferenceAsync(s => s with
        {
            LibraryArtistSortBy = LibrarySortCatalog.ToKey(sortBy),
            LibraryArtistSortAscending = ascending,
        });
    }

    public void SetAlbumSort(LibraryAlbumSortBy sortBy)
    {
        var ascending = LibrarySortCatalog.GetDefaultAscending(sortBy);
        _albumSortModifiedByUser = true;
        _albumSortBy = sortBy;
        _albumSortAscending = ascending;
        UpdateRecentlyAddedSortFlag();
        NotifyAlbumSortProperties();
        ApplyAlbumSort();
        _ = PersistSortPreferenceAsync(s => s with
        {
            LibraryAlbumSortBy = LibrarySortCatalog.ToKey(sortBy),
            LibraryAlbumSortAscending = ascending,
        });
    }

    public void ToggleAlbumSortDirection()
    {
        _albumSortModifiedByUser = true;
        _albumSortAscending = !_albumSortAscending;
        NotifyAlbumSortProperties();
        ApplyAlbumSort();
        var sortBy = _albumSortBy;
        var ascending = _albumSortAscending;
        _ = PersistSortPreferenceAsync(s => s with
        {
            LibraryAlbumSortBy = LibrarySortCatalog.ToKey(sortBy),
            LibraryAlbumSortAscending = ascending,
        });
    }

    public void SetArtistDetailSort(LibraryArtistDetailSortBy sortBy)
    {
        var ascending = LibrarySortCatalog.GetDefaultAscending(sortBy);
        _artistDetailSortModifiedByUser = true;
        _artistDetailSortBy = sortBy;
        _artistDetailSortAscending = ascending;
        UpdateRecentlyAddedSortFlag();
        NotifyArtistDetailSortProperties();
        RefreshSelectedArtistAlbums();
        _ = PersistSortPreferenceAsync(s => s with
        {
            LibraryArtistDetailSortBy = LibrarySortCatalog.ToKey(sortBy),
            LibraryArtistDetailSortAscending = ascending,
        });
    }

    public void ToggleArtistDetailSortDirection()
    {
        _artistDetailSortModifiedByUser = true;
        _artistDetailSortAscending = !_artistDetailSortAscending;
        NotifyArtistDetailSortProperties();
        RefreshSelectedArtistAlbums();
        var sortBy = _artistDetailSortBy;
        var ascending = _artistDetailSortAscending;
        _ = PersistSortPreferenceAsync(s => s with
        {
            LibraryArtistDetailSortBy = LibrarySortCatalog.ToKey(sortBy),
            LibraryArtistDetailSortAscending = ascending,
        });
    }

    private async Task HydrateSortPreferencesAsync()
    {
        AppSettings settings;
        try
        {
            settings = await _settingsPersistence.LoadAsync().ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (_cleaned) return;

        var snapshot = new SortPreferencesSnapshot(
            LibrarySortCatalog.ParseArtistSortBy(settings.LibraryArtistSortBy),
            settings.LibraryArtistSortAscending,
            LibrarySortCatalog.ParseAlbumSortBy(settings.LibraryAlbumSortBy),
            settings.LibraryAlbumSortAscending,
            LibrarySortCatalog.ParseArtistDetailSortBy(settings.LibraryArtistDetailSortBy),
            settings.LibraryArtistDetailSortAscending);

        Interlocked.Exchange(ref _pendingHydratedSort, snapshot);
    }

    private void ApplyPendingHydratedSort()
    {
        if (Interlocked.Exchange(ref _pendingHydratedSort, null) is not { } snapshot)
            return;

        if (!_artistSortModifiedByUser)
        {
            _artistSortBy = snapshot.ArtistSortBy;
            _artistSortAscending = snapshot.ArtistSortAscending;
            NotifyArtistSortProperties();
        }

        if (!_albumSortModifiedByUser)
        {
            _albumSortBy = snapshot.AlbumSortBy;
            _albumSortAscending = snapshot.AlbumSortAscending;
            NotifyAlbumSortProperties();
        }

        if (!_artistDetailSortModifiedByUser)
        {
            _artistDetailSortBy = snapshot.ArtistDetailSortBy;
            _artistDetailSortAscending = snapshot.ArtistDetailSortAscending;
            NotifyArtistDetailSortProperties();
        }

        UpdateRecentlyAddedSortFlag();
    }

    private void OnPlayHistoryChanged()
    {
        if (_cleaned || !_usesRecentlyAddedSort)
            return;

        _syncContext.Post(_ =>
        {
            if (_cleaned) return;
            if (_albumSortBy == LibraryAlbumSortBy.RecentlyAdded)
                ApplyAlbumSort();
            if (_artistDetailSortBy == LibraryArtistDetailSortBy.RecentlyAdded)
                RefreshSelectedArtistAlbums();
        }, null);
    }

    private void ApplyArtistSort()
        => _artists.ReplaceAll(LibrarySorter.SortArtists(_rawArtists, _artistSortBy, _artistSortAscending));

    private void ApplyAlbumSort()
    {
        var addedMap = _albumSortBy == LibraryAlbumSortBy.RecentlyAdded
            ? LibrarySorter.BuildAlbumAddedTimestamps(_rawAlbums, _playHistory?.GetSnapshot())
            : null;
        _albums.ReplaceAll(LibrarySorter.SortAlbums(_rawAlbums, _albumSortBy, _albumSortAscending, addedMap));
    }

    private void RefreshSelectedArtistAlbums()
    {
        if (SelectedArtist is not { } artist)
        {
            if (_selectedArtistAlbums.Count > 0)
                _selectedArtistAlbums.ReplaceAll([]);
            return;
        }

        var addedMap = _artistDetailSortBy == LibraryArtistDetailSortBy.RecentlyAdded
            ? LibrarySorter.BuildAlbumAddedTimestamps(artist.Albums, _playHistory?.GetSnapshot())
            : null;
        _selectedArtistAlbums.ReplaceAll(
            LibrarySorter.SortArtistAlbums(artist.Albums, _artistDetailSortBy, _artistDetailSortAscending, addedMap));
    }

    private void UpdateRecentlyAddedSortFlag()
        => _usesRecentlyAddedSort =
            _albumSortBy == LibraryAlbumSortBy.RecentlyAdded ||
            _artistDetailSortBy == LibraryArtistDetailSortBy.RecentlyAdded;

    private void NotifyArtistSortProperties()
    {
        OnPropertyChanged(nameof(ArtistSortBy));
        OnPropertyChanged(nameof(ArtistSortAscending));
        OnPropertyChanged(nameof(ArtistSortDisplayText));
        OnPropertyChanged(nameof(ArtistSortDirectionToolTip));
        NotifyActiveTopBarSortProperties();
    }

    private void NotifyAlbumSortProperties()
    {
        OnPropertyChanged(nameof(AlbumSortBy));
        OnPropertyChanged(nameof(AlbumSortAscending));
        OnPropertyChanged(nameof(AlbumSortDisplayText));
        OnPropertyChanged(nameof(AlbumSortDirectionToolTip));
        NotifyActiveTopBarSortProperties();
    }

    private void NotifyArtistDetailSortProperties()
    {
        OnPropertyChanged(nameof(ArtistDetailSortBy));
        OnPropertyChanged(nameof(ArtistDetailSortAscending));
        OnPropertyChanged(nameof(ArtistDetailSortDisplayText));
        OnPropertyChanged(nameof(ArtistDetailSortDirectionToolTip));
    }

    private void NotifyActiveTopBarSortProperties()
    {
        OnPropertyChanged(nameof(ActiveTopBarSortDisplayText));
        OnPropertyChanged(nameof(ActiveTopBarSortAscending));
        OnPropertyChanged(nameof(ActiveTopBarSortDirectionToolTip));
    }

    private async Task PersistSortPreferenceAsync(Func<AppSettings, AppSettings> mutator)
    {
        try
        {
            await _settingsPersistence.UpdateAsync(mutator).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"保存音乐库排序偏好失败：{ex.Message}");
        }
    }
}
