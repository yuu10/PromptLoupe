using Avalonia.Interactivity;
using Avalonia.Threading;
using PromptLoupe.Metadata;

namespace PromptLoupe;

// 新しく増えた画像を一覧に加える処理と、手動の再読み込み(F5・パスの欄の ⟳・メニュー「表示」)。
// どちらも、表示中の画像・ズーム・選択は変えない。
//
// 増えた画像: 見張り(MainWindow.Watcher.cs)の通知 → FindAddedImages で候補を選ぶ → waiting に入れる
// → AddWaitingLoop が書き込みの終わりを待ち、メタデータを読んで AddItems で一覧に入れる。
public partial class MainWindow
{
    /// <summary>書き込みが終わるのを待っている画像。</summary>
    sealed class WaitingFile
    {
        public long Size = -1;
        public DateTime Modified;
        public DateTime LastChange = DateTime.UtcNow; // 大きさか日時が最後に変わったとき
    }

    static readonly TimeSpan WaitInterval = TimeSpan.FromMilliseconds(250);
    static readonly TimeSpan SlowWaitInterval = TimeSpan.FromSeconds(1); // 長く待っているときの間隔
    static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(10);     // これだけ変化がなく、読めないままなら、あきらめる

    static StringComparer PathComparer => StringComparer.FromComparison(PathComparison);

    readonly Dictionary<string, WaitingFile> waiting = new(PathComparer);
    bool waitingLoopRunning;
    int waitingSeq;     // 別のフォルダを開いたら増やす。前のフォルダの分の結果を捨てるため
    bool folderLoading; // 一覧を作り直しているあいだは、見張りの通知を反映しない

    /// <summary>一覧ができた。読み込んでいる間に来た通知を反映する。</summary>
    void EndFolderLoading()
    {
        folderLoading = false;
        Dispatcher.UIThread.Post(ApplyFileChanges);
    }

    void ClearWaiting()
    {
        waitingSeq++;
        waiting.Clear();
    }

    // ───── 増えた画像 ─────

    /// <summary>新しくできたパスから、一覧にない画像を選んで、書き込みの終わりを待つ列に入れる。</summary>
    async void FindAddedImages(List<string> paths)
    {
        if (paths.Count == 0 || currentFolder == null) return;
        int seq = waitingSeq;
        string folder = currentFolder;
        int depth = settings.SubfolderDepth;

        var images = await Task.Run(() => FileChanges.Added(paths, folder, depth,
            p => IsImage(p) && File.Exists(p),
            (dir, d) => IsPlainFolder(dir) ? EnumerateImages(dir, d) : Array.Empty<string>(),
            PathComparison));
        if (seq != waitingSeq || images.Count == 0) return;

        var known = items.Select(f => f.Path).ToHashSet(PathComparer);
        WaitFor(images.Where(p => !known.Contains(p)));
    }

