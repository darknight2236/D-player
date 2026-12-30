using System;
using System.ComponentModel;
using System.Windows;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Animation;

namespace DPlayer.Views.Controls;

/// <summary>
/// Phase 49 音乐库四级页面与搜索结果的方向性切页动效：
/// 同级切换（Artists ↔ Albums）纵向微浮现（155ms），向下钻取正向水平推入（+14px, 165ms），
/// 返回上级反向水平退回（-14px, 165ms）；进入搜索仅对结果容器触发，保持顶部搜索框绝对静止。
/// </summary>
public partial class LibraryView
{
    private static readonly Duration SiblingTransitionDuration = new(TimeSpan.FromMilliseconds(155));

    private LibraryViewModel? _motionVm;
    private LibraryPage? _lastAnimatedPage;

    private void InitializeMotion()
    {
        Loaded += OnMotionLoaded;
        Unloaded += OnMotionUnloaded;
    }

    private void OnMotionLoaded(object sender, RoutedEventArgs e)
    {
        AttachMotionViewModel(_vm);
        _lastAnimatedPage = _vm?.Page;
    }

    private void OnMotionUnloaded(object sender, RoutedEventArgs e)
    {
        DetachMotionViewModel();
        _lastAnimatedPage = null;
    }

    private void OnMotionDataContextChanged(LibraryViewModel? newVm)
    {
        if (IsLoaded)
        {
            AttachMotionViewModel(newVm);
            _lastAnimatedPage = newVm?.Page;
        }
        else
        {
            DetachMotionViewModel();
            _lastAnimatedPage = null;
        }
    }

    private void AttachMotionViewModel(LibraryViewModel? vm)
    {
        if (ReferenceEquals(_motionVm, vm))
            return;

        DetachMotionViewModel();
        _motionVm = vm;
        if (_motionVm is not null)
            _motionVm.PropertyChanged += OnLibraryViewModelPropertyChanged;
    }

    private void DetachMotionViewModel()
    {
        if (_motionVm is null)
            return;

        _motionVm.PropertyChanged -= OnLibraryViewModelPropertyChanged;
        _motionVm = null;
    }

    private void OnLibraryViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LibraryViewModel.Page) || _motionVm is null)
            return;

        var nextPage = _motionVm.Page;
        var previousPage = _lastAnimatedPage;
        _lastAnimatedPage = nextPage;

        if (!IsLoaded || !IsVisible || previousPage is null)
            return;

        var transition = MotionTransitionPlanner.ClassifyLibraryTransition(
            previousPage.Value.ToString(),
            nextPage.ToString());
        if (transition == LibraryTransitionKind.None)
            return;

        var offset = MotionTransitionPlanner.GetLibraryEntranceOffset(transition);
        var duration = transition == LibraryTransitionKind.Sibling
            ? SiblingTransitionDuration
            : FluentMotion.PageEntranceDuration;

        if (nextPage == LibraryPage.Search)
        {
            SearchView.PlayResultsEntrance(offset.OffsetX, offset.OffsetY, duration);
            return;
        }

        var target = ResolvePageVisualHost(nextPage);
        if (target is not null)
            FluentMotion.PlayEntrance(target, offset.OffsetX, offset.OffsetY, duration);
    }

    private FrameworkElement? ResolvePageVisualHost(LibraryPage page) => page switch
    {
        LibraryPage.Artists => ArtistsPageBorder,
        LibraryPage.Albums => AlbumsPageBorder,
        LibraryPage.ArtistDetail => ArtistDetailPageGrid,
        LibraryPage.AlbumDetail => AlbumDetailView,
        _ => null,
    };
}
