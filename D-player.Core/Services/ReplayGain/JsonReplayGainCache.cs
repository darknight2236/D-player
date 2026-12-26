using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DPlayer.Configuration;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// replaygain-cache.json 的 JSON 持久化实现（紧凑 JSON 序列化，已规范化快照免拷贝写盘）。
/// </summary>
public sealed class JsonReplayGainCache : IReplayGainCache
{
    private const int SupportedSchemaVersion = 1;
    private const string CacheFileName = "replaygain-cache.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = DPlayerJsonContext.Default,
    };

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _path;

    public JsonReplayGainCache(DPlayerDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var dir = paths.Directory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, CacheFileName);
    }

    public void Dispose() => _lock.Dispose();

    public string NormalizeKey(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return TrackLocator.NormalizeUpperKey(filePath);
    }

    public async Task<ReplayGainCacheDocument> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
                return new ReplayGainCacheDocument();

            var text = await JsonFileStore.ReadAllTextAsync(_path).ConfigureAwait(false);
            var doc = JsonSerializer.Deserialize<ReplayGainCacheDocument>(text, JsonOptions);
            if (doc is null || doc.SchemaVersion != SupportedSchemaVersion)
                return new ReplayGainCacheDocument();

            var normalizedEntries = new Dictionary<string, ReplayGainCacheEntry>(StringComparer.OrdinalIgnoreCase);
            if (doc.Entries is not null)
            {
                foreach (var (key, entry) in doc.Entries)
                {
                    if (entry is not null && TryNormalizeKey(key, out var normalizedKey))
                        normalizedEntries[normalizedKey] = entry;
                }
            }

            return new ReplayGainCacheDocument
            {
                SchemaVersion = doc.SchemaVersion,
                Entries = normalizedEntries,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new ReplayGainCacheDocument();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(ReplayGainCacheDocument document, CancellationToken ct = default)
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

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(_path))
                File.Delete(_path);
        }
        finally
        {
            _lock.Release();
        }
    }

    private ReplayGainCacheDocument NormalizeDocumentForSave(ReplayGainCacheDocument document)
    {
        var entries = new Dictionary<string, ReplayGainCacheEntry>(StringComparer.OrdinalIgnoreCase);
        if (document.Entries is not null)
        {
            foreach (var (key, entry) in document.Entries)
            {
                if (entry is not null)
                    entries[NormalizeKey(key)] = entry;
            }
        }

        return new ReplayGainCacheDocument
        {
            SchemaVersion = document.SchemaVersion,
            Entries = entries,
        };
    }

    private static bool IsAlreadyNormalized(ReplayGainCacheDocument document)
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
        if (TrackLocator.TryNormalizeKey(filePath, out var key))
        {
            normalized = key.ToUpperInvariant();
            return true;
        }

        normalized = string.Empty;
        return false;
    }
}
