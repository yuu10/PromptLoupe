using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace PromptLoupe;

// 左パネルのフォルダツリー(パスの入力中に下に出すツリーも、項目の作り方と読み込みはここのものを使う)。よく使う場所(ピクチャ・デスクトップなど)とドライブを根にして、開いたときに中のフォルダを読む。
// フォルダを開くと、ツリーもそのフォルダまで開いて選んだ状態にする(SyncFolderTree)。ツリーで選ぶと、そのフォルダを開く。
// 隠しフォルダ・システムフォルダ(Mac・Linux は . で始まる名前)は出さない。画像の枚数は数えない(遅くなるため)。
public partial class MainWindow
{
    /// <summary>ツリーの項目に付ける情報。</summary>
    sealed class FolderNode
    {
        public required string Path { get; init; }
        public Task? Loading; // 中のフォルダの読み込み(済んだか、読み込み中なら null 以外)
    }

    static readonly Geometry FolderIcon =
        Geometry.Parse("M1,3 Q1,2 2,2 L6,2 L7.5,3.5 L14,3.5 Q15,3.5 15,4.5 L15,12 Q15,13 14,13 L2,13 Q1,13 1,12 Z");
    static readonly Geometry DriveIcon =
        Geometry.Parse("M1,6 L15,6 L15,12 Q15,13 14,13 L2,13 Q1,13 1,12 Z M2,4 L14,4 L15,6 L1,6 Z");
    // 書庫: 箱にジッパーの穴(F0 = 偶奇の塗りで、重なった四角を穴にする)
    static readonly Geometry ArchiveIcon =
        Geometry.Parse("F0 M2,1 H14 V15 H2 Z M7,2 H9 V3.5 H7 Z M7,5 H9 V6.5 H7 Z M7,8 H9 V9.5 H7 Z M6.5,10.5 H9.5 V13 H6.5 Z");
    static readonly IBrush ArchiveBrush = new SolidColorBrush(Color.Parse("#C9935E"));
    static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#E7B54A"));
    static readonly IBrush DriveBrush = new SolidColorBrush(Color.Parse("#9AA4B0"));

    /// <summary>ツリー1つ分の読み込みの状態(左パネルのツリーと、パスの入力中に出すツリー)。</summary>
    sealed class TreeState(TreeView view)
    {
        public TreeView View { get; } = view;
        public Task? Roots;  // 根の読み込み
        public int BuildSeq; // 根を作り直したら、前の BuildTreeRootsAsync をやめる
        public int SyncSeq;  // 新しいフォルダを開いたら、前の SyncFolderTree をやめる
    }

    TreeState mainTree = null!;
    bool syncingTree;  // コードでツリーの選択を変えているあいだは、フォルダを開かない
    bool suppressDepthChange = true;

    void SetupFolderTree()
    {
        FtReveal.Header = $"{PlatformShell.FileManagerName}で表示(_E)";
        FolderTree.AddHandler(PointerPressedEvent, FolderTree_PointerPressed, RoutingStrategies.Tunnel);
        ApplyFolderTreeLayout();
        SelectDepthBox();
        suppressDepthChange = false;
        mainTree = new TreeState(FolderTree);
        FolderTreeMenuItem.IsChecked = settings.ShowFolderTree;
        if (settings.ShowFolderTree) RebuildTree(mainTree);
    }

    // ───── 根(よく使う場所とドライブ) ─────

    /// <summary>ツリーを根から作り直す(終わりは tree.Roots で待つ)。</summary>
    void RebuildTree(TreeState tree)
    {
        tree.View.Items.Clear();
        tree.Roots = BuildTreeRootsAsync(tree);
    }

