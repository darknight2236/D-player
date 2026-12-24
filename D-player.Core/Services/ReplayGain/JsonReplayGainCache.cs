using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DPlayer.Configuration;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// replaygain-cache.json 的 JSON 持久化实现。
/// </summary>
public sealed class JsonReplayGainCache : IReplayGainCache
{
    private const int SupportedSchemaVersion = 1;
    private const string CacheFileName = "replaygain-cache.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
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
        return Path.GetFullPath(filePath).ToUpperInvariant();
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

        var normalized = NormalizeDocumentForSave(document);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            await JsonFileStore.WriteAtomicAsync(_path, normalized, JsonOptions)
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

    private static bool TryNormalizeKey(string? filePath, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            normalized = string.Empty;
            return false;
        }

        try
        {
            normalized = Path.GetFullPath(filePath).ToUpperInvariant();
            return true;
        }
        catch
        {
            normalized = string.Empty;
            return false;
        }
    }
}
