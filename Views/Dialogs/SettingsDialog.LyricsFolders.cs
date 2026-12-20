using System.Collections.ObjectModel;
using System.Windows;
using DPlayer.Configuration;
using DPlayer.Services;

namespace DPlayer.Views.Dialogs;

public partial class SettingsDialog
{
    private readonly ObservableCollection<string> _lyricsFoldersDraft = new();
    private string[] _initialLyricsFolders = Array.Empty<string>();
    private bool _lyricsFoldersLoaded;

    private void InitializeLyricsFolders()
    {
        LyricsFoldersList.ItemsSource = _lyricsFoldersDraft;
    }

    private void LoadLyricsFolders(AppSettings settings)
    {
        _lyricsFoldersDraft.Clear();
        var normalized = LibraryPathNormalizer.NormalizeMany(settings.LyricsFolders);
        foreach (var folder in normalized)
            _lyricsFoldersDraft.Add(folder);

        _initialLyricsFolders = normalized.ToArray();
        _lyricsFoldersLoaded = true;
    }

    private string[] GetSavedLyricsFolders(string[] existing)
        => _lyricsFoldersLoaded ? _lyricsFoldersDraft.ToArray() : existing;

    private bool HasLyricsFoldersChanged()
        => _lyricsFoldersLoaded &&
           !_initialLyricsFolders.SequenceEqual(_lyricsFoldersDraft, StringComparer.OrdinalIgnoreCase);

    /// <summary>选择自定义歌词搜索目录并加入草稿列表（规范化 + 大小写不敏感去重）。</summary>
    private async void AddLyricsFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await _fileDialog.OpenFolderAsync();
        var normalized = LibraryPathNormalizer.Normalize(folder);
        if (normalized is null) return;
        if (_lyricsFoldersDraft.Contains(normalized, StringComparer.OrdinalIgnoreCase)) return;
        _lyricsFoldersDraft.Add(normalized);
    }

    /// <summary>从草稿列表移除选中的歌词搜索目录（仅改内存，保存才落盘）。</summary>
    private void RemoveLyricsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (LyricsFoldersList.SelectedItem is string selected)
            _lyricsFoldersDraft.Remove(selected);
    }
}
