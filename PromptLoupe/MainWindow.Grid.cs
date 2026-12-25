using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PromptLoupe;

// 中央の、サムネイルのグリッド表示(G・絞り込み欄の右のボタン・メニュー「表示」で切り替え)。
//
// 選択のおおもとは、これまでどおり左の一覧(FileList)。グリッド(GridList)は同じ項目(shown)を出し、選択を互いに写す。
// グリッドを出していないあいだは GridList に項目を渡さないので、1枚表示の動きには影響しない。
// 大きい画像はグリッド表示のあいだは読まず、1枚表示に戻るときに読む。
public partial class MainWindow
{
    const int GridMinSize = 100, GridMaxSize = 320, GridSizeStep = 20;

    bool gridMode;
    bool openedFromGrid;  // グリッドから1枚表示にした(Esc でグリッドに戻れる)
    bool syncingGrid;     // 一覧とグリッドの選択を写しているあいだ
    double gridOffset;    // 1枚表示にする前の、グリッドのスクロール位置
    object? gridOffsetOf; // そのときの一覧(shown)。作り直されていたら、位置は使わない

    void SetupGrid()
    {
        GridList.ContextMenu = FileList.ContextMenu;
        GridList.ContainerPrepared += (_, e) => SetInGridView(e.Container, true);
        GridList.ContainerClearing += (_, e) => SetInGridView(e.Container, false);
        GridList.AddHandler(PointerWheelChangedEvent, GridList_PointerWheelChanged, RoutingStrategies.Tunnel);
        GridList.DoubleTapped += List_DoubleTapped;
        FileList.DoubleTapped += List_DoubleTapped;
        ScalingChanged += (_, _) => ApplyGridSize();

        settings.GridThumbnailSize = Math.Clamp(settings.GridThumbnailSize, GridMinSize, GridMaxSize);
        GridSizeSlider.Value = settings.GridThumbnailSize;
        ApplyGridSize();
        gridMode = settings.GridMode;
        ApplyGridMode();
    }

    VirtualizingGridPanel? GridPanel => GridList.ItemsPanelRoot as VirtualizingGridPanel;

    // ───── 切り替え ─────

    void Grid_Click(object? sender, RoutedEventArgs e) => SetGridMode(!gridMode);

    void SetGridMode(bool on, bool save = true)
    {
        if (gridMode != on)
        {
            if (!on && GridList.Scroll is { } scroll)
            {
                gridOffset = scroll.Offset.Y;
                gridOffsetOf = shown;
            }
            gridMode = on;
            openedFromGrid = !on;
            if (save)
            {
                settings.GridMode = on;
                settings.Save();
            }
        }
        ApplyGridMode();
        if (on) Dispatcher.UIThread.Post(RestoreGridPosition, DispatcherPriority.Loaded);
        else ShowPendingImage();
        FocusSelectedListItem();
    }

    /// <summary>画像を指定して開くときは、その画像を見たいので、1枚表示にする(次に起動したときの表示は変えない)。</summary>
    void LeaveGridForImage()
    {
        if (gridMode) SetGridMode(false, save: false);
    }

    void ApplyGridMode()
    {
        GridMenu.IsChecked = gridMode;
        GridButton.IsChecked = gridMode;
        GridSizeSlider.IsVisible = gridMode;
        UpdateGridVisibility();
        SyncGridItems();
    }

    /// <summary>グリッドを出すかどうか。画像が1枚もないときは、1枚表示と同じ案内(フォルダを開くボタン)を見せる。</summary>
    void UpdateGridVisibility()
    {
        GridView.IsVisible = gridMode && items.Count > 0;
        GridEmptyText.IsVisible = shown.Count == 0;
        ViewControlsScope.IsVisible = !gridMode;
    }

    /// <summary>グリッドに戻ったとき、前のスクロール位置に戻す。表示中の画像がその範囲になければ、見えるところまで動かす。</summary>
    void RestoreGridPosition()
    {
        if (!gridMode) return;
        if (ReferenceEquals(gridOffsetOf, shown) && GridList.Scroll is { } scroll) scroll.Offset = new Vector(0, gridOffset);
        gridOffsetOf = null;
        if (currentItem != null) GridList.ScrollIntoView(currentItem);
    }

    /// <summary>グリッド表示のあいだに選んだ画像を、1枚表示にしたときに読み込む。</summary>
    async void ShowPendingImage()
    {
        if (currentItem is not { } item) return;
        if (imageItem == item) ApplyViewMode();
        else if (item.Meta != null) await ShowImage(item, ++loadSeq);
        // メタデータを読んでいる途中なら、読み終わったときに FileList_SelectionChanged が表示する
    }

    /// <summary>中央の画像を外して、先読みした分も含めてメモリから手放す。</summary>
    void ReleaseImage()
    {
        SetImage(null);
        preloader.Clear();
    }

