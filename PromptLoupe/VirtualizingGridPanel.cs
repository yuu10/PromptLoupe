using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PromptLoupe;

/// <summary>
/// 同じ大きさのマス目に項目を並べるパネル(グリッド表示用)。Avalonia には、折り返して並べる仮想化パネルがないので自前で持つ。
/// - 画面に見えている行と、その上下 1 行だけ、項目の部品(コンテナ)を作る。見えなくなった部品は使い回す
/// - マス目の大きさが決まっているので、項目の位置は番号から計算できる
/// - 列の数やマス目の大きさが変わったときは、見ていたところが動かないように、スクロールの位置を直す
/// </summary>
public sealed class VirtualizingGridPanel : VirtualizingPanel
{
    public static readonly StyledProperty<double> CellWidthProperty =
        AvaloniaProperty.Register<VirtualizingGridPanel, double>(nameof(CellWidth), 176);

    public static readonly StyledProperty<double> CellHeightProperty =
        AvaloniaProperty.Register<VirtualizingGridPanel, double>(nameof(CellHeight), 196);

    static readonly AttachedProperty<object?> RecycleKeyProperty =
        AvaloniaProperty.RegisterAttached<VirtualizingGridPanel, Control, object?>("RecycleKey");

    static readonly object ItemIsOwnContainer = new();

    static VirtualizingGridPanel() =>
        AffectsMeasure<VirtualizingGridPanel>(CellWidthProperty, CellHeightProperty);

    readonly Dictionary<int, Control> realized = new();         // 番号 → 使っている部品
    readonly Dictionary<object, Stack<Control>> pool = new();   // 使い回しを待つ部品
    Rect viewport;          // 見えている範囲(このパネルの座標)
    int columns = 1;
    double rowHeight;       // 前に並べたときのマス目の高さ(0 = まだ並べていない)

    public VirtualizingGridPanel() => EffectiveViewportChanged += OnEffectiveViewportChanged;

    /// <summary>マス目の最小の幅。余った幅は、すべての列に均等に配る。</summary>
    public double CellWidth
    {
        get => GetValue(CellWidthProperty);
        set => SetValue(CellWidthProperty, value);
    }

    public double CellHeight
    {
        get => GetValue(CellHeightProperty);
        set => SetValue(CellHeightProperty, value);
    }

    /// <summary>いまの列の数。</summary>
    public int Columns => columns;

    /// <summary>1 画面に収まる行の数(PageUp / PageDown 用)。</summary>
    public int VisibleRows => Math.Max(1, (int)(viewport.Height / CellHeight));

    // ───────── 並べる ─────────

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? CellWidth : availableSize.Width;
        int count = Items.Count;
        int newColumns = Math.Max(1, (int)(width / CellWidth));
        if (rowHeight > 0 && (newColumns != columns || CellHeight != rowHeight)) KeepPosition(newColumns);
        columns = newColumns;
        rowHeight = CellHeight;

        var (first, last) = VisibleRange(count);
        foreach (int i in realized.Keys.Where(i => i < first || i > last).ToList())
            if (!realized[i].IsKeyboardFocusWithin) Recycle(i); // フォーカスのある項目は、見えなくなっても残す(キー操作が続けられるように)

        // サムネイルは最後に頼んだものから作られるので、上の行から先に出るように、下から用意する
        var cell = new Size(width / columns, rowHeight);
        for (int i = last; i >= first; i--) Realize(i);
        foreach (var c in realized.Values) c.Measure(cell);

