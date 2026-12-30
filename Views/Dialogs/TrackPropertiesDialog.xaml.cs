using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// Form A 琉璃曲目属性与技术参数检视器（支持单曲双标签详情与多曲批量汇总）。
/// 打开首帧即从内存 <see cref="Track"/> 填充封面与基础信息，随后异步由 <see cref="ITrackInspectorService"/> 回填深度解码参数。
/// </summary>
public partial class TrackPropertiesDialog : Window
{
    private const string EmptyPlaceholder = "—";
    private const string CopiedFeedbackText = "已复制";
    private const int HeroCoverDecodePixelWidth = 128;

    private readonly IReadOnlyList<Track> _tracks;
    private readonly ITrackInspectorService? _inspectorService;
    private readonly CancellationTokenSource _cts = new();
    private readonly DispatcherTimer _copyFeedbackTimer;
    private readonly bool _isUiInitialized;

    private TrackInspectionResult? _currentResult;
    private byte[]? _currentCoverBytes;
    private Button? _activeCopyButton;
    private string _activeCopyOriginalLabel = string.Empty;
    private int _activeTabIndex;
    private bool _isClosed;

    public TrackPropertiesDialog(IReadOnlyList<Track> tracks, ITrackInspectorService? inspectorService = null)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        _tracks = tracks.Where(static t => t is not null && !string.IsNullOrWhiteSpace(t.FilePath)).ToArray();
        _inspectorService = inspectorService;

