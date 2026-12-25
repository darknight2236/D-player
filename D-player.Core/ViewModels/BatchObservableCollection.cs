using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DPlayer.ViewModels;

/// <summary>
/// 支持批量替换与批量追加的 ObservableCollection：
/// 通过单次 Reset + Count/Item[] 通知取代逐项 Clear+Add 引发的 O(N²) 布局风暴。
/// </summary>
public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public BatchObservableCollection()
    {
    }

    public BatchObservableCollection(IEnumerable<T> collection) : base(collection)
    {
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();

        var snapshot = ReferenceEquals(items, this)
            ? items.ToList()
            : items as IList<T> ?? items.ToList();

        if (Items.Count == 0 && snapshot.Count == 0)
            return;

        Items.Clear();
        if (Items is List<T> backing)
            backing.EnsureCapacity(snapshot.Count);

        for (int i = 0; i < snapshot.Count; i++)
            Items.Add(snapshot[i]);

        RaiseReset();
    }

    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();

        var snapshot = ReferenceEquals(items, this)
            ? items.ToList()
            : items as IList<T> ?? items.ToList();

        if (snapshot.Count == 0)
            return;

        if (Items is List<T> backing)
            backing.EnsureCapacity(Items.Count + snapshot.Count);

        for (int i = 0; i < snapshot.Count; i++)
            Items.Add(snapshot[i]);

        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
