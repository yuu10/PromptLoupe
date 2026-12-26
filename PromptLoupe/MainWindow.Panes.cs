using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PromptLoupe;

// 左のパネル(フォルダツリー・一覧)と右のパネル(プロンプトなどのカード)のピン止めと自動格納。左右は別々に切り替える。
//
// ピン止め: これまでどおり、画像の横に並べて常に表示する。
// 自動格納: ふだんは隠し、端の細い帯(LeftEdge / RightEdge)にポインターを乗せると、画像の上に重ねて出す。離れると隠す。
//           重ねるだけなので、出し入れしても画像の大きさは変わらない。
public partial class MainWindow
{
    const double EdgeWidth = 14; // 自動格納のときに残す、端の帯の幅
    static readonly TimeSpan PaneOpenDelay = TimeSpan.FromMilliseconds(120);  // 通り過ぎただけでは出さない
    static readonly TimeSpan PaneCloseDelay = TimeSpan.FromMilliseconds(350); // 少し外れただけでは隠さない

    /// <summary>左右どちらかのパネルの状態。</summary>
    sealed class EdgePane
    {
        public required Border Pane;
        public required Border Edge;
        public required GridSplitter Splitter;
        public required ColumnDefinition Col, SplitCol;
        public required int Index; // BodyGrid での列の番号
        public required HorizontalAlignment Side;
        public required double MinWidth;
        public required double Width; // ピン止めのときの幅(自動格納で重ねるときも、この幅で出す)
        public required bool Pinned;
        public bool Open;             // 自動格納で、いま重ねて出している
        public bool Touched;          // タッチで開いた(指を離しても隠さず、外側に触れたら隠す)
        public DateTime? Since;       // 出す・隠すのを待ち始めた時刻
    }

    EdgePane leftPane = null!, rightPane = null!;
    IPointer? pressedPointer; // 最後に押したポインター(スクロールバーなどをつかんでいるかを見る)
    readonly DispatcherTimer paneTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    void SetupPanes()
    {
        var cols = BodyGrid.ColumnDefinitions; // 左パネル / 区切り / 画像 / 区切り / 右パネル
        leftPane = new EdgePane
        {
            Pane = LeftPane, Edge = LeftEdge, Splitter = Split1, Col = cols[0], SplitCol = cols[1], Index = 0,
            Side = HorizontalAlignment.Left, MinWidth = cols[0].MinWidth, Width = cols[0].Width.Value, Pinned = settings.PinLeftPanel,
        };
        rightPane = new EdgePane
        {
            Pane = RightPane, Edge = RightEdge, Splitter = Split2, Col = cols[4], SplitCol = cols[3], Index = 4,
            Side = HorizontalAlignment.Right, MinWidth = cols[4].MinWidth, Width = cols[4].Width.Value, Pinned = settings.ShowInfoPanel,
        };
        foreach (var p in new[] { leftPane, rightPane })
        {
            p.Edge.PointerEntered += (_, _) => paneTimer.Start();
            p.Edge.PointerPressed += (_, e) =>
            {
                p.Touched = e.Pointer.Type == PointerType.Touch;
                OpenPane(p);
                e.Handled = true;
            };
        }
        paneTimer.Tick += (_, _) => UpdatePanes();
        // 重ねて出しているパネルの外側を押したら、待たずに隠す
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            pressedPointer = e.Pointer;
            foreach (var p in new[] { leftPane, rightPane })
                if (p.Open && e.Source is Visual v && v != p.Pane && !p.Pane.IsVisualAncestorOf(v) && !HasOpenPopup(p)
                    && !(p == leftPane && (v == SortBar || SortBar.IsVisualAncestorOf(v))))
                    ClosePane(p);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        LeftPanelMenu.InputGesture = new KeyGesture(Key.B, CommandKey);
        InfoPanelMenu.InputGesture = new KeyGesture(Key.I, CommandKey);
        ApplyPanes();
    }

    // ───── ピン止めの切り替え(Ctrl+B / Ctrl+I・メニュー「表示」・ピン・画像の右下のボタン) ─────

    void LeftPanel_Click(object? sender, RoutedEventArgs e) => ToggleLeftPanel();
    void InfoPanel_Click(object? sender, RoutedEventArgs e) => ToggleInfoPanel();

    void ToggleLeftPanel()
    {
        settings.PinLeftPanel = !settings.PinLeftPanel;
        SetPinned(leftPane, settings.PinLeftPanel);
    }

    void ToggleInfoPanel()
    {
        settings.ShowInfoPanel = !settings.ShowInfoPanel;
        SetPinned(rightPane, settings.ShowInfoPanel);
    }

    void SetPinned(EdgePane p, bool pinned)
    {
        settings.Save();
        KeepPaneWidth(p);
        p.Pinned = pinned;
        // ポインターがパネルの上にあるとき(右のピンなど)に外したときは、ポインターが離れるまで出したままにする
        p.Open = !pinned && p.Pane.IsPointerOver;
        p.Touched = false;
        p.Since = null;
        ApplyPanes();
        if (p.Open) paneTimer.Start();
        else if (!pinned) LeavePaneFocus(p);
    }

    /// <summary>区切りのドラッグで変えた幅を覚えておく(全画面や自動格納から戻すときに使う)。</summary>
    void KeepPaneWidth(EdgePane p)
    {
        if (p.Pinned && !isFullscreen && p.Col.Width.Value > 0) p.Width = p.Col.Width.Value;
    }

    // ───── 画面に反映 ─────