    /// <summary>フォルダで、シンボリックリンク/ジャンクションではない(EnumerateImages と同じく、リンクの中は読まない)。</summary>
    static bool IsPlainFolder(string path)
    {
        try
        {
            var d = new DirectoryInfo(path);
            return d.Exists && !d.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch { return false; }
    }

    void WaitFor(IEnumerable<string> paths)
    {
        foreach (var p in paths) waiting.TryAdd(p, new WaitingFile());
        if (waiting.Count > 0 && !waitingLoopRunning) _ = AddWaitingLoop();
    }

    /// <summary>待っている画像を定期的に確かめ、書き込みが終わったものから一覧に加える。待つものがなくなったら終わる。</summary>
    async Task AddWaitingLoop()
    {
        waitingLoopRunning = true;
        try
        {
            while (waiting.Count > 0)
            {
                bool slow = waiting.Values.All(w => DateTime.UtcNow - w.LastChange > TimeSpan.FromSeconds(10));
                await Task.Delay(slow ? SlowWaitInterval : WaitInterval);
                if (folderLoading || currentFolder == null) continue;

                int seq = waitingSeq;
                string folder = currentFolder;
                var targets = waiting.ToList();
                var ready = new List<FileItem>();
                var finished = new List<string>(); // 加えるか、あきらめたもの
                await Task.Run(() => Parallel.ForEach(targets,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                    t =>
                    {
                        bool done = CheckWaiting(t.Key, t.Value, folder, out var item);
                        lock (ready)
                        {
                            if (done) finished.Add(t.Key);
                            if (item != null) ready.Add(item);
                        }
                    }));

                if (seq != waitingSeq || folderLoading) continue; // 別のフォルダを開いた、または再読み込み中(次の回に確かめ直す)
                foreach (var p in finished) waiting.Remove(p);
                AddItems(ready);
            }
        }
        finally
        {
            waitingLoopRunning = false;
        }
    }

    /// <summary>
    /// 書き込みが終わったかを確かめ、終わっていればメタデータを読んで item を作る。もう待たなくてよければ true。
    /// 終わったとみなすのは、前に見たときから大きさも日時も変わらず、書き込み中のアプリがないとき。
    /// </summary>
    static bool CheckWaiting(string path, WaitingFile w, string folder, out FileItem? item)
    {
        item = null;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return true; // 一時ファイルだった、またはすぐに消された
            if (fi.Length != w.Size || fi.LastWriteTimeUtc != w.Modified)
            {
                w.Size = fi.Length;
                w.Modified = fi.LastWriteTimeUtc;
                w.LastChange = DateTime.UtcNow;
                return false;
            }
            if (fi.Length > 0 && !IsBeingWritten(path))
            {
                var read = new FileItem(path, folder) { Meta = MetadataReader.Read(path) };
                // 読んでいる間に書き足されていたら、次の回にやり直す
                fi.Refresh();
                if (fi.Exists && fi.Length == w.Size && fi.LastWriteTimeUtc == w.Modified)
                {
                    item = read;
                    return true;
                }
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // まだ読めない。次の回に確かめ直す
        }
        return DateTime.UtcNow - w.LastChange > GiveUpAfter;
    }

    /// <summary>
    /// ほかのアプリが書き込み用に開いているか。Windows のコピーは、最初に大きさを確保してから書くので、大きさだけでは分からない
    /// (Linux・Mac では、書き込み中でも分からないことがある。大きさと日時の変化で見る)。
    /// 開くのは一瞬だけにして、書き込むアプリの邪魔をしない。
    /// </summary>
    static bool IsBeingWritten(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>増えた画像を、いまの並び順と絞り込みに合わせて一覧に入れる。表示中の画像と選択は変えない。</summary>
    void AddItems(List<FileItem> added)
    {
        var known = items.Select(f => f.Path).ToHashSet(PathComparer);
        added = added.Where(f => known.Add(f.Path)).ToList();
        if (added.Count == 0) return;

        ThumbnailService.Forget(added.Select(f => f.Path)); // 前に同じ名前の画像があったときのサムネイルを使わない
        bool wasEmpty = items.Count == 0;
        items.AddRange(added);
        UpdateRequestTypes();
        var visible = added.Where(FilterItem).ToList();
        var comparer = new FileItemComparer(SortKey, DescBox.IsChecked == true);
        suppressSelection = true;
        try
        {
            foreach (var f in visible) shown.Insert(SortedIndex(f, comparer), f);
        }
        finally
        {
            suppressSelection = false;
        }
        SyncGridSelection();
        if (currentItem != null) lastShownIndex = shown.IndexOf(currentItem);
        UpdateCount();
        NotifyTagStats();

        // 空のフォルダに最初の画像が入ったときだけは、それを表示する
        if (wasEmpty && currentItem == null && shown.Count > 0) FileList.SelectedIndex = 0;

        int hidden = added.Count - visible.Count;
        Status.Text = $"新しい画像を {added.Count} 枚、一覧に加えました" +
                      (hidden > 0 ? $"(うち {hidden} 枚は、絞り込みに合わないので出していません)" : "");
    }

    /// <summary>並び順を保って item を入れる位置(二分探索)。</summary>
    int SortedIndex(FileItem item, FileItemComparer comparer)
    {
        int lo = 0, hi = shown.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (comparer.Compare(shown[mid], item) <= 0) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    void AutoAdd_Click(object? sender, RoutedEventArgs e)
    {
        settings.AutoAddImages = !settings.AutoAddImages;
        AutoAddMenu.IsChecked = settings.AutoAddImages;
        settings.Save();
        if (settings.AutoAddImages) ReloadFolder(); // オフの間に増えていた画像も加える
        else ClearWaiting();
    }

    // ───── 再読み込み ─────

    void Reload_Click(object? sender, RoutedEventArgs e) => ReloadFolder();

    /// <summary>
    /// 開いているフォルダを読み直し、増えた・消えた・上書きされた画像だけを一覧に反映する。
    /// 変わっていない画像の項目はそのまま使う(メタデータを読み直さず、表示中の画像・ズーム・選択も保つ)。
    /// </summary>
    async void ReloadFolder()
    {
        if (currentFolder == null || folderLoading) return;
        string folder = currentFolder;
        if (currentIsArchive)
        {
            OpenFolder(folder, currentItem?.Path); // 書庫は開き直す
            return;
        }

        int seq = folderSeq;
        int depth = settings.SubfolderDepth;
        folderLoading = true;
        Status.Text = "再読み込み中…";
        StartWatcher(folder, depth); // 見張りが止まっていたとき(フォルダが一度消えたなど)のために、始め直す

        var old = new Dictionary<string, FileItem>(PathComparer);
        foreach (var f in items) old.TryAdd(f.Path, f);
        string? currentPath = currentItem?.Path;

        var (exists, fresh, changed) = await Task.Run(() => ReadFolderAgain(folder, depth, old, currentPath));
        if (seq != folderSeq) return; // 別のフォルダが開かれた

        if (!exists)
        {
            EndFolderLoading();
            Status.Text = "フォルダが見つかりません: " + folder;
            return;
        }

        // できたばかりの画像は、まだ書き込み中かもしれないので、増えた画像と同じように待ってから加える
        var recent = DateTime.Now - TimeSpan.FromSeconds(3);
        var stillWriting = fresh.Where(f => !old.ContainsKey(f.Path) && (f.Modified > recent || waiting.ContainsKey(f.Path)))
            .ToHashSet();
        fresh.RemoveAll(stillWriting.Contains);

        var freshPaths = fresh.Select(f => f.Path).ToHashSet(PathComparer);
        int added = fresh.Count(f => !old.ContainsKey(f.Path));
        int removed = old.Keys.Count(p => !freshPaths.Contains(p));

        ThumbnailService.Forget(changed);
        int oldIndex = currentItem == null ? 0 : Math.Max(0, shown.IndexOf(currentItem));
        items = fresh;
        RefreshView();
        NotifyTagStats();
        ReselectAfterReload(oldIndex);

        string note = "再読み込みしました" + ReloadSummary(added, removed, changed.Count) + "。";
        var toRead = items.Where(f => f.Meta == null || f.Meta.Error != null || changed.Contains(f.Path)).ToList();
        if (toRead.Count > 0) StartScan(toRead, note);
        else Status.Text = note + CountSummary();

        WaitFor(stillWriting.Select(f => f.Path));
        EndFolderLoading();
    }

    static string ReloadSummary(int added, int removed, int changed)
    {
        var parts = new List<string>();
        if (added > 0) parts.Add($"{added} 枚追加");
        if (removed > 0) parts.Add($"{removed} 枚なくなりました");
        if (changed > 0) parts.Add($"{changed} 枚更新");
        return parts.Count == 0 ? "" : $"({string.Join("、", parts)})";
    }

    /// <summary>
    /// フォルダを読み直して、一覧の項目を作る。大きさと更新日時が同じ画像は、前の項目(old)をそのまま使う。
    /// 上書きされた画像のパスは Changed に入れる(メタデータは、読み直すまで前のものを引き継ぐ。表示中の画像だけは、ここで読む)。
    /// </summary>
    static (bool Exists, List<FileItem> Items, HashSet<string> Changed) ReadFolderAgain(
        string folder, int depth, Dictionary<string, FileItem> old, string? currentPath)
    {
        var list = new List<FileItem>();
        var changed = new HashSet<string>(PathComparer);
        if (!Directory.Exists(folder)) return (false, list, changed);

        foreach (var path in EnumerateImages(folder, depth))
        {
            FileItem item;
            try { item = new FileItem(path, folder); }
            catch (IOException) { continue; } // 列挙したあとに消えた
            catch (UnauthorizedAccessException) { continue; }

            if (old.TryGetValue(path, out var before))
            {
                if (before.Size == item.Size && before.Modified == item.Modified) item = before;
                else
                {
                    changed.Add(path);
                    item.Meta = path == currentPath ? MetadataReader.Read(path) : before.Meta;
                }
            }
            list.Add(item);
        }
        return (true, list, changed);
    }

    /// <summary>表示中の画像が、消えた・上書きされた・前は表示できなかったときだけ、選び直して表示し直す。</summary>
    void ReselectAfterReload(int oldIndex)
    {
        if (currentItem != null && items.Contains(currentItem) && (gridMode || Img.Source != null))
        {
            lastShownIndex = shown.IndexOf(currentItem);
            return;
        }

        string? path = currentItem?.Path;
        var target = path == null ? null : shown.FirstOrDefault(f => PathEquals(f.Path, path));
        if (target == null && shown.Count > 0) target = shown[Math.Min(oldIndex, shown.Count - 1)];

        currentItem = null; // 選択し直したときに、表示を更新させる
        SetImage(null);     // 上書きされた画像は、読み直すときに前の画像が捨てられるので、先に表示から外す
        FileList.Selection.Clear();
        if (target != null) FileList.SelectedItem = target;
        else ClearImage();
        UpdateCount();
    }
}