    async Task BuildTreeRootsAsync(TreeState tree)
    {
        int seq = ++tree.BuildSeq;
        var roots = await Task.Run(ListRoots);
        if (seq != tree.BuildSeq) return;
        foreach (var (name, path, drive) in roots)
            tree.View.Items.Add(CreateNode(name, path, drive, hasChildren: true));

        // Windows のドライブ名(ボリュームラベル)は、ネットワークドライブなどで時間がかかることがあるので、あとから付ける
        if (OperatingSystem.IsWindows())
        {
            foreach (var item in tree.View.Items.OfType<TreeViewItem>().Where(t => t.Classes.Contains("drive")).ToList())
            {
                var node = (FolderNode)item.Tag!;
                string? label = await Task.Run(() => DriveLabel(node.Path));
                if (label != null) SetNodeName(item, label);
            }
        }
    }

    /// <summary>ツリーの根にする場所(表示名, パス, ドライブか)。あるものだけ。</summary>
    static List<(string Name, string Path, bool Drive)> ListRoots()
    {
        var list = new List<(string, string, bool)>();
        void AddPlace(string name, string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (!Directory.Exists(path)) return;
                path = FolderPath.Normalize(path);
            }
            catch { return; }
            if (list.Any(r => string.Equals(r.Item2, path, FolderPath.Comparison))) return;
            list.Add((name, path, false));
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!OperatingSystem.IsWindows()) AddPlace("ホーム", home);
        AddPlace("ピクチャ", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddPlace("デスクトップ", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddPlace("ドキュメント", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddPlace("ダウンロード", System.IO.Path.Combine(home, "Downloads"));

        if (OperatingSystem.IsWindows())
        {
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                    list.Add((FolderPath.RootName(d.Name), d.Name, true));
            }
            catch { }
        }
        else
        {
            list.Add(("ルート (/)", "/", true));
            if (OperatingSystem.IsMacOS())
            {
                // 外付けのディスクなど(起動ディスクは / へのリンクなので外す)
                try
                {
                    foreach (var v in Directory.GetDirectories("/Volumes"))
                    {
                        if (new DirectoryInfo(v).LinkTarget != null) continue;
                        list.Add((System.IO.Path.GetFileName(v), v, true));
                    }
                }
                catch { }
            }
        }
        return list;
    }

    /// <summary>Windows のドライブの表示名(「ローカル ディスク (C:)」など)。分からなければ null。</summary>
    static string? DriveLabel(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            string letter = FolderPath.RootName(root);
            string kind = d.DriveType switch
            {
                DriveType.Fixed => "ローカル ディスク",
                DriveType.Removable => "リムーバブル ディスク",
                DriveType.Network => "ネットワーク ドライブ",
                DriveType.CDRom => "DVD ドライブ",
                _ => "ドライブ",
            };
            string label = d.IsReady && !string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.VolumeLabel : kind;
            return $"{label} ({letter})";
        }
        catch { return null; }
    }

    // ───── 項目 ─────

    TreeViewItem CreateNode(string name, string path, bool drive, bool hasChildren, bool? isArchive = null)
    {
        // ツリーに出すファイルは書庫だけ(拡張子が壊れた書庫もあるので、拡張子ではなくファイルかどうかで見る)
        bool archive = !drive && (isArchive ?? (ArchivePath.HasArchiveExtension(path) || File.Exists(path)));
        var icon = new ShapePath
        {
            Data = drive ? DriveIcon : archive ? ArchiveIcon : FolderIcon,
            Fill = drive ? DriveBrush : archive ? ArchiveBrush : FolderBrush,
            Width = 16, Height = 14, Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(icon);
        header.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });

