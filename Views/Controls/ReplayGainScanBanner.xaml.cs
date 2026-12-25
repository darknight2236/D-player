using System.Windows.Controls;

namespace DPlayer.Views.Controls;

/// <summary>
/// ReplayGain 非阻塞后台扫描进度横幅（供 LibraryView 与 PlaylistView 共享；空闲时折叠为 0px）。
/// </summary>
public partial class ReplayGainScanBanner : UserControl
{
    public ReplayGainScanBanner()
    {
        InitializeComponent();
    }
}
