using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DPlayer.Configuration;
using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// library-cache.json 的 JSON 实现(Phase 10)。
/// 所有文件夹绑定歌单共用一个缓存文件, 按 SourceFolder 路径分组。
/// LoadAsync 绝不抛(失败回空列表), SaveAsync IO 失败抛 IOException。
/// </summary>
public sealed class JsonLibraryCache : ILibraryCache, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = DPlayerJsonContext.Default,
    };

    private readonly record struct FileStamp(
        bool Exists,
        long Length,
        long LastWriteTimeUtcTicks,
        long CreationTimeUtcTicks);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _path;
    private Dictionary<string, List<LibraryCacheEntry>> _cachedRoots = new(StringComparer.Ordinal);
    private Dictionary<string, IReadOnlyList<LibraryCacheEntry>> _cachedReadOnly = new(StringComparer.Ordinal);
    private HashSet<string> _rootsMissingDiscNumber = new(StringComparer.Ordinal);
    private FileStamp _lastStamp;
    private bool _loaded;

    public JsonLibraryCache(DPlayerDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var dir = paths.Directory;
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "library-cache.json");
    }

    public void Dispose() => _lock.Dispose();

    public async Task<IReadOnlyList<LibraryCacheEntry>> LoadAsync(string folderPath)
    {
        ArgumentNullException.ThrowIfNull(folderPath);
        var key = NormalizePath(folderPath);

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await EnsureLoadedLockedAsync(throwOnReadError: false).ConfigureAwait(false);

            if (_rootsMissingDiscNumber.Contains(key))
                return Array.Empty<LibraryCacheEntry>();

            return _cachedReadOnly.TryGetValue(key, out var entries)
                ? entries
                : Array.Empty<LibraryCacheEntry>();
        }
        catch
        {
            return Array.Empty<LibraryCacheEntry>();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(string folderPath, IReadOnlyList<LibraryCacheEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(folderPath);
        ArgumentNullException.ThrowIfNull(entries);
        var key = NormalizePath(folderPath);

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await EnsureLoadedLockedAsync(throwOnReadError: true).ConfigureAwait(false);

            var updatedList = new List<LibraryCacheEntry>(entries);
            var hadPrev = _cachedRoots.TryGetValue(key, out var prevList);
            var hadPrevReadOnly = _cachedReadOnly.TryGetValue(key, out var prevReadOnly);
            var wasMissingDisc = _rootsMissingDiscNumber.Remove(key);

            _cachedRoots[key] = updatedList;
            _cachedReadOnly[key] = updatedList.AsReadOnly();

            try
            {
                await JsonFileStore.WriteAtomicAsync(_path, _cachedRoots, JsonOptions)
                    .ConfigureAwait(false);
            }
            catch
            {
                if (hadPrev && prevList is not null) _cachedRoots[key] = prevList;
                else _cachedRoots.Remove(key);
                if (hadPrevReadOnly && prevReadOnly is not null) _cachedReadOnly[key] = prevReadOnly;
                else _cachedReadOnly.Remove(key);
                if (wasMissingDisc) _rootsMissingDiscNumber.Add(key);
                _loaded = false;
                _lastStamp = default;
                throw;
            }

            _lastStamp = GetFileStamp(_path);
            _loaded = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task EnsureLoadedLockedAsync(bool throwOnReadError)
    {
        var currentStamp = GetFileStamp(_path);
        if (_loaded && currentStamp == _lastStamp)
            return;

        if (!currentStamp.Exists)
        {
            ResetMemoryCache(currentStamp);
            return;
        }

        byte[] utf8Bytes;
        try
        {
            utf8Bytes = await File.ReadAllBytesAsync(_path).ConfigureAwait(false);
        }
        catch
        {
            // 瞬时读失败（如杀软/外部工具独占）绝不能绑定真实 FileStamp，
            // 否则后续 LoadAsync 会持续返回空，且 SaveAsync 可能用空内存态覆盖其他根目录。
            ResetMemoryCache(default, loaded: false);
            if (throwOnReadError)
                throw;
            return;
        }

        // 兼容外部写入的 UTF-8 BOM 前缀（与旧 JsonFileStore.ReadAllTextAsync 行为一致）。
        ReadOnlyMemory<byte> payload = utf8Bytes.Length >= 3
            && utf8Bytes[0] == 0xEF
            && utf8Bytes[1] == 0xBB
            && utf8Bytes[2] == 0xBF
                ? utf8Bytes.AsMemory(3)
                : utf8Bytes;

        if (payload.Length == 0)
        {
            ResetMemoryCache(currentStamp);
            return;
        }

        var roots = new Dictionary<string, List<LibraryCacheEntry>>(StringComparer.Ordinal);
        var readOnly = new Dictionary<string, IReadOnlyList<LibraryCacheEntry>>(StringComparer.Ordinal);
        var missingDisc = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            // 单遍解析：同步完成 DiscNumber 属性键升级检测与条目反序列化，消除双解析。
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                ResetMemoryCache(currentStamp);
                return;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Array)
                {
                    ResetMemoryCache(currentStamp);
                    return;
                }

                var list = new List<LibraryCacheEntry>(prop.Value.GetArrayLength());
                bool firstChecked = false;
                bool lacksDiscNumber = false;
                foreach (var elem in prop.Value.EnumerateArray())
                {
                    if (!firstChecked)
                    {
                        firstChecked = true;
                        lacksDiscNumber = elem.ValueKind != JsonValueKind.Object
                            || !elem.TryGetProperty(nameof(LibraryCacheEntry.DiscNumber), out _);
                    }

                    var entry = elem.Deserialize<LibraryCacheEntry>(JsonOptions);
                    if (entry is not null)
                        list.Add(entry);
                }

                roots[prop.Name] = list;
                readOnly[prop.Name] = list.AsReadOnly();
                if (list.Count > 0 && lacksDiscNumber)
                    missingDisc.Add(prop.Name);
            }
        }
        catch
        {
            ResetMemoryCache(currentStamp);
            return;
        }

        _cachedRoots = roots;
        _cachedReadOnly = readOnly;
        _rootsMissingDiscNumber = missingDisc;
        _lastStamp = currentStamp;
        _loaded = true;
    }

    private void ResetMemoryCache(FileStamp stamp, bool loaded = true)
    {
        _cachedRoots = new Dictionary<string, List<LibraryCacheEntry>>(StringComparer.Ordinal);
        _cachedReadOnly = new Dictionary<string, IReadOnlyList<LibraryCacheEntry>>(StringComparer.Ordinal);
        _rootsMissingDiscNumber = new HashSet<string>(StringComparer.Ordinal);
        _lastStamp = stamp;
        _loaded = loaded;
    }

    private static FileStamp GetFileStamp(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            return default;
        return new FileStamp(true, info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
    }
}