        var item = new TreeViewItem { Header = header, Tag = new FolderNode { Path = path } };
        ToolTip.SetTip(item, path);
        if (drive) item.Classes.Add("drive");
        // 中にフォルダがあるときは、開く印(▸)を出すために仮の項目を入れておく。開いたときに読み込む(書庫は中を出さない)
        if (hasChildren && !archive) item.Items.Add(new TreeViewItem { Header = "読み込み中…", IsEnabled = false });
        item.PropertyChanged += (_, e) =>
        {
            if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded) _ = LoadChildrenAsync(item);
        };
        return item;
    }

    static void SetNodeName(TreeViewItem item, string name)
    {
        if (item.Header is StackPanel { Children: [_, TextBlock text] }) text.Text = name;
    }

    /// <summary>項目の中のフォルダを読み込む(一度だけ。読み込み中なら、その終わりを待つ)。</summary>
    Task LoadChildrenAsync(TreeViewItem item)
    {
        if (item.Tag is not FolderNode node) return Task.CompletedTask;
        return node.Loading ??= LoadChildrenCoreAsync(item, node);
    }

    async Task LoadChildrenCoreAsync(TreeViewItem item, FolderNode node)
    {
        var children = await Task.Run(() => ListSubfolders(node.Path, probe: true));
        item.Items.Clear();
        foreach (var (name, path, hasChildren) in children)
            item.Items.Add(CreateNode(name, path, drive: false, hasChildren));
    }

    /// <summary>
    /// フォルダの中の(隠しでない)フォルダと書庫を返す(フォルダが先、それぞれ自然順)。
    /// probe なら、それぞれのフォルダの中にフォルダか書庫があるかも調べる。
    /// </summary>
    static List<(string Name, string Path, bool HasChildren)> ListSubfolders(string dir, bool probe)
    {
        var opt = TreeEnumerationOptions;
        var folders = new List<(string, string, bool)>();
        var archives = new List<(string, string, bool)>();
        try
        {
            foreach (var d in Directory.EnumerateDirectories(dir, "*", opt))
            {
                string name = System.IO.Path.GetFileName(d);
                if (!OperatingSystem.IsWindows() && name.StartsWith('.')) continue;
                bool has = !probe || HasSubfolder(d);
                folders.Add((name, d, has));
            }
            foreach (var f in Directory.EnumerateFiles(dir, "*", opt))
            {
                string name = System.IO.Path.GetFileName(f);
                if (!OperatingSystem.IsWindows() && name.StartsWith('.')) continue;
                if (ArchivePath.IsArchiveFile(f)) archives.Add((name, f, false)); // 拡張子が壊れた書庫は中身で判断
            }
        }
        catch { }
        folders.Sort((a, b) => NaturalComparer.Instance.Compare(a.Item1, b.Item1));
        archives.Sort((a, b) => NaturalComparer.Instance.Compare(a.Item1, b.Item1));
        folders.AddRange(archives);
        return folders;
    }

    static readonly EnumerationOptions TreeEnumerationOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>中に(隠しでない)フォルダか書庫があるか。</summary>
    static bool HasSubfolder(string dir)
    {
        static bool Visible(string p) => OperatingSystem.IsWindows() || !System.IO.Path.GetFileName(p).StartsWith('.');
        try
        {
            return Directory.EnumerateDirectories(dir, "*", TreeEnumerationOptions).Any(Visible)
                || Directory.EnumerateFiles(dir, "*", TreeEnumerationOptions).Any(f => Visible(f) && ArchivePath.IsArchiveFile(f));
        }
        catch { return false; }
    }

    // ───── 開いているフォルダに合わせる ─────

    /// <summary>ツリーを、開いたフォルダまで開いて、そのフォルダを選んだ状態にする。</summary>
    async void SyncFolderTree(TreeState tree, string folder)
    {
        int seq = ++tree.SyncSeq;
        if (tree.Roots != null) await tree.Roots;
        if (seq != tree.SyncSeq) return;

        // そのフォルダを含む根のうち、いちばん近いもの(C: よりピクチャ)
        TreeViewItem? root = null;
        string[]? parts = null;
        foreach (var r in tree.View.Items.OfType<TreeViewItem>())
        {
            if (r.Tag is not FolderNode n) continue;
            var p = FolderPath.RelativeParts(n.Path, folder, FolderPath.Comparison);
            if (p != null && (parts == null || p.Length < parts.Length))
            {
                root = r;
                parts = p;
            }
        }
        if (root == null || parts == null)
        {
            // どの根にも入らない(Windows のネットワークの共有フォルダなど)。そのルートを根に足す
            string? rootPath = System.IO.Path.GetPathRoot(folder);
            if (string.IsNullOrEmpty(rootPath)) return;
            root = CreateNode(FolderPath.RootName(rootPath), rootPath, drive: true, hasChildren: true);
            tree.View.Items.Add(root);
            parts = FolderPath.RelativeParts(rootPath, folder, FolderPath.Comparison) ?? Array.Empty<string>();
        }

        var node = root;
        foreach (var part in parts)
        {
            await LoadChildrenAsync(node);
            if (seq != tree.SyncSeq) return;
            var child = FindChild(node, part);
            if (child == null)
            {
                // あとから作られたフォルダや、隠しフォルダ。読み直して、それでもなければ足す
                await ReloadChildrenAsync(node);
                if (seq != tree.SyncSeq) return;
                child = FindChild(node, part);
                if (child == null)
                {
                    string path = System.IO.Path.Combine(((FolderNode)node.Tag!).Path, part);
                    child = CreateNode(part, path, drive: false, hasChildren: true);
                    node.Items.Add(child);
                }
            }
            node.IsExpanded = true;
            node = child;
        }
        node.IsExpanded = true; // 開いたフォルダの中のフォルダも見えるようにする

        syncingTree = true;
        try { tree.View.SelectedItem = node; }
        finally { syncingTree = false; }
        Dispatcher.UIThread.Post(() => node.BringIntoView(), DispatcherPriority.Loaded);
    }

    static TreeViewItem? FindChild(TreeViewItem parent, string name) =>
        parent.Items.OfType<TreeViewItem>().FirstOrDefault(c =>
            c.Tag is FolderNode n && string.Equals(System.IO.Path.GetFileName(n.Path), name, FolderPath.Comparison));

    /// <summary>中のフォルダを読み直す。開いていた項目は、読み直したあとも開いておく。</summary>
    async Task ReloadChildrenAsync(TreeViewItem item)
    {
        if (item.Tag is not FolderNode node) return;
        var expanded = item.Items.OfType<TreeViewItem>()
            .Where(c => c.IsExpanded && c.Tag is FolderNode)
            .Select(c => ((FolderNode)c.Tag!).Path).ToList();
        node.Loading = null;
        await LoadChildrenAsync(item);
        foreach (var c in item.Items.OfType<TreeViewItem>())
            if (c.Tag is FolderNode n && expanded.Any(p => string.Equals(p, n.Path, FolderPath.Comparison)))
                c.IsExpanded = true;
    }

    void FolderTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (syncingTree) return;
        if (FolderTree.SelectedItem is TreeViewItem { Tag: FolderNode node }) NavigateTo(node.Path);
    }

    // ───── 右クリックメニュー ─────

    TreeViewItem? menuTarget; // 右クリックした項目(右クリックでは選択を変えない = そのフォルダを開かない)
    FolderNode? MenuNode => menuTarget?.Tag as FolderNode;

    void FolderTree_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(FolderTree).Properties.IsRightButtonPressed)
        {
            menuTarget = null;
            return;
        }
        menuTarget = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        e.Handled = true;
    }

    void FolderTreeMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        menuTarget ??= FolderTree.SelectedItem as TreeViewItem; // キーボード(メニューキー)で開いたとき
        FtReveal.IsEnabled = FtCopyPath.IsEnabled = MenuNode != null;
    }

    void FolderTree_Reveal(object? sender, RoutedEventArgs e)
    {
        if (MenuNode is not { } node) return;
        // 書庫は、書庫のファイルを選んだ状態で開く
        try { PlatformShell.Reveal(File.Exists(node.Path) ? node.Path : null, node.Path); }
        catch (Exception ex) { Status.Text = "開けませんでした: " + ex.Message; }
    }

    void FolderTree_CopyPath(object? sender, RoutedEventArgs e)
    {
        if (MenuNode is { } node) CopyText(node.Path);
    }

    async void FolderTree_Refresh(object? sender, RoutedEventArgs e)
    {
        if (menuTarget is { Tag: FolderNode } item) await ReloadChildrenAsync(item);
        else
        {
            RebuildTree(mainTree);
            await mainTree.Roots!;
        }
        if (currentFolder != null) SyncFolderTree(mainTree, currentFolder);
    }

    // ───── 表示のオン・オフ、最小化・高さ ─────

    RowDefinition FolderTreeRow => LeftPanel.RowDefinitions[1];

    /// <summary>左パネルのツリーの表示を切り替える。オフのあいだはツリーを読まないので、オンにしたときに作り直す。</summary>
    void ShowFolderTree_Click(object? sender, RoutedEventArgs e)
    {
        settings.ShowFolderTree = !settings.ShowFolderTree;
        FolderTreeMenuItem.IsChecked = settings.ShowFolderTree;
        // 最小化したままだと、オンにしてもツリーが出ない
        if (settings.ShowFolderTree) settings.FolderTreeCollapsed = false;
        settings.Save();
        ApplyFolderTreeLayout();
        if (settings.ShowFolderTree)
        {
            RebuildTree(mainTree);
            if (currentFolder != null) SyncFolderTree(mainTree, currentFolder);
        }
        else
        {
            // 読み込みの途中ならやめる
            mainTree.BuildSeq++;
            mainTree.SyncSeq++;
            // ツリーにフォーカスがあったときは、一覧に移す(キー操作が効かなくならないように)
            Dispatcher.UIThread.Post(() =>
            {
                if (FocusManager?.GetFocusedElement() == null) FocusSelectedListItem();
            });
        }
    }

    void FolderTree_Toggle(object? sender, RoutedEventArgs e)
    {
        settings.FolderTreeCollapsed = !settings.FolderTreeCollapsed;
        settings.Save();
        ApplyFolderTreeLayout();
    }

    void ApplyFolderTreeLayout()
    {
        bool show = settings.ShowFolderTree;
        // ツリーを出さないときは、見出しも隠して「サブフォルダ」の欄を左に詰める(ピンは右端のまま)
        FolderTreeToggle.IsVisible = show;
        FolderTreeHeader.ColumnDefinitions[0].Width = show ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        FolderTreeHeader.ColumnDefinitions[2].Width = show ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        TreeDepthBox.HorizontalAlignment = show ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;

        bool collapsed = !show || settings.FolderTreeCollapsed;
        FolderTreeArrow.Text = collapsed ? "▸" : "▾";
        FolderTreeBox.IsVisible = FolderTreeSplitter.IsVisible = !collapsed;
        FolderTreeRow.Height = collapsed ? new GridLength(0) : new GridLength(Math.Max(80, settings.FolderTreeHeight));
        LeftPanel.RowDefinitions[2].Height = new GridLength(collapsed ? 0 : 8);
    }

    void FolderTreeSplitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        settings.FolderTreeHeight = Math.Round(FolderTreeRow.ActualHeight);
        settings.Save();
    }

    // ───── サブフォルダの読み込みの深さ(メニューと同じ設定) ─────

    void SelectDepthBox()
    {
        bool prev = suppressDepthChange;
        suppressDepthChange = true;
        TreeDepthBox.SelectedItem = TreeDepthBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag?.ToString() == settings.SubfolderDepth.ToString());
        suppressDepthChange = prev;
    }

    void TreeDepth_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (suppressDepthChange) return;
        if (TreeDepthBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int depth))
            SetSubfolderDepth(depth);
    }
}
