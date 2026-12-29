using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;

namespace DPlayer.Views;

/// <summary>
/// Phase 36 纯 Win32 系统托盘宿主（零 UseWindowsForms、零第三方依赖）：
/// 复用主窗口 HWND 挂载 Shell_NotifyIconW、矢量 DPI 图标（并同步为 MainWindow.Icon）、
/// Explorer 重启自动重挂、跨进程单实例激活消息监听及带模态守卫的深色右键菜单。
/// </summary>
internal sealed class SystemTrayHost : IDisposable
{
    internal const int WmTrayCallback = 0x8000 + 0x36; // WM_APP + 0x36
    private const uint TrayIconId = 1;
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint WmNull = 0x0000;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const string FallbackNoteGeometry =
        "M9,18 V5 L21,3 V16 M3,18 A3,3 0 1 0 9,18 A3,3 0 1 0 3,18 M15,16 A3,3 0 1 0 21,16 A3,3 0 1 0 15,16";

    private readonly nint _hwnd;
    private readonly Dispatcher _dispatcher;
    private readonly HwndSource? _hwndSource;
    private readonly MainViewModel _vm;
    private readonly uint _activateMessageId;
    private readonly uint _wmTaskbarCreated;
    private readonly Func<bool> _hasOpenModalChild;
    private readonly Action _restoreWindow;
    private readonly Action _requestExit;

    private readonly ContextMenu _menu;
    private readonly MenuItem _playPauseItem;
    private readonly MenuItem _prevItem;
    private readonly MenuItem _nextItem;
    private readonly MenuItem _muteItem;
    private readonly MenuItem _miniPlayerItem;
    private readonly MenuItem _desktopLyricsItem;
    private readonly MenuItem _lockDesktopLyricsItem;
    private readonly MenuItem _showItem;
    private readonly MenuItem _exitItem;

    private nint _hIcon;
    private string _lastTooltip = string.Empty;
    private bool _iconAdded;
    private volatile bool _disposed;

    public SystemTrayHost(
        Window hostWindow,
        nint hwnd,
        MainViewModel vm,
        uint activateMessageId,
        Func<bool> hasOpenModalChild,
        Action restoreWindow,
        Action requestExit)
    {
        ArgumentNullException.ThrowIfNull(hostWindow);
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(hasOpenModalChild);
        ArgumentNullException.ThrowIfNull(restoreWindow);
        ArgumentNullException.ThrowIfNull(requestExit);

        _hwnd = hwnd;
        _dispatcher = hostWindow.Dispatcher;
        _vm = vm;
        _activateMessageId = activateMessageId;
        _hasOpenModalChild = hasOpenModalChild;
        _restoreWindow = restoreWindow;
        _requestExit = requestExit;
        _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        (_menu, _playPauseItem, _prevItem, _nextItem, _muteItem, _miniPlayerItem, _desktopLyricsItem, _lockDesktopLyricsItem, _showItem, _exitItem) = BuildDarkMenu();
        _menu.Closed += (_, _) =>
        {
            if (!_disposed && _hwnd != 0)
                PostMessageW(_hwnd, WmNull, nint.Zero, nint.Zero);
        };

        if (_hwnd == 0) return;

        var dpi = VisualTreeHelper.GetDpi(hostWindow);
        var trayPx = Math.Clamp((int)Math.Round(16 * dpi.DpiScaleX), 16, 64);
        var trayBitmap = RenderMusicNoteIcon(trayPx);
        _hIcon = CreateHIconFromBitmap(trayBitmap);
        if (hostWindow.Icon is null)
            hostWindow.Icon = RenderMusicNoteIcon(64);

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        _lastTooltip = TrayTooltipFormatter.Format(_vm.Player.CurrentTrack);
        AddOrUpdateTrayIcon(NimAdd, NifMessage | NifIcon | NifTip, _lastTooltip);
        _vm.Player.PropertyChanged += OnPlayerPropertyChanged;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed) return nint.Zero;

