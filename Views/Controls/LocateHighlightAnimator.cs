using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DPlayer.Views.Controls;

/// <summary>
/// 轻量定位脉冲高亮器：仅使用纯 WPF ColorAnimation 驱动克隆边框画刷（零位图 Effect），
/// 结束后清理临时动画与本地画刷，完整归还 DynamicResource 与模板触发器控制权。
/// </summary>
internal static class LocateHighlightAnimator
{
    private static readonly Color FallbackAccentColor = Color.FromRgb(0xA9, 0x8C, 0xFF);
    private static readonly ConditionalWeakTable<Border, PulseState> ActivePulses = new();

    private sealed class PulseState(
        bool hadOriginalLocalBrush,
        Brush? originalLocalBrush,
        SolidColorBrush pulseBrush)
    {
        public bool HadOriginalLocalBrush { get; } = hadOriginalLocalBrush;
        public Brush? OriginalLocalBrush { get; } = originalLocalBrush;
        public SolidColorBrush PulseBrush { get; } = pulseBrush;
        public bool Cancelled { get; set; }
    }

    public static void PulseBorder(Border? targetBorder)
    {
        if (targetBorder is null)
            return;

        bool hadOriginalLocalBrush;
        Brush? originalLocalBrush;

        if (ActivePulses.TryGetValue(targetBorder, out var existing))
        {
            hadOriginalLocalBrush = existing.HadOriginalLocalBrush;
            originalLocalBrush = existing.OriginalLocalBrush;
            existing.Cancelled = true;
            existing.PulseBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            ActivePulses.Remove(targetBorder);
            RestoreBorderBrush(targetBorder, hadOriginalLocalBrush, originalLocalBrush);
        }
        else
        {
            var localValue = targetBorder.ReadLocalValue(Border.BorderBrushProperty);
            hadOriginalLocalBrush = localValue is Brush;
            originalLocalBrush = localValue as Brush;
        }

        var accentColor = ResolveAccentColor(targetBorder);
        var baseColor = targetBorder.BorderBrush is SolidColorBrush currentSolid
            ? currentSolid.Color
            : Color.FromArgb(0, accentColor.R, accentColor.G, accentColor.B);
        var dimColor = BlendColor(baseColor, accentColor, 0.30);

        var pulseBrush = new SolidColorBrush(baseColor);
        var animation = new ColorAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(1100),
            FillBehavior = FillBehavior.Stop,
        };
        animation.KeyFrames.Add(new LinearColorKeyFrame(baseColor, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new EasingColorKeyFrame(
            accentColor,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingColorKeyFrame(
            dimColor,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460)),
            new CubicEase { EasingMode = EasingMode.EaseInOut }));
        animation.KeyFrames.Add(new EasingColorKeyFrame(
            accentColor,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(720)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingColorKeyFrame(
            baseColor,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100)),
            new CubicEase { EasingMode = EasingMode.EaseIn }));

        var state = new PulseState(hadOriginalLocalBrush, originalLocalBrush, pulseBrush);
        ActivePulses.Add(targetBorder, state);
        targetBorder.BorderBrush = pulseBrush;

        animation.Completed += (_, _) =>
        {
            if (state.Cancelled)
                return;

            pulseBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            if (ActivePulses.TryGetValue(targetBorder, out var active) && ReferenceEquals(active, state))
            {
                ActivePulses.Remove(targetBorder);
                RestoreBorderBrush(targetBorder, state.HadOriginalLocalBrush, state.OriginalLocalBrush);
            }
        };

        pulseBrush.BeginAnimation(SolidColorBrush.ColorProperty, animation);
    }

    public static void ScrollAndPulseListBoxItem(ListBox listBox, object targetItem)
    {
        ArgumentNullException.ThrowIfNull(listBox);
        ArgumentNullException.ThrowIfNull(targetItem);

        if (listBox.SelectionMode != SelectionMode.Single)
            listBox.UnselectAll();

        listBox.SelectedItem = targetItem;
        listBox.ScrollIntoView(targetItem);

        listBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var container = listBox.ItemContainerGenerator.ContainerFromItem(targetItem) as ListBoxItem;
            if (container is null)
            {
                listBox.UpdateLayout();
                container = listBox.ItemContainerGenerator.ContainerFromItem(targetItem) as ListBoxItem;
            }

            if (container is null)
                return;

            container.BringIntoView();
            var border = VisualTreeHelpers.FindChildByName<Border>(container, "bd")
                ?? VisualTreeHelpers.FindChildByName<Border>(container, "row")
                ?? VisualTreeHelpers.FindVisualChild<Border>(container);
            PulseBorder(border);
        }));
    }

    public static void ScrollAndPulseListBoxIndex(ListBox listBox, int itemIndex)
    {
        ArgumentNullException.ThrowIfNull(listBox);
        if (itemIndex < 0 || itemIndex >= listBox.Items.Count)
            return;

        if (listBox.SelectionMode != SelectionMode.Single)
            listBox.UnselectAll();

        listBox.SelectedIndex = itemIndex;

        var virtualizingPanel = VisualTreeHelpers.FindVisualChild<VirtualizingStackPanel>(listBox);
        if (virtualizingPanel is null)
        {
            listBox.UpdateLayout();
            virtualizingPanel = VisualTreeHelpers.FindVisualChild<VirtualizingStackPanel>(listBox);
        }

        if (virtualizingPanel is not null)
            virtualizingPanel.BringIndexIntoViewPublic(itemIndex);
        else
            listBox.ScrollIntoView(listBox.Items[itemIndex]);

        listBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (itemIndex < 0 || itemIndex >= listBox.Items.Count)
                return;

            var container = listBox.ItemContainerGenerator.ContainerFromIndex(itemIndex) as ListBoxItem;
            if (container is null)
            {
                listBox.UpdateLayout();
                container = listBox.ItemContainerGenerator.ContainerFromIndex(itemIndex) as ListBoxItem;
            }

            if (container is null)
                return;

            if (listBox.SelectedIndex != itemIndex || !container.IsSelected)
            {
                if (listBox.SelectionMode != SelectionMode.Single)
                    listBox.UnselectAll();

                listBox.SelectedIndex = itemIndex;
                if (!container.IsSelected)
                    container.IsSelected = true;
            }

            container.BringIntoView();
            var border = VisualTreeHelpers.FindChildByName<Border>(container, "bd")
                ?? VisualTreeHelpers.FindChildByName<Border>(container, "row")
                ?? VisualTreeHelpers.FindVisualChild<Border>(container);
            PulseBorder(border);
        }));
    }

    private static void RestoreBorderBrush(
        Border targetBorder,
        bool hadOriginalLocalBrush,
        Brush? originalLocalBrush)
    {
        if (hadOriginalLocalBrush)
            targetBorder.BorderBrush = originalLocalBrush;
        else
            targetBorder.ClearValue(Border.BorderBrushProperty);
    }

    private static Color ResolveAccentColor(FrameworkElement element)
        => element.TryFindResource("AccentPrimary") switch
        {
            SolidColorBrush brush => brush.Color,
            Color color => color,
            _ => FallbackAccentColor,
        };

    private static Color BlendColor(Color from, Color to, double factor)
    {
        if (from.A == 0)
            return Color.FromArgb((byte)Math.Round(to.A * factor), to.R, to.G, to.B);

        var inverse = 1.0 - factor;
        return Color.FromArgb(
            (byte)Math.Round((from.A * inverse) + (to.A * factor)),
            (byte)Math.Round((from.R * inverse) + (to.R * factor)),
            (byte)Math.Round((from.G * inverse) + (to.G * factor)),
            (byte)Math.Round((from.B * inverse) + (to.B * factor)));
    }
}
