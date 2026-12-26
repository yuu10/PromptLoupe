using Avalonia.Threading;

namespace PromptLoupe;

// 開いているフォルダの見張り。ほかのアプリで画像が移動・削除・名前変更されたら、一覧に反映する
// (ファイルマネージャーで消したり名前を変えたりしたとき)。読み替えは FileChanges(Core)が行う。
// 新しく増えた画像も、設定(AutoAddImages)がオンなら一覧に加える(加えるところと再読み込みは MainWindow.Reload.cs)。
public partial class MainWindow
{
    FileSystemWatcher? watcher;
    readonly List<FileChanges.Change> pendingChanges = new();
    readonly List<string> pendingAdded = new(); // 新しくできた、または名前が変わって現れたパス(pendingChanges でロックする)
    int changeSeq; // 通知のたびに増やす。待っている間に次の通知が来たら、前の待ちは何もしない

    static StringComparison PathComparison =>
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>フォルダの見張りを始める(前の見張りは止める)。サブフォルダを読み込む設定なら、その中も見張る。</summary>
    void StartWatcher(string folder, int depth)
    {
        StopWatcher();
        try
        {
            var w = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = depth != 0,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 64 * 1024, // まとめて動かしたときに、通知があふれにくくする
            };
            w.Deleted += (_, e) => Enqueue(new FileChanges.Change(e.FullPath, null));
            w.Renamed += (_, e) => Enqueue(new FileChanges.Change(e.OldFullPath, e.FullPath), e.FullPath);
            w.Created += (_, e) => Enqueue(null, e.FullPath);
            w.Error += (_, e) =>
            {
                // 一度に大量に増えて通知があふれた。取りこぼしがあるので、フォルダを読み直して合わせる
                if (e.GetException() is not InternalBufferOverflowException) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (watcher == w && settings.AutoAddImages) ReloadFolder();
                });
            };
            w.EnableRaisingEvents = true;
            watcher = w;
        }
        catch
        {
            // 見張れないフォルダ(ネットワークの一部など)では、見張らない
        }
    }

    void StopWatcher()
    {
        watcher?.Dispose();
        watcher = null;
        lock (pendingChanges)
        {
            pendingChanges.Clear();
            pendingAdded.Clear();
        }
    }

    /// <summary>通知をためて、少し待ってからまとめて反映する(まとめて動かしたときに、1件ずつ反映しない)。</summary>
    void Enqueue(FileChanges.Change? change, string? added = null)
    {
        lock (pendingChanges)
        {
            if (change is { } c) pendingChanges.Add(c);
            if (added != null) pendingAdded.Add(added);
        }
        int seq = Interlocked.Increment(ref changeSeq);
        _ = Task.Delay(300).ContinueWith(_ =>
        {
            if (seq == Volatile.Read(ref changeSeq)) Dispatcher.UIThread.Post(ApplyFileChanges);
        });
    }

    void ApplyFileChanges()
    {
        if (folderLoading) return; // 一覧ができてから(EndFolderLoading)反映する
        List<FileChanges.Change> changes;
        List<string> added;
        lock (pendingChanges)
        {
            changes = pendingChanges.ToList();
            added = pendingAdded.ToList();
            pendingChanges.Clear();
            pendingAdded.Clear();
        }
        if (currentFolder == null || currentIsArchive) return;
        ApplyRemovedAndRenamed(changes, currentFolder);
        if (settings.AutoAddImages) FindAddedImages(added);
    }

    /// <summary>移動・削除・名前の変更を、一覧に反映する。</summary>
    void ApplyRemovedAndRenamed(List<FileChanges.Change> changes, string folder)
    {
        if (changes.Count == 0) return;

        var results = FileChanges.Map(items.Select(f => f.Path).ToList(), changes,
            File.Exists, IsImage, PathComparison);
        if (results.Count == 0) return;

        var byPath = new Dictionary<string, FileItem>(
            OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var f in items) byPath.TryAdd(f.Path, f);

        var removed = new List<FileItem>();
        int renamed = 0;
        foreach (var r in results)
        {
            if (!byPath.TryGetValue(r.Path, out var item)) continue;
            if (r.NewPath == null)
            {
                removed.Add(item);
                continue;
            }

            // 名前が変わった項目を差し替える(メタデータは読み直さずに引き継ぐ)
            int idx = items.IndexOf(item);
            if (idx < 0) continue;
            var replacement = new FileItem(r.NewPath, folder) { Meta = item.Meta };
            bool wasCurrent = currentItem == item;
            items[idx] = replacement;
            int shownIdx = shown.IndexOf(item);
            if (shownIdx >= 0) ReplaceShown(shownIdx, replacement);
            if (wasCurrent)
            {
                currentItem = null; // 選択し直したときに、表示を更新させる
                FileList.SelectedItem = replacement;
            }
            renamed++;
        }

        if (removed.Count > 0)
        {
            if (currentItem == null || removed.Contains(currentItem))
            {
                RemoveItems(removed); // 表示中の画像が消えたときは、近くの画像を選び直す
            }
            else
            {
                // 見ている画像はそのまま。消えた項目だけを、一覧から外す
                suppressSelection = true;
                try
                {
                    foreach (var f in removed)
                    {
                        items.Remove(f);
                        shown.Remove(f);
                    }
                }
                finally
                {
                    suppressSelection = false;
                }
                UpdateRequestTypes();
                SyncGridSelection();
                UpdateCount();
                NotifyTagStats();
            }
        }

        var parts = new List<string>();
        if (removed.Count > 0) parts.Add($"{removed.Count} 枚が移動・削除されたので、一覧から外しました");
        if (renamed > 0) parts.Add($"{renamed} 枚の名前の変更を反映しました");
        if (parts.Count > 0) Status.Text = "ほかのアプリで、" + string.Join("。", parts);
    }
}
