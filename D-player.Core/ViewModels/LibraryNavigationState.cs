namespace DPlayer.ViewModels;

internal sealed class LibraryNavigationState
{
    private readonly Action<string> _onPropertyChanged;
    private LibraryPage _page = LibraryPage.Artists;
    private LibraryArtist? _selectedArtist;
    private LibraryAlbum? _selectedAlbum;
    private bool _albumOpenedFromArtist;
    private LibraryNavigationSnapshot? _searchReturn;

    internal LibraryNavigationState(Action<string> onPropertyChanged)
    {
        ArgumentNullException.ThrowIfNull(onPropertyChanged);
        _onPropertyChanged = onPropertyChanged;
    }

    internal LibraryPage Page
    {
        get => _page;
        set
        {
            if (_page == value) return;
            _page = value;
            _onPropertyChanged(nameof(LibraryViewModel.Page));
        }
    }

    internal LibraryArtist? SelectedArtist
    {
        get => _selectedArtist;
        set
        {
            if (ReferenceEquals(_selectedArtist, value)) return;
            _selectedArtist = value;
            _onPropertyChanged(nameof(LibraryViewModel.SelectedArtist));
        }
    }

    internal LibraryAlbum? SelectedAlbum
    {
        get => _selectedAlbum;
        set
        {
            if (ReferenceEquals(_selectedAlbum, value)) return;
            _selectedAlbum = value;
            _onPropertyChanged(nameof(LibraryViewModel.SelectedAlbum));
        }
    }

    internal bool AlbumOpenedFromArtist => _albumOpenedFromArtist;

    internal void OpenArtist(LibraryArtist artist)
    {
        SelectedArtist = artist;
        SelectedAlbum = null;
        Page = LibraryPage.ArtistDetail;
    }

    internal void OpenAlbum(LibraryAlbum album, bool fromArtist)
    {
        _albumOpenedFromArtist = fromArtist;
        SelectedAlbum = album;
        Page = LibraryPage.AlbumDetail;
    }

    internal void EnterSearch()
    {
        if (Page == LibraryPage.Search) return;
        _searchReturn = CurrentNavigation();
        Page = LibraryPage.Search;
    }

    internal void ClearSearchReturn() => _searchReturn = null;

    internal void ClearSearchContext()
    {
        _searchReturn = null;
        SelectedArtist = null;
        SelectedAlbum = null;
    }

    internal void NavigateBack()
    {
        if (Page == LibraryPage.AlbumDetail && _albumOpenedFromArtist)
        {
            SelectedAlbum = null;
            Page = LibraryPage.ArtistDetail;
        }
        else if (Page == LibraryPage.AlbumDetail)
        {
            SelectedAlbum = null;
            Page = LibraryPage.Albums;
        }
        else if (Page == LibraryPage.ArtistDetail)
        {
            SelectedArtist = null;
            Page = LibraryPage.Artists;
        }
    }

    internal LibraryNavigationSnapshot CaptureNavigation(
        IReadOnlyList<LibraryArtist> artists,
        IReadOnlyList<LibraryAlbum> albums)
    {
        if (Page != LibraryPage.Search)
            return CurrentNavigation();

        return ResolveNavigation(_searchReturn ?? new ArtistsNavigation(), artists, albums);
    }

    internal LibraryNavigationSnapshot ResolveNavigation(
        LibraryNavigationSnapshot snapshot,
        IReadOnlyList<LibraryArtist> artists,
        IReadOnlyList<LibraryAlbum> albums)
    {
        switch (snapshot)
        {
            case ArtistDetailNavigation detail:
            {
                var artist = FindArtist(artists, detail.ArtistName);
                return artist is null
                    ? new ArtistsNavigation()
                    : new ArtistDetailNavigation(artist.Name);
            }
            case AlbumDetailNavigation detail:
            {
                var album = FindAlbum(albums, detail.Album);
                if (album is null)
                    return new AlbumsNavigation();

                var artist = detail.OpenedFromArtist
                    ? FindArtist(artists, detail.ArtistName)
                    : null;
                return new AlbumDetailNavigation(
                    artist?.Name,
                    LibraryIdentity.AlbumOf(album),
                    detail.OpenedFromArtist && artist is not null,
                    album.Tracks.FirstOrDefault()?.FilePath);
            }
            case AlbumsNavigation:
                return new AlbumsNavigation();
            default:
                return new ArtistsNavigation();
        }
    }