        if (msg == WmTrayCallback)
        {
            var mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WmLButtonUp)
            {
                handled = true;
                _restoreWindow();
            }
            else if (mouseMsg is WmRButtonUp or WmContextMenu)
            {
                handled = true;
                ShowContextMenu();
            }
        }
        else if (_wmTaskbarCreated != 0 && msg == (int)_wmTaskbarCreated)
        {
            AddOrUpdateTrayIcon(NimAdd, NifMessage | NifIcon | NifTip, _lastTooltip);
        }
        else if (_activateMessageId != 0 && msg == (int)_activateMessageId)
        {
            handled = true;
            _restoreWindow();
        }

        return nint.Zero;
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || e.PropertyName != nameof(PlayerViewModel.CurrentTrack)) return;

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(SyncTooltipIfChanged);
            return;
        }
        SyncTooltipIfChanged();
    }

    private void SyncTooltipIfChanged()
    {
        if (_disposed) return;

        var tooltip = TrayTooltipFormatter.Format(_vm.Player.CurrentTrack);
        if (string.Equals(tooltip, _lastTooltip, StringComparison.Ordinal)) return;

        _lastTooltip = tooltip;
        if (_iconAdded)
            AddOrUpdateTrayIcon(NimModify, NifTip, _lastTooltip);
    }

    private void ShowContextMenu()
    {
        if (_disposed) return;

        var hasModal = _hasOpenModalChild();
        _playPauseItem.Header = _vm.Player.PlayState == PlayState.Playing ? "暂停" : "播放";
        _playPauseItem.IsEnabled = !hasModal && _vm.CanPlayOrPause;
        _prevItem.IsEnabled = !hasModal && _vm.CanPreviousTrack;
        _nextItem.IsEnabled = !hasModal && _vm.CanNextTrack;
        _muteItem.IsChecked = _vm.Player.IsMuted;
        _muteItem.IsEnabled = !hasModal;
        _miniPlayerItem.IsChecked = _vm.IsMiniPlayerOpen;
        _miniPlayerItem.IsEnabled = !hasModal;
        _desktopLyricsItem.IsChecked = _vm.IsDesktopLyricsEnabled;
        _desktopLyricsItem.IsEnabled = !hasModal;
        _lockDesktopLyricsItem.IsChecked = _vm.IsDesktopLyricsLocked;
        _lockDesktopLyricsItem.IsEnabled = !hasModal && _vm.IsDesktopLyricsEnabled;
        _showItem.IsEnabled = true;
        _exitItem.IsEnabled = !hasModal;

        SetForegroundWindow(_hwnd);
        _menu.IsOpen = true;
    }

    private (ContextMenu Menu, MenuItem PlayPause, MenuItem Prev, MenuItem Next, MenuItem Mute, MenuItem MiniPlayer, MenuItem DesktopLyrics, MenuItem LockDesktopLyrics, MenuItem Show, MenuItem Exit) BuildDarkMenu()
    {
        const string xaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Style x:Key="TraySepStyle" TargetType="Separator">
                    <Setter Property="Height" Value="1"/>
                    <Setter Property="Margin" Value="6,4"/>
                    <Setter Property="Background" Value="{DynamicResource BorderSubtleBrush}"/>
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="Separator">
                                <Border Background="{TemplateBinding Background}" Height="{TemplateBinding Height}" SnapsToDevicePixels="True"/>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
                <Style x:Key="TrayItemStyle" TargetType="MenuItem">
                    <Setter Property="Foreground" Value="{DynamicResource ForegroundPrimary}"/>
                    <Setter Property="Background" Value="Transparent"/>
                    <Setter Property="Padding" Value="10,6"/>
                    <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="MenuItem">
                                <Border x:Name="bd" Background="{TemplateBinding Background}" CornerRadius="4" Padding="{TemplateBinding Padding}">
                                    <Grid>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width="20"/>
                                            <ColumnDefinition Width="*"/>
                                        </Grid.ColumnDefinitions>
                                        <Path x:Name="chk" Grid.Column="0" Data="M3,8 L6.5,11.5 L13,4.5"
                                              Stroke="{DynamicResource AccentPrimary}" StrokeThickness="2" Stretch="Uniform"
                                              Width="10" Height="10" HorizontalAlignment="Left" VerticalAlignment="Center" Visibility="Collapsed"/>
                                        <ContentPresenter Grid.Column="1" ContentSource="Header" VerticalAlignment="Center"/>
                                    </Grid>
                                </Border>
                                <ControlTemplate.Triggers>
                                    <Trigger Property="IsChecked" Value="True">
                                        <Setter TargetName="chk" Property="Visibility" Value="Visible"/>
                                    </Trigger>
                                    <MultiTrigger>
                                        <MultiTrigger.Conditions>
                                            <Condition Property="IsHighlighted" Value="True"/>
                                            <Condition Property="IsEnabled" Value="True"/>
                                        </MultiTrigger.Conditions>
                                        <Setter TargetName="bd" Property="Background" Value="{DynamicResource HoverFillBrush}"/>
                                    </MultiTrigger>
                                    <Trigger Property="IsEnabled" Value="False">
                                        <Setter Property="Foreground" Value="{DynamicResource ForegroundDisabled}"/>
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
                <Style x:Key="TrayMenuStyle" TargetType="ContextMenu">
                    <Setter Property="Background" Value="{DynamicResource SurfacePopupBackground}"/>
                    <Setter Property="Foreground" Value="{DynamicResource ForegroundPrimary}"/>
                    <Setter Property="BorderBrush" Value="{DynamicResource BorderElevationBrush}"/>
                    <Setter Property="BorderThickness" Value="1"/>
                    <Setter Property="Padding" Value="4"/>
                    <Setter Property="ItemContainerStyle" Value="{StaticResource TrayItemStyle}"/>
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="ContextMenu">
                                <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                                        BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                                    <ItemsPresenter/>
                                </Border>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
            </ResourceDictionary>
            """;

        var dict = (ResourceDictionary)XamlReader.Parse(xaml);
        var menu = new ContextMenu
        {
            Style = (Style)dict["TrayMenuStyle"],
            Placement = PlacementMode.MousePoint,
            MinWidth = 148,
        };

        var playPause = new MenuItem { Header = "播放" };
        playPause.Click += (_, _) => _vm.TogglePlayPause();
        var prev = new MenuItem { Header = "上一首" };
        prev.Click += (_, _) => _vm.PreviousTrack();
        var next = new MenuItem { Header = "下一首" };
        next.Click += (_, _) => _vm.NextTrack();
        var mute = new MenuItem { Header = "静音" };
        mute.Click += (_, _) => _vm.Player.ToggleMuteCommand.Execute(null);
        var miniPlayer = new MenuItem { Header = "迷你悬浮窗", IsCheckable = false };
        miniPlayer.Click += (_, _) => _vm.ToggleMiniPlayer();
        var desktopLyrics = new MenuItem { Header = "桌面歌词" };
        desktopLyrics.Click += (_, _) => _vm.ToggleDesktopLyrics();
        var lockDesktopLyrics = new MenuItem { Header = "锁定桌面歌词" };
        lockDesktopLyrics.Click += (_, _) => _vm.ToggleDesktopLyricsLock();
        var show = new MenuItem { Header = "显示主窗口" };
        show.Click += (_, _) => _restoreWindow();
        var exit = new MenuItem { Header = "退出" };
        exit.Click += (_, _) => _requestExit();

        menu.Items.Add(playPause);
        menu.Items.Add(prev);
        menu.Items.Add(next);
        menu.Items.Add(mute);
        menu.Items.Add(new Separator { Style = (Style)dict["TraySepStyle"] });
        menu.Items.Add(miniPlayer);
        menu.Items.Add(desktopLyrics);
        menu.Items.Add(lockDesktopLyrics);
        menu.Items.Add(new Separator { Style = (Style)dict["TraySepStyle"] });
        menu.Items.Add(show);
        menu.Items.Add(exit);
        return (menu, playPause, prev, next, mute, miniPlayer, desktopLyrics, lockDesktopLyrics, show, exit);
    }

    private void AddOrUpdateTrayIcon(uint message, uint flags, string tip)
    {
        if (_hwnd == 0) return;
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = flags,
            uCallbackMessage = WmTrayCallback,
            hIcon = _hIcon,
            szTip = tip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
        if (Shell_NotifyIconW(message, ref data))
        {
            if (message == NimAdd) _iconAdded = true;
        }
        else
        {
            Trace.TraceWarning($"[Tray] Shell_NotifyIconW(msg={message}, cbSize={data.cbSize}) failed (err={Marshal.GetLastWin32Error()}).");
        }
    }

    private static BitmapSource RenderMusicNoteIcon(int pixelSize)
    {
        var geometry = Application.Current?.TryFindResource("Icon.MusicNote") as Geometry
                       ?? Geometry.Parse(FallbackNoteGeometry);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(0x7C, 0x3A, 0xED));
            bg.Freeze();
            var radius = pixelSize * 0.22;
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, pixelSize, pixelSize), radius, radius);

            var scale = pixelSize * 0.64 / 24.0;
            var offset = pixelSize * 0.18;
            var transform = new TransformGroup();
            transform.Children.Add(new ScaleTransform(scale, scale));
            transform.Children.Add(new TranslateTransform(offset, offset));
            dc.PushTransform(transform);

            var pen = new Pen(Brushes.White, 2.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(pixelSize, pixelSize, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private static nint CreateHIconFromBitmap(BitmapSource source)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);

        var bmi = new BitmapInfo
        {
            bmiHeader = new BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = width,
                biHeight = -height, // top-down BGRA
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            },
        };

        nint colorBmp = nint.Zero;
        nint maskBmp = nint.Zero;
        try
        {
            colorBmp = CreateDIBSection(nint.Zero, ref bmi, 0, out var bitsPtr, nint.Zero, 0);
            if (colorBmp == nint.Zero || bitsPtr == nint.Zero) return nint.Zero;
            Marshal.Copy(pixels, 0, bitsPtr, pixels.Length);

            var maskStride = ((width + 15) / 16) * 2;
            var maskBits = new byte[maskStride * height];
            maskBmp = CreateBitmap(width, height, 1, 1, maskBits);
            if (maskBmp == nint.Zero) return nint.Zero;

            var info = new IconInfo { fIcon = true, hbmMask = maskBmp, hbmColor = colorBmp };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            if (colorBmp != nint.Zero) DeleteObject(colorBmp);
            if (maskBmp != nint.Zero) DeleteObject(maskBmp);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _vm.Player.PropertyChanged -= OnPlayerPropertyChanged;
        _menu.IsOpen = false;
        _hwndSource?.RemoveHook(WndProc);

        if (_iconAdded && _hwnd != 0)
        {
            var data = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = TrayIconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty,
            };
            if (!Shell_NotifyIconW(NimDelete, ref data))
                Trace.TraceWarning($"[Tray] Shell_NotifyIconW(NIM_DELETE) failed (err={Marshal.GetLastWin32Error()}).");
            _iconAdded = false;
        }

        if (_hIcon != nint.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = nint.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(
        nint hdc, ref BitmapInfo pbmi, uint iUsage, out nint ppvBits, nint hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern nint CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, byte[] lpvBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);
}