    /// <summary>左の一覧かグリッドの項目をダブルクリックしたら、その画像を1枚表示にする。</summary>
    void List_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!gridMode || e.KeyModifiers != KeyModifiers.None) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) == null) return;
        SetGridMode(false);
        e.Handled = true;
    }

    // ───── 項目と選択を、左の一覧とそろえる ─────

    /// <summary>グリッドの項目を、左の一覧と同じものにする(グリッドを出していないときは空にする)。</summary>
    void SyncGridItems()
    {
        var source = gridMode ? shown : null;
        bool focused = GridList.IsKeyboardFocusWithin; // 差し替えると、フォーカスのあった項目が消える
        if (!ReferenceEquals(GridList.ItemsSource, source))
        {
            syncingGrid = true;
            try
            {
                GridList.ItemsSource = source;
                GridList.Selection.Clear(); // 一覧を差し替えても、前の選択が残ることがある
            }
            finally
            {
                syncingGrid = false;
            }
        }
        if (!gridMode) return;
        SyncGridSelection();
        if (currentItem == null || !shown.Contains(currentItem)) return;
        GridList.ScrollIntoView(currentItem);
        if (!focused || GridList.IsKeyboardFocusWithin) return;
        if (GridList.ContainerFromItem(currentItem) is { } container) container.Focus();
        else GridList.Focus();
    }

    /// <summary>左の一覧の選択を、グリッドに写す。</summary>
    void SyncGridSelection()
    {
        if (!gridMode || syncingGrid || !ReferenceEquals(GridList.ItemsSource, shown)) return;
        bool focused = GridList.IsKeyboardFocusWithin;
        syncingGrid = true;
        try
        {
            if (!CopySelection(FileList, GridList)) return;
        }
        finally
        {
            syncingGrid = false;
        }
        if (FileList.SelectedItems?.Count != 1 || FileList.SelectedItem is not { } item) return;
        GridList.ScrollIntoView(item);
        // Shift+方向キーの範囲選択はフォーカスのある項目から始まるので、フォーカスも移す
        if (focused) GridList.ContainerFromItem(item)?.Focus();
    }

    /// <summary>グリッドで選んだものを、左の一覧に写す(画像の情報の表示は FileList_SelectionChanged が行う)。</summary>
    void GridList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (syncingGrid || suppressSelection || !gridMode) return;
        syncingGrid = true;
        try { CopySelection(GridList, FileList); }
        finally { syncingGrid = false; }
    }

    /// <summary>選択を from から to に写す(両方の項目は同じ)。変わったところだけを直す。もう同じなら false。</summary>
    static bool CopySelection(ListBox from, ListBox to)
    {
        var want = from.Selection.SelectedIndexes.ToHashSet();
        var have = to.Selection.SelectedIndexes.ToHashSet();
        if (want.SetEquals(have)) return false;
        if (want.Count == 1)
        {
            to.SelectedIndex = want.First(); // Shift での範囲選択の起点も、ここになる
            return true;
        }
        using (to.Selection.BatchUpdate())
        {
            foreach (var (start, end) in Ranges(have.Except(want))) to.Selection.DeselectRange(start, end);
            foreach (var (start, end) in Ranges(want.Except(have))) to.Selection.SelectRange(start, end);
        }
        return true;
    }

    /// <summary>番号の集まりを、続いている範囲にまとめる。</summary>
    static IEnumerable<(int Start, int End)> Ranges(IEnumerable<int> indexes)
    {
        int start = -1, end = -1;
        foreach (int i in indexes.Order())
        {
            if (start >= 0 && i == end + 1)
            {
                end = i;
                continue;
            }
            if (start >= 0) yield return (start, end);
            start = end = i;
        }
        if (start >= 0) yield return (start, end);
    }

    /// <summary>一覧の項目を差し替える(名前が変わったとき)。2つの一覧の番号がそろうまで、選択の変化を伝えない。</summary>
    void ReplaceShown(int index, FileItem item)
    {
        suppressSelection = true;
        try { shown[index] = item; }
        finally { suppressSelection = false; }
        SyncGridSelection();
    }

    // ───── キー操作 ─────

    /// <summary>グリッド表示のときの、↑↓・PageUp・PageDown での移動(行の単位)。動かすキーなら true。</summary>
    bool MoveInGrid(Key key)
    {
        if (!gridMode || GridPanel is not { } panel || shown.Count == 0) return false;
        int step = key switch
        {
            Key.Up => -panel.Columns,
            Key.Down => panel.Columns,
            Key.PageUp => -panel.Columns * panel.VisibleRows,
            Key.PageDown => panel.Columns * panel.VisibleRows,
            _ => 0,
        };
        if (step == 0) return false;
        int from = Math.Max(0, currentItem != null ? shown.IndexOf(currentItem) : FileList.SelectedIndex);
        FileList.SelectedIndex = VirtualizingGridPanel.MoveTarget(from, from + step, panel.Columns, shown.Count);
        return true;
    }

    // ───── 大きさ ─────

    void GridSize_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (initializing) return;
        int size = (int)Math.Round(e.NewValue);
        if (size == settings.GridThumbnailSize) return;
        settings.GridThumbnailSize = size;
        settings.Save();
        ApplyGridSize();
    }

    void ApplyGridSize()
    {
        double size = settings.GridThumbnailSize;
        Resources["GridThumbSize"] = size;
        Resources["GridCellWidth"] = size + 16;
        Resources["GridCellHeight"] = size + 36;

        int pixels = ThumbnailService.SizeFor(size * RenderScale);
        if (pixels == FileItem.GridThumbnailPixels) return;
        FileItem.GridThumbnailPixels = pixels;
        foreach (var c in GridList.GetRealizedContainers())
            (c.DataContext as FileItem)?.NotifyGridThumbnail();
    }

    static void SetInGridView(Control container, bool value)
    {
        if (container.DataContext is FileItem f) f.InGridView = value;
    }

    /// <summary>グリッドの上のホイール: Ctrl を押しながらなら大きさを変える。それ以外は、マス目の大きさに合わせた量だけスクロールする。</summary>
    void GridList_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers == CommandKey)
        {
            if (e.Delta.Y != 0) GridSizeSlider.Value += Math.Sign(e.Delta.Y) * GridSizeStep;
        }
        else if (e.KeyModifiers == KeyModifiers.None && GridList.Scroll is { } scroll)
        {
            // 標準の量(50)だと、大きいサムネイルでは少ししか進まない
            double max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            double step = Math.Max(50, (settings.GridThumbnailSize + 36) / 2.0);
            scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y - e.Delta.Y * step, 0, max));
        }
        else return;
        e.Handled = true;
    }
}