        _copyFeedbackTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.2),
        };
        _copyFeedbackTimer.Tick += OnCopyFeedbackTimerTick;

        InitializeComponent();
        _isUiInitialized = true;

        var maxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 40);
        MaxHeight = maxHeight;
        if (Height > maxHeight)
            Height = maxHeight;

        ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
        Loaded += OnLoaded;

        ApplyInspectionResult(BuildInitialSeedResult(_tracks));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.RegisterWindow(this, isDialog: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        Loaded -= OnLoaded;
        ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;

        ResetCopyFeedback();
        _copyFeedbackTimer.Tick -= OnCopyFeedbackTimerTick;

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _cts.Dispose();

        base.OnClosed(e);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _inspectorService is null || _tracks.Count == 0)
            return;

        var token = _cts.Token;
        try
        {
            var inspected = await _inspectorService.InspectAsync(_tracks, token).ConfigureAwait(true);
            if (_isClosed || token.IsCancellationRequested)
                return;

            ApplyInspectionResult(inspected);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭触发取消，静默结束
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"TrackPropertiesDialog.InspectAsync failed: {ex.Message}");
        }
    }

    private void OnEffectiveThemeChanged(AppThemeMode _)
    {
        if (!_isClosed)
            UpdateHeroAmbientOverlay();
    }

    private void ApplyInspectionResult(TrackInspectionResult result)
    {
        _currentResult = result;
        ResetCopyFeedback();

        string dialogTitle;
        string heroTitle;
        string heroSubtitle;
        byte[]? coverBytes;
        IReadOnlyList<TrackHeroPill> heroPills;

        if (result.IsBatch && result.Batch is { } batch)
        {
            dialogTitle = string.IsNullOrWhiteSpace(batch.DialogTitle) ? "曲目属性" : batch.DialogTitle;
            heroTitle = batch.HeroTitle;
            heroSubtitle = batch.HeroSubtitle;
            coverBytes = batch.CoverArtBytes;
            heroPills = batch.HeroPills;
            TabBarContainer.Visibility = Visibility.Collapsed;
        }
        else if (result.Single is { } single)
        {
            dialogTitle = string.IsNullOrWhiteSpace(single.DialogTitle) ? "曲目属性" : single.DialogTitle;
            heroTitle = single.HeroTitle;
            heroSubtitle = single.HeroSubtitle;
            coverBytes = single.CoverArtBytes;
            heroPills = single.HeroPills;
            TabBarContainer.Visibility = Visibility.Visible;
        }
        else
        {
            return;
        }

        Title = dialogTitle;
        DialogTitleBar.Title = dialogTitle;

        HeroTitleText.Text = heroTitle;
        HeroTitleText.ToolTip = string.IsNullOrWhiteSpace(heroTitle) ? null : heroTitle;
        HeroSubtitleText.Text = heroSubtitle;
        HeroSubtitleText.ToolTip = string.IsNullOrWhiteSpace(heroSubtitle) ? null : heroSubtitle;
        HeroSubtitleText.Visibility = string.IsNullOrWhiteSpace(heroSubtitle) ? Visibility.Collapsed : Visibility.Visible;

        HeroPillsItemsControl.ItemsSource = heroPills;
        HeroPillsItemsControl.Visibility = heroPills is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;

        _currentCoverBytes = coverBytes;
        UpdateHeroCoverImage(coverBytes);
        UpdateHeroAmbientOverlay();
        RefreshVisibleSections(resetScroll: false);
    }

    private void RefreshVisibleSections(bool resetScroll)
    {
        if (_currentResult is null)
            return;

        if (_currentResult.IsBatch)
        {
            SectionsItemsControl.ItemsSource = _currentResult.Batch?.SummarySections;
        }
        else if (_currentResult.Single is { } single)
        {
            SectionsItemsControl.ItemsSource = _activeTabIndex == 1
                ? single.MetadataTagSections
                : single.AudioAndFileSections;
        }

        if (resetScroll)
            SectionsScrollViewer.ScrollToTop();
    }

    private void UpdateHeroCoverImage(byte[]? coverBytes)
    {
        var bitmap = TryDecodeCoverBitmap(coverBytes);
        if (bitmap is not null)
        {
            HeroCoverImageBrush.ImageSource = bitmap;
            HeroCoverImageBorder.Visibility = Visibility.Visible;
            HeroCoverPlaceholderIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeroCoverImageBrush.ImageSource = null;
            HeroCoverImageBorder.Visibility = Visibility.Collapsed;
            HeroCoverPlaceholderIcon.Visibility = Visibility.Visible;
        }
    }

    private void UpdateHeroAmbientOverlay()
    {
        HeroAmbientOverlay.Background = AlbumAccentSampler.GetAmbientGlowBrush(
            _currentCoverBytes,
            ThemeManager.IsDarkEffective);
    }

    private void InspectorTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isUiInitialized
            || sender is not RadioButton { Tag: string rawTag }
            || !int.TryParse(rawTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tabIndex))
        {
            return;
        }

        if (_activeTabIndex == tabIndex)
            return;

        int previousIndex = _activeTabIndex;
        ResetCopyFeedback();
        _activeTabIndex = tabIndex;
        RefreshVisibleSections(resetScroll: true);
        AnimateTabTransition(previousIndex, tabIndex);
    }

    private void RowCopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string copyText } button || string.IsNullOrWhiteSpace(copyText))
            return;

        if (TrySetClipboardText(copyText))
            ShowCopyFeedback(button, "复制");
    }

    private void RowRevealButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string targetPath } || string.IsNullOrWhiteSpace(targetPath))
            return;

        TrackPropertiesDialogLauncher.RevealDirectFile(this, targetPath);
    }

    private void CopySummaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentResult is null)
            return;

        var summary = TrackPropertiesSummaryFormatter.Format(_currentResult);
        if (!string.IsNullOrWhiteSpace(summary) && TrySetClipboardText(summary))
            ShowCopyFeedback(CopySummaryButton, "复制摘要");
    }

    private void RevealInExplorerButton_Click(object sender, RoutedEventArgs e)
    {
        TrackPropertiesDialogLauncher.RevealTracks(this, _tracks);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowCopyFeedback(Button targetButton, string originalLabel)
    {
        ResetCopyFeedback();
        _activeCopyButton = targetButton;
        _activeCopyOriginalLabel = originalLabel;
        SetButtonDisplayLabel(targetButton, CopiedFeedbackText);
        _copyFeedbackTimer.Start();
    }

    private void OnCopyFeedbackTimerTick(object? sender, EventArgs e) => ResetCopyFeedback();

    private void ResetCopyFeedback()
    {
        _copyFeedbackTimer.Stop();
        if (_activeCopyButton is { } button)
        {
            SetButtonDisplayLabel(button, _activeCopyOriginalLabel);
            _activeCopyButton = null;
            _activeCopyOriginalLabel = string.Empty;
        }
    }

    private void SetButtonDisplayLabel(Button button, string label)
    {
        if (ReferenceEquals(button, CopySummaryButton))
            CopySummaryButtonText.Text = label;
        else
            button.Content = label;
    }

    private static bool TrySetClipboardText(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static BitmapImage? TryDecodeCoverBitmap(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return null;

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = HeroCoverDecodePixelWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static TrackInspectionResult BuildInitialSeedResult(IReadOnlyList<Track> tracks) => tracks.Count switch
    {
        > 1 => BuildBatchSeedResult(tracks),
        1 => BuildSingleSeedResult(tracks[0]),
        _ => TrackInspectionResult.FromSingle(new TrackPropertiesReport(
            "曲目属性", string.Empty, false, null, "未选择曲目", string.Empty, null, [], [], [])),
    };

    private static TrackInspectionResult BuildSingleSeedResult(Track track)
    {
        bool isCue = TrackLocator.TryParseCueTrack(track.FilePath, out var rawCuePath, out int cueTrackNo);
        string physicalPath = isCue ? rawCuePath : TrackLocator.GetPhysicalPath(track.FilePath);
        string extBadge = string.IsNullOrWhiteSpace(physicalPath)
            ? string.Empty
            : Path.GetExtension(physicalPath).TrimStart('.').ToUpperInvariant();

        var pills = new List<TrackHeroPill>(4);
        if (!string.IsNullOrEmpty(extBadge))
            pills.Add(new TrackHeroPill(extBadge, IsAccent: true));
        if (isCue && cueTrackNo > 0)
            pills.Add(new TrackHeroPill($"CUE #{cueTrackNo:D2}", IsAccent: true));
        if (track.SampleRate is > 0)
            pills.Add(new TrackHeroPill($"{(track.SampleRate.Value / 1000.0).ToString("0.#", CultureInfo.InvariantCulture)} kHz", IsAccent: false));
        if (track.Duration > TimeSpan.Zero)
            pills.Add(new TrackHeroPill(FormatDuration(track.Duration), IsAccent: false));

        string heroTitle = !string.IsNullOrWhiteSpace(track.Title) ? track.Title.Trim() : Path.GetFileNameWithoutExtension(physicalPath);
        string heroSubtitle = FormatArtistAlbumSubtitle(track.Artist, track.Album);
        string? trimmedPath = NullIfWhiteSpace(physicalPath);

        var audioSection = new TrackPropertySection("音频规格", [
            new TrackPropertyRow("编码格式", string.IsNullOrEmpty(extBadge) ? EmptyPlaceholder : extBadge),
            new TrackPropertyRow("时长", track.Duration > TimeSpan.Zero ? FormatDuration(track.Duration) : EmptyPlaceholder, UseMonospace: true),
            new TrackPropertyRow("采样率", track.SampleRate is > 0 ? $"{track.SampleRate.Value.ToString("N0", CultureInfo.InvariantCulture)} Hz" : EmptyPlaceholder, UseMonospace: true),
        ]);
        var fileSection = new TrackPropertySection("文件信息", [
            new TrackPropertyRow("文件名", trimmedPath is null ? EmptyPlaceholder : Path.GetFileName(trimmedPath)),
            new TrackPropertyRow(isCue ? "CUE 路径" : "文件路径", ValueOrPlaceholder(physicalPath), UseMonospace: true, CopyText: trimmedPath, RevealTargetPath: trimmedPath),
        ]);
        var tagSection = new TrackPropertySection("基础标签", [
            new TrackPropertyRow("标题", ValueOrPlaceholder(track.Title)),
            new TrackPropertyRow("艺术家", ValueOrPlaceholder(track.Artist)),
            new TrackPropertyRow("专辑", ValueOrPlaceholder(track.Album)),
            new TrackPropertyRow("音轨号", FormatPositiveInt(track.TrackNumber), UseMonospace: true),
            new TrackPropertyRow("碟号", FormatPositiveInt(track.DiscNumber), UseMonospace: true),
            new TrackPropertyRow("年份", FormatPositiveInt(track.Year), UseMonospace: true),
            new TrackPropertyRow("流派", ValueOrPlaceholder(track.Genre)),
        ]);

        return TrackInspectionResult.FromSingle(new TrackPropertiesReport(
            "曲目属性", track.FilePath, isCue, isCue && cueTrackNo > 0 ? cueTrackNo : null,
            heroTitle, heroSubtitle, track.AlbumArt, pills, [audioSection, fileSection], [tagSection]));
    }

    private static TrackInspectionResult BuildBatchSeedResult(IReadOnlyList<Track> tracks)
    {
        int count = tracks.Count;
        var totalDuration = TimeSpan.FromTicks(tracks.Sum(static t => Math.Max(0L, t.Duration.Ticks)));
        int distinctFiles = tracks
            .Select(static t => TrackLocator.GetPhysicalPath(t.FilePath))
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        byte[]? cover = tracks.FirstOrDefault(static t => t.AlbumArt is { Length: > 0 })?.AlbumArt;

        var artists = tracks.Select(static t => t.Artist?.Trim()).Where(static a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var albums = tracks.Select(static t => t.Album?.Trim()).Where(static a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string subtitle = artists.Length == 1 && albums.Length == 1
            ? $"{artists[0]} · {albums[0]}"
            : $"涉及 {Math.Max(1, artists.Length)} 位艺术家 · {Math.Max(1, albums.Length)} 张专辑";

        var pills = new List<TrackHeroPill>(2) { new($"{count} 首曲目", IsAccent: true) };
        if (totalDuration > TimeSpan.Zero)
            pills.Add(new TrackHeroPill(FormatDuration(totalDuration), IsAccent: false));

        var summarySection = new TrackPropertySection("批量汇总", [
            new TrackPropertyRow("选中曲目数", $"{count} 首", UseMonospace: true),
            new TrackPropertyRow("合计总时长", FormatDuration(totalDuration), UseMonospace: true),
            new TrackPropertyRow("关联物理文件", $"{distinctFiles} 个", UseMonospace: true),
        ]);

        return TrackInspectionResult.FromBatch(new TrackBatchPropertiesReport(
            $"曲目属性（共 {count} 首）", count, tracks.Select(static t => t.FilePath).ToArray(),
            $"已选 {count} 首曲目", subtitle, cover, pills, totalDuration, distinctFiles, 0L, 0, null, [summarySection]));
    }

    private static string FormatArtistAlbumSubtitle(string? artist, string? album) =>
        (!string.IsNullOrWhiteSpace(artist), !string.IsNullOrWhiteSpace(album)) switch
        {
            (true, true) => $"{artist!.Trim()} · {album!.Trim()}",
            (true, false) => artist!.Trim(),
            (false, true) => album!.Trim(),
            _ => string.Empty,
        };

    private static string FormatDuration(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        return d.TotalHours >= 1.0 ? $"{(int)d.TotalHours}:{d.Minutes:D2}:{d.Seconds:D2}" : $"{d.Minutes:D2}:{d.Seconds:D2}";
    }

    private static string FormatPositiveInt(int? value)
        => value is > 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : EmptyPlaceholder;

    private static string ValueOrPlaceholder(string? value)
        => string.IsNullOrWhiteSpace(value) ? EmptyPlaceholder : value.Trim();

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
