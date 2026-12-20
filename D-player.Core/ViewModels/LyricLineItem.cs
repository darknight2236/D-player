using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DPlayer.ViewModels;

/// <summary>歌词单行可观察项：除 <see cref="IsActive"/> 外全部只读，避免高频刷新多余通知。</summary>
public sealed partial class LyricLineItem : ObservableObject
{
    public int Index { get; }
    public TimeSpan? Timestamp { get; }
    public string PrimaryText { get; }
    public string? SecondaryText { get; }
    public bool HasSecondaryText => !string.IsNullOrEmpty(SecondaryText);
    public bool IsSynced => Timestamp.HasValue;

    [ObservableProperty]
    private bool _isActive;

    public LyricLineItem(int index, TimeSpan? timestamp, string primaryText, string? secondaryText)
    {
        Index = index;
        Timestamp = timestamp;
        PrimaryText = primaryText;
        SecondaryText = secondaryText;
    }
}
