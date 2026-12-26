namespace DPlayer.Services.Cue;

public sealed record AudioFileHeaderInfo(TimeSpan Duration, int? SampleRate);

public sealed record CueFileSection(
    string DeclaredFileName,
    string? ResolvedAudioFilePath,
    IReadOnlyList<CueTrackEntry> Tracks);

public sealed record CueTrackEntry(
    int TrackNumber,
    string VirtualPath,
    string AudioFilePath,
    string Title,
    string? Artist,
    string? Album,
    string? Genre,
    int? Year,
    int? DiscNumber,
    long StartCueFrames,
    long? EndCueFrames,
    TimeSpan StartTime,
    TimeSpan? EndTime);

public sealed record CueSheet(
    string CueFilePath,
    long CueLastWriteTimeUtcTicks,
    long CueFileSizeBytes,
    string? AlbumTitle,
    string? AlbumPerformer,
    string? Genre,
    int? Year,
    int? DiscNumber,
    IReadOnlyList<CueFileSection> FileSections,
    IReadOnlyList<CueTrackEntry> Tracks,
    bool IsMultiFileMirrorCue,
    IReadOnlySet<string> CoveredAudioPaths);