    void ApplyPanes()
    {
        ApplyPane(leftPane);
        ApplyPane(rightPane);

        string cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        LeftPin.IsChecked = LeftPanelMenu.IsChecked = leftPane.Pinned;
        RightPin.IsChecked = InfoPanelMenu.IsChecked = rightPane.Pinned;
        ToolTip.SetTip(LeftPin, PinTip(leftPane.Pinned, cmd + "B"));
        ToolTip.SetTip(RightPin, PinTip(rightPane.Pinned, cmd + "I"));
        InfoPanelButton.Content = rightPane.Pinned ? "パネルを隠す" : "パネルを固定";
        ToolTip.SetTip(InfoPanelButton, (rightPane.Pinned
            ? "右のパネル(プロンプトなど)を隠す。右端にポインターを乗せると出ます"
            : "右のパネル(プロンプトなど)を常に表示") + $"({cmd}I)");

        Dispatcher.UIThread.Post(ApplyViewMode, DispatcherPriority.Loaded); // 画像の欄の広さが変わるので、表示し直す
    }

    static string PinTip(bool pinned, string key) => pinned
        ? $"ピン止めを外す(使わないときは隠す。{key})"
        : $"ピン止めする(常に表示する。{key})";

    void ApplyPane(EdgePane p)
    {
        bool docked = p.Pinned && !isFullscreen, auto = !p.Pinned && !isFullscreen;
        p.Col.MinWidth = docked ? p.MinWidth : 0;
        p.Col.Width = new GridLength(docked ? p.Width : 0);
        p.SplitCol.Width = new GridLength(docked ? 6 : auto ? EdgeWidth : 0);
        p.Splitter.IsVisible = docked;
        p.Edge.IsVisible = auto;

        // 自動格納のときは、画像の上に重ねる(列をまたがせて、端にそろえる)
        Grid.SetColumn(p.Pane, auto ? 0 : p.Index);
        Grid.SetColumnSpan(p.Pane, auto ? BodyGrid.ColumnDefinitions.Count : 1);
        p.Pane.HorizontalAlignment = auto ? p.Side : HorizontalAlignment.Stretch;
        p.Pane.Width = auto ? p.Width : double.NaN;
        p.Pane.Classes.Set("overlay", auto);
        p.Pane.IsVisible = !isFullscreen;
        ShowPane(p, docked || p.Open);
    }

    /// <summary>
    /// パネルを見せる / 隠す。隠すときも IsVisible は変えず、透明にして操作を受けないようにする
    /// (IsVisible を false にすると、左の一覧がフォーカスを失い、↑↓ などのキーと、選んだ項目までのスクロールが効かなくなるため)。
    /// </summary>
    static void ShowPane(EdgePane p, bool show)
    {
        p.Pane.Opacity = show ? 1 : 0;
        p.Pane.IsHitTestVisible = show;
        KeyboardNavigation.SetTabNavigation(p.Pane, show ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
    }

    // ───── 端に乗せたら出す、離れたら隠す ─────

    void UpdatePanes()
    {
        bool busy = false;
        foreach (var p in new[] { leftPane, rightPane })
        {
            if (p.Pinned || isFullscreen)
            {
                p.Since = null;
                continue;
            }
            // 出しているときは「離れている」時間、隠しているときは「端に乗っている」時間を数える
            bool waiting = p.Open ? !HoldsOpen(p) : p.Edge.IsPointerOver;
            if (!waiting) p.Since = null;
            else if (DateTime.UtcNow - (p.Since ??= DateTime.UtcNow) >= (p.Open ? PaneCloseDelay : PaneOpenDelay))
            {
                if (p.Open) ClosePane(p);
                else OpenPane(p);
            }
            busy |= p.Open || p.Since != null;
        }
        if (!busy) paneTimer.Stop();
    }

    bool HoldsOpen(EdgePane p) =>
        p.Touched || p.Pane.IsPointerOver || p.Edge.IsPointerOver || draggingOut || HasGrab(p) || HasOpenPopup(p)
        || p == leftPane && SortBar.IsPointerOver; // 上の「並び替え」を使うあいだは、並びが変わるのを見られるように一覧を残す

    /// <summary>
    /// パネルの中のもの(スクロールバー・ツリーと一覧の境目・文字の選択など)をつかんでドラッグしているか。
    /// ドラッグしたままパネルの外に出ると IsPointerOver は false になるので、これも見る。
    /// </summary>
    bool HasGrab(EdgePane p) =>
        pressedPointer?.Captured is Visual v && (v == p.Pane || p.Pane.IsVisualAncestorOf(v));

    /// <summary>パネルの中のドロップダウンや右クリックメニュー(左は、上の「並び替え」も)を開いているか(ポインターがパネルの外に出ても、隠さない)。</summary>
    bool HasOpenPopup(EdgePane p) => p == leftPane && SortBox.IsDropDownOpen || p.Pane.GetVisualDescendants().OfType<Control>().Any(c =>
        c is ComboBox { IsDropDownOpen: true } || c.ContextMenu is { IsOpen: true } || c.ContextFlyout is { IsOpen: true });

    void OpenPane(EdgePane p)
    {
        if (p.Pinned || p.Open || isFullscreen) return;
        p.Open = true;
        p.Since = null;
        ShowPane(p, true);
        paneTimer.Start();
    }

    void ClosePane(EdgePane p)
    {
        p.Open = p.Touched = false;
        p.Since = null;
        ShowPane(p, false);
        LeavePaneFocus(p);
    }

    /// <summary>隠したパネルの中(フォルダツリーなど)にフォーカスが残っていたら、一覧に移す。見えない欄をキーで動かさないため。</summary>
    void LeavePaneFocus(EdgePane p)
    {
        if (p.Pane.IsKeyboardFocusWithin && !FileList.IsKeyboardFocusWithin) FocusSelectedListItem();
    }
}
