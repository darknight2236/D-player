using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using DPlayer.Services;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 可复用的目录列表编辑卡片（承载标题、说明、去重草稿列表与添加/移除操作）。
/// 置于 DPlayer.Views.Dialogs 命名空间，避免引入 Views.Dialogs -> Views.Controls 循环依赖。
/// </summary>
public partial class FolderListEditor : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(
            nameof(Title),
            typeof(string),
            typeof(FolderListEditor),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(
            nameof(Description),
            typeof(string),
            typeof(FolderListEditor),
            new PropertyMetadata(string.Empty));

    private readonly ObservableCollection<string> _draft = new();
    private string[] _initialFolders = Array.Empty<string>();
    private bool _isDraftLoaded;

    public FolderListEditor()
    {
        InitializeComponent();
        FoldersList.ItemsSource = _draft;
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public IFileDialogService? FileDialogService { get; set; }

    public ObservableCollection<string> DraftFolders => _draft;

    public bool IsDraftLoaded => _isDraftLoaded;

    public bool HasChanges =>
        _isDraftLoaded &&
        !_initialFolders.SequenceEqual(
            LibraryPathNormalizer.NormalizeMany(_draft),
            StringComparer.OrdinalIgnoreCase);

    public void Load(IEnumerable<string>? folders)
    {
        _draft.Clear();
        var normalized = LibraryPathNormalizer.NormalizeMany(folders);
        foreach (var folder in normalized)
            _draft.Add(folder);

        _initialFolders = normalized.ToArray();
        _isDraftLoaded = true;
    }

    /// <summary>
    /// 仅当初始加载成功后才返回草稿列表，避免加载失败时用空列表覆盖既有配置。
    /// </summary>
    public string[] GetFoldersToSave(string[] existing)
        => _isDraftLoaded ? _draft.ToArray() : existing;

    public bool TryAddFolder(string? folder)
    {
        var normalized = LibraryPathNormalizer.Normalize(folder);
        if (normalized is null)
            return false;

        if (_draft.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            return false;

        _draft.Add(normalized);
        return true;
    }

    public async Task<bool> AddFolderAsync()
    {
        if (FileDialogService is null)
            return false;

        var folder = await FileDialogService.OpenFolderAsync().ConfigureAwait(true);
        return TryAddFolder(folder);
    }

    public bool RemoveSelectedFolder()
        => FoldersList.SelectedItem is string selected && _draft.Remove(selected);

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
        => await AddFolderAsync();

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
        => RemoveSelectedFolder();
}