        int rows = (count + columns - 1) / columns;
        return new Size(width, rows * rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (i, c) in realized) c.Arrange(CellRect(i, finalSize.Width));
        return finalSize;
    }

    Rect CellRect(int index, double width)
    {
        double w = width / columns;
        return new Rect(index % columns * w, index / columns * rowHeight, w, rowHeight);
    }

    /// <summary>部品を作る範囲(見えている行と、上下 1 行)。</summary>
    (int First, int Last) VisibleRange(int count)
    {
        if (count == 0 || viewport.Height <= 0) return (0, -1);
        int top = Math.Max(0, (int)(viewport.Top / rowHeight) - 1);
        int bottom = (int)(viewport.Bottom / rowHeight) + 1;
        return (Math.Min(top * columns, count), (int)Math.Min(((long)bottom + 1) * columns - 1, count - 1));
    }

    void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var v = e.EffectiveViewport.Intersect(new Rect(0, 0, double.PositiveInfinity, double.PositiveInfinity));
        if (v == viewport) return;
        viewport = v;
        InvalidateMeasure();
    }

    /// <summary>
    /// 列の数やマス目の大きさが変わるとき、選んでいる項目(見えていなければ、先頭の見えている項目)が、
    /// 画面の同じ高さに残るようにスクロールする。
    /// </summary>
    void KeepPosition(int newColumns)
    {
        if (viewport.Height <= 0 || Items.Count == 0) return;
        double offset = viewport.Top;
        int anchor = (int)(offset / rowHeight) * columns;
        if (ItemsControl is SelectingItemsControl { SelectedIndex: >= 0 and var selected })
        {
            double top = selected / columns * rowHeight;
            if (top + rowHeight > viewport.Top && top < viewport.Bottom) anchor = selected;
        }
        double delta = anchor / columns * rowHeight - offset;
        delta = Math.Min(delta, Math.Max(0, viewport.Height - CellHeight)); // 大きくしたとき、下が切れないように
        double target = anchor / newColumns * CellHeight - delta;
        if (this.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
        // 大きさが決まってからでないと、スクロールできる範囲が古い
        Dispatcher.UIThread.Post(() => scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, target)), DispatcherPriority.Loaded);
    }

    // ───────── 部品を作る・使い回す ─────────

    Control Realize(int index)
    {
        if (realized.TryGetValue(index, out var existing)) return existing;

        var generator = ItemContainerGenerator!;
        object? item = Items[index];
        Control container;
        if (!generator.NeedsContainer(item, index, out object? key))
        {
            container = (Control)item!;
            key = ItemIsOwnContainer;
        }
        else if (key != null && pool.TryGetValue(key, out var stack) && stack.Count > 0)
        {
            container = stack.Pop();
            container.SetCurrentValue(IsVisibleProperty, true);
        }
        else
        {
            container = generator.CreateContainer(item, index, key);
        }

        container.SetValue(RecycleKeyProperty, key);
        realized[index] = container;
        generator.PrepareItemContainer(container, item, index);
        if (container.GetVisualParent() == null) AddInternalChild(container);
        generator.ItemContainerPrepared(container, item, index);
        return container;
    }

    void Recycle(int index)
    {
        if (!realized.Remove(index, out var container)) return;
        object? key = container.GetValue(RecycleKeyProperty);
        if (key == null || key == ItemIsOwnContainer)
        {
            RemoveInternalChild(container);
            return;
        }
        ItemContainerGenerator!.ClearItemContainer(container);
        container.SetCurrentValue(IsVisibleProperty, false);
        if (!pool.TryGetValue(key, out var stack)) pool[key] = stack = new Stack<Control>();
        stack.Push(container);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        InvalidateMeasure();
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                Shift(e.NewStartingIndex, e.NewItems!.Count);
                break;
            case NotifyCollectionChangedAction.Remove:
                for (int i = 0; i < e.OldItems!.Count; i++) Recycle(e.OldStartingIndex + i);
                Shift(e.OldStartingIndex + e.OldItems.Count, -e.OldItems.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                for (int i = 0; i < e.OldItems!.Count; i++) Recycle(e.OldStartingIndex + i);
                break;
            default:
                foreach (int i in realized.Keys.ToList()) Recycle(i);
                break;
        }
    }

    /// <summary>from 番目以降の部品の番号を、delta だけずらす(途中に項目が入った・なくなったとき)。</summary>
    void Shift(int from, int delta)
    {
        var moved = realized.Where(p => p.Key >= from).ToList();
        foreach (var (i, _) in moved) realized.Remove(i);
        foreach (var (i, c) in moved)
        {
            realized[i + delta] = c;
            ItemContainerGenerator!.ItemContainerIndexChanged(c, i, i + delta);
        }
    }

    // ───────── ItemsControl から呼ばれるもの ─────────

    protected override Control? ContainerFromIndex(int index) => realized.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (i, c) in realized)
            if (c == container) return i;
        return -1;
    }

    protected override IEnumerable<Control>? GetRealizedContainers() => realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        UpdateLayout(); // 項目が増えた直後などは、スクロールできる範囲がまだ古い
        if (rowHeight <= 0) return null;
        this.BringIntoView(CellRect(index, Bounds.Width));
        UpdateLayout(); // スクロールした先の部品を作る
        return ContainerFromIndex(index);
    }

    /// <summary>方向キー(Shift を押しながらの範囲選択など)で移る先の項目。</summary>
    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int count = Items.Count;
        if (count == 0) return null;
        int index = from is Control c ? IndexFromContainer(c) : -1;
        int page = VisibleRows * columns;
        int target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            _ when index < 0 => 0,
            NavigationDirection.Left or NavigationDirection.Previous => index - 1,
            NavigationDirection.Right or NavigationDirection.Next => index + 1,
            NavigationDirection.Up => index - columns,
            NavigationDirection.Down => index + columns,
            NavigationDirection.PageUp => index - page,
            NavigationDirection.PageDown => index + page,
            _ => index,
        };
        target = MoveTarget(index, target, columns, count);
        return target == index ? from : ScrollIntoView(target);
    }

    /// <summary>
    /// 移る先の番号を、範囲に収める。先頭の行から上へは動かず、最後の行へ下りるときに真下がなければ最後の項目にする。
    /// </summary>
    public static int MoveTarget(int index, int target, int columns, int count)
    {
        if (target >= 0 && target < count) return target;
        int step = target - index;
        if (Math.Abs(step) < columns || columns == 1) return Math.Clamp(target, 0, count - 1);
        if (target < 0) return Math.Max(index, 0) % columns;
        return index / columns == (count - 1) / columns ? index : count - 1;
    }
}
