using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DPlayer.Configuration;
using DPlayer.Models;

namespace DPlayer.Services.PlayHistory;

/// <summary>
/// play-history.json 的 JSON 持久化实现（紧凑序列化、原子写盘、损坏文件只读兜底不覆盖）。
/// </summary>
public sealed class JsonPlayHistoryStore : IPlayHistoryStore
{
    private const int SupportedSchemaVersion = 1;
    private const string HistoryFileName = "play-history.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = DPlayerJsonContext.Default,
    };

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _path;

    public JsonPlayHistoryStore(DPlayerDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var dir = paths.Directory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, HistoryFileName);
    }

    public void Dispose() => _lock.Dispose();

    public string NormalizeKey(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return TrackLocator.NormalizeUpperKey(filePath);
    }

    public async Task<PlayHistoryDocument> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
                return CreateEmptyDocument();

            var text = await JsonFileStore.ReadAllTextAsync(_path).ConfigureAwait(false);
            var doc = JsonSerializer.Deserialize<PlayHistoryDocument>(text, JsonOptions);
            if (doc is null || doc.SchemaVersion != SupportedSchemaVersion)
                return CreateEmptyDocument();

            var normalizedEntries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);
            if (doc.Entries is not null)
            {
                foreach (var (key, entry) in doc.Entries)
                {
                    if (entry is not null && TryNormalizeKey(key, out var normalizedKey))
                        normalizedEntries[normalizedKey] = entry;
                }
            }

            return new PlayHistoryDocument
            {
                SchemaVersion = SupportedSchemaVersion,
                BackfillCompleted = doc.BackfillCompleted,
                Entries = normalizedEntries,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return CreateEmptyDocument();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(PlayHistoryDocument document, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var toSave = IsAlreadyNormalized(document) ? document : NormalizeDocumentForSave(document);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            await JsonFileStore.WriteAtomicAsync(_path, toSave, JsonOptions)
                .ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static PlayHistoryDocument CreateEmptyDocument() =>
        new()
        {
            SchemaVersion = SupportedSchemaVersion,
            BackfillCompleted = false,
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase),
        };

    private PlayHistoryDocument NormalizeDocumentForSave(PlayHistoryDocument document)
    {
        var entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);
        if (document.Entries is not null)
        {
            foreach (var (key, entry) in document.Entries)
            {
                if (entry is not null)
                    entries[NormalizeKey(key)] = entry;
            }
        }

        return new PlayHistoryDocument
        {
            SchemaVersion = document.SchemaVersion,
            BackfillCompleted = document.BackfillCompleted,
            Entries = entries,
        };
    }

    private static bool IsAlreadyNormalized(PlayHistoryDocument document)
    {
        if (document.Entries is null)
            return false;

        foreach (var (key, entry) in document.Entries)
        {
            if (entry is null || !IsNormalizedDriveKey(key))
                return false;
        }

        return true;
    }

    private static bool IsNormalizedDriveKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length < 3)
            return false;

        if (!char.IsAsciiLetterUpper(key[0]) || key[1] != ':' || key[2] != '\\')
            return false;

        if (key.Length == 3)
            return true;

        var pathEnd = key.Length;
        var sepIndex = key.LastIndexOf(TrackLocator.Separator);
        if (sepIndex >= 0)
        {
            if (key.Length - sepIndex != 3
                || !char.IsAsciiDigit(key[sepIndex + 1])
                || !char.IsAsciiDigit(key[sepIndex + 2])
                || (key[sepIndex + 1] == '0' && key[sepIndex + 2] == '0'))
                return false;

            pathEnd = sepIndex;
            if (pathEnd <= 3 + AudioConstants.CueExtension.Length
                || !key.AsSpan(0, pathEnd).EndsWith(".CUE".AsSpan(), StringComparison.Ordinal))
                return false;
        }

        var last = key[pathEnd - 1];
        if (last is '\\' or '.' or ' ')
            return false;

        var segmentStart = 3;
        for (var i = 3; i < pathEnd; i++)
        {
            var c = key[i];
            if (c < 32 || c is '/' or ':' or '~' or TrackLocator.Separator || char.IsLower(c))
                return false;

            if (c == '\\')
            {
                if (i == segmentStart || IsDotSegment(key, segmentStart, i))
                    return false;
                segmentStart = i + 1;
            }
        }

        return !IsDotSegment(key, segmentStart, pathEnd);
    }

    private static bool IsDotSegment(string key, int start, int end)
    {
        var len = end - start;
        return (len == 1 && key[start] == '.')
            || (len == 2 && key[start] == '.' && key[start + 1] == '.');
    }

    private static bool TryNormalizeKey(string? filePath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        foreach (var ch in filePath)
        {
            if (ch < 32)
                return false;
        }

        if (filePath.Contains(TrackLocator.Separator) && !TrackLocator.IsCueTrack(filePath))
            return false;

        if (TrackLocator.TryNormalizeKey(filePath, out var key))
        {
            normalized = key.ToUpperInvariant();
            return true;
        }

        return false;
    }
}
