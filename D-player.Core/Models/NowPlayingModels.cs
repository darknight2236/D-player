namespace DPlayer.Models;

/// <summary>沉浸播放页（Now Playing）的当前展开模式。</summary>
public enum NowPlayingOpenMode
{
    Closed,
    Manual,
    AutoIdle,
}

/// <summary>前台播放闲置自动进入沉浸播放页的可选时长挡位。</summary>
public sealed record NowPlayingIdleOption(int Seconds, string DisplayText);

/// <summary>沉浸播放页闲置时长挡位与指针阈值常量目录（零 UI 依赖）。</summary>
public static class NowPlayingIdleCatalog
{
    public const int DefaultIdleSeconds = 180;
    public const double ActivityJitterThresholdDip = 2.0;
    public const double AutoIdleWakeMoveThresholdDip = 12.0;

    public static IReadOnlyList<NowPlayingIdleOption> All { get; } =
    [
        new(30, "30 秒"),
        new(60, "1 分钟"),
        new(180, "3 分钟"),
        new(300, "5 分钟"),
        new(600, "10 分钟"),
    ];

    public static int NormalizeSeconds(int seconds) => seconds switch
    {
        30 or 60 or 180 or 300 or 600 => seconds,
        _ => DefaultIdleSeconds,
    };
}