    internal LibraryAlbum? RestoreSearchReturn(
        IReadOnlyList<LibraryArtist> artists,
        IReadOnlyList<LibraryAlbum> albums)
    {
        var resolved = _searchReturn is { } pending
            ? ResolveNavigation(pending, artists, albums)
            : new ArtistsNavigation();
        _searchReturn = null;
        SelectedArtist = null;
        SelectedAlbum = null;
        _albumOpenedFromArtist = false;

        switch (resolved)
        {
            case ArtistDetailNavigation detail:
                SelectedArtist = FindArtist(artists, detail.ArtistName);
                Page = SelectedArtist is null
                    ? LibraryPage.Artists
                    : LibraryPage.ArtistDetail;
                return null;
            case AlbumDetailNavigation detail:
                SelectedAlbum = FindAlbum(albums, detail.Album);
                if (SelectedAlbum is null)
                {
                    Page = LibraryPage.Albums;
                    return null;
                }
                SelectedArtist = FindArtist(artists, detail.ArtistName);
                _albumOpenedFromArtist =
                    detail.OpenedFromArtist && SelectedArtist is not null;
                Page = LibraryPage.AlbumDetail;
                return SelectedAlbum;
            case AlbumsNavigation:
                Page = LibraryPage.Albums;
                return null;
            default:
                Page = LibraryPage.Artists;
                return null;
        }
    }

    internal void ReconcileAfterGrouping(
        IReadOnlyList<LibraryArtist> artists,
        IReadOnlyList<LibraryAlbum> albums,
        string? selectedArtistName,
        LibraryAlbumKey? selectedAlbumKey)
    {
        if (selectedArtistName is not null)
        {
            SelectedArtist = FindArtist(artists, selectedArtistName);
            if (SelectedArtist is null && Page == LibraryPage.ArtistDetail)
                Page = LibraryPage.Artists;
        }

        if (selectedAlbumKey is { } key)
        {
            SelectedAlbum = FindAlbum(albums, key);
            if (SelectedAlbum is null && Page == LibraryPage.AlbumDetail)
                Page = LibraryPage.Albums;
        }
    }

    private LibraryNavigationSnapshot CurrentNavigation() => Page switch
    {
        LibraryPage.ArtistDetail when SelectedArtist is { } artist =>
            new ArtistDetailNavigation(artist.Name),
        LibraryPage.AlbumDetail when SelectedAlbum is { } album =>
            new AlbumDetailNavigation(
                SelectedArtist?.Name,
                LibraryIdentity.AlbumOf(album),
                _albumOpenedFromArtist,
                album.Tracks.FirstOrDefault()?.FilePath),
        LibraryPage.Albums => new AlbumsNavigation(),
        _ => new ArtistsNavigation(),
    };

    private static LibraryArtist? FindArtist(IReadOnlyList<LibraryArtist> artists, string? name)
        => name is null
            ? null
            : artists.FirstOrDefault(candidate => string.Equals(
                candidate.Name, name, StringComparison.CurrentCultureIgnoreCase));

    private static LibraryAlbum? FindAlbum(IReadOnlyList<LibraryAlbum> albums, LibraryAlbumKey key)
        => albums.FirstOrDefault(candidate =>
            LibraryIdentity.AlbumComparer.Equals(LibraryIdentity.AlbumOf(candidate), key));
}
