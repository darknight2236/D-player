using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Models;

public sealed class WindowShortcutCatalogTests
{
    [Fact]
    public void Groups_ContainsExpectedGroupsAndNonEmptyEntries()
    {
        Assert.Equal(2, WindowShortcutCatalog.Groups.Count);
        Assert.Equal(["播放控制", "导航与列表"], WindowShortcutCatalog.Groups.Select(g => g.Title).ToArray());

        foreach (var group in WindowShortcutCatalog.Groups)
        {
            Assert.False(string.IsNullOrWhiteSpace(group.Title));
            Assert.NotEmpty(group.Items);

            foreach (var item in group.Items)
            {
                Assert.False(string.IsNullOrWhiteSpace(item.KeyGesture));
                Assert.False(string.IsNullOrWhiteSpace(item.Description));
                Assert.DoesNotContain(WindowShortcutAction.None, item.Actions);
            }
        }
    }

    [Fact]
    public void Groups_CoversEveryMainWindowShortcutActionExactlyOnce()
    {
        var expected = Enum.GetValues<WindowShortcutAction>()
            .Where(a => a != WindowShortcutAction.None)
            .OrderBy(a => a)
            .ToArray();

        var actual = WindowShortcutCatalog.Groups
            .SelectMany(g => g.Items)
            .SelectMany(i => i.Actions)
            .ToArray();

        Assert.Equal(expected.Length, actual.Distinct().Count());
        Assert.Equal(expected, actual.OrderBy(a => a).ToArray());
    }

    [Fact]
    public void Groups_IncludesContextualAndMediaKeyEntries()
    {
        var gestures = WindowShortcutCatalog.Groups
            .SelectMany(g => g.Items)
            .Select(i => i.KeyGesture)
            .ToArray();

        string[] required =
        [
            "Space",
            "← / →",
            "Ctrl + ← / →",
            "Ctrl + ↑ / ↓",
            "Ctrl + M",
            "多媒体键",
            "Ctrl + F",
            "Ctrl + J",
            "Ctrl + D",
            "Ctrl + Shift + M",
            "Ctrl + L",
            "Ctrl + I",
            "F11",
            "Ctrl + ,",
            "Esc",
            "Alt + Enter",
            "Enter",
            "Delete",
        ];

        foreach (var gesture in required)
            Assert.Contains(gesture, gestures);

        var navItems = WindowShortcutCatalog.Groups.Single(g => g.Title == "导航与列表").Items;
        Assert.Equal("聚焦音乐库搜索框 / 歌单过滤框", navItems.Single(i => i.KeyGesture == "Ctrl + F").Description);
        Assert.Equal("定位当前播放曲目", navItems.Single(i => i.KeyGesture == "Ctrl + J").Description);
        Assert.Equal("关闭队列抽屉 / 退出沉浸播放页 / 清空搜索或过滤", navItems.Single(i => i.KeyGesture == "Esc").Description);
    }
}
