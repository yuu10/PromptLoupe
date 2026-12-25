using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PromptLoupe;

/// <summary>
/// サムネイルの生成とメモリキャッシュ(ディスクには保存しない)。
/// - 画面に表示された項目だけ、バックグラウンドで縮小画像を作る
/// - 直近に要求されたものを先に処理する(スクロール中も見えている分が先に出る)
/// - 大きさは何段階かに決めておく(<see cref="SizeFor"/>)。左の一覧は <see cref="ListSize"/>、グリッド表示は大きさの設定に合わせる
/// - 左の一覧用は枚数、グリッド用の大きいものは合計のメモリで上限を決め、超えたら古いものから捨てる
/// </summary>
public static class ThumbnailService
{
    /// <summary>左の一覧のサムネイルの長辺(ピクセル。一覧の最大表示 96px の高DPI分を含む)。</summary>
    public const int ListSize = 160;

    static readonly int[] Sizes = { ListSize, 256, 384, 512, 768 };

    const int SmallCapacity = 600;                // ListSize のものを、メモリに持つ最大枚数
    const long LargeCapacity = 160L * 1024 * 1024; // それより大きいものの、合計の最大バイト数
    const long CollectEvery = 64L * 1024 * 1024;  // 捨てた分がこれだけたまったら、GC を促す
    const int MaxQueue = 600;                     // 待ち行列の上限(古い要求から捨てる)

    sealed record Entry(string Path, int Size, Bitmap Img, long Bytes);
    sealed record Pending(string Path, int Size, Func<bool> Wanted, Action Done, Action Cancelled);

    static readonly object Gate = new();
    static readonly LinkedList<Entry> SmallLru = new();
    static readonly LinkedList<Entry> LargeLru = new();
    static readonly Dictionary<(string Path, int Size), LinkedListNode<Entry>> Map = new();
    static readonly HashSet<string> Failed = new();
    static readonly LinkedList<Pending> Queue = new();
    static readonly int MaxWorkers = Math.Max(1, Environment.ProcessorCount / 2);
    static int workers;
    static long largeBytes, droppedBytes;

    /// <summary>必要なピクセル数を満たす、いちばん小さい段階(上限を超えたら、いちばん大きい段階)。</summary>
    public static int SizeFor(double pixels)
    {
        foreach (int s in Sizes)
            if (s >= pixels) return s;
        return Sizes[^1];
    }

    static LinkedList<Entry> LruOf(int size) => size == ListSize ? SmallLru : LargeLru;

    /// <summary>キャッシュにあれば true(画像は img に入る。生成に失敗した画像は true で img が null)。</summary>
    public static bool TryGet(string path, int size, out Bitmap? img)
    {
        lock (Gate)
        {
            if (Map.TryGetValue((path, size), out var node))
            {
                var lru = LruOf(size);
                lru.Remove(node);
                lru.AddFirst(node);
                img = node.Value.Img;
                return true;
            }
            img = null;
            return Failed.Contains(path);
        }
    }

    /// <summary>ほかの大きさのものがキャッシュにあれば返す(大きいものから。必要な大きさができるまでの仮の表示用)。</summary>
    public static Bitmap? AnySize(string path)
    {
        lock (Gate)
        {
            for (int i = Sizes.Length - 1; i >= 0; i--)
                if (Map.TryGetValue((path, Sizes[i]), out var node)) return node.Value.Img;
        }
        return null;
    }

    /// <summary>
    /// 生成を依頼する。完了したら done を、取り下げられたら cancelled を、UIスレッドで呼ぶ。
    /// 取り下げるのは、待ち行列があふれたときと、順番が来たときに wanted が false(もう画面にない)のとき。
    /// (あふれたときに再要求すると、あふれ続けて止まらなくなるので、画面にないものは cancelled で再要求しないこと)
    /// </summary>
    public static void Request(string path, int size, Func<bool> wanted, Action done, Action cancelled)
    {
        var dropped = new List<Action>();
        bool startWorker = false;

        lock (Gate)
        {
            Queue.AddFirst(new Pending(path, size, wanted, done, cancelled));
            while (Queue.Count > MaxQueue)
            {
                dropped.Add(Queue.Last!.Value.Cancelled);
                Queue.RemoveLast();
            }
            if (workers < MaxWorkers)
            {
                workers++;
                startWorker = true;
            }
        }

        foreach (var d in dropped) Dispatcher.UIThread.Post(d);
        if (startWorker) Task.Run(Worker);
    }

    /// <summary>中身が変わった画像のサムネイルを捨てる(次に表示されたときに作り直す)。作れなかった画像も、もう一度試すようにする。</summary>
    public static void Forget(IEnumerable<string> changed)
    {
        lock (Gate)
        {
            foreach (var path in changed)
                foreach (int size in Sizes)
                    if (Map.TryGetValue((path, size), out var node)) Drop(node);
            Failed.Clear();
        }
    }

    static void Worker()
    {
        while (true)
        {
            Pending req;
            lock (Gate)
            {
                if (Queue.Count == 0)
                {
                    workers--;
                    return;
                }
                req = Queue.First!.Value;
                Queue.RemoveFirst();
            }

            if (!req.Wanted())
            {
                Dispatcher.UIThread.Post(req.Cancelled);
                continue;
            }

            Bitmap? img = null;
            try { img = ImageLoader.Load(req.Path, req.Size); }
            catch { /* 壊れた画像・非対応形式 */ }

            bool collect = false;
            lock (Gate)
            {
                if (img != null) collect = Add(req.Path, req.Size, img);
                else Failed.Add(req.Path);
            }
            Dispatcher.UIThread.Post(req.Done);
            // 画像の本体は .NET の外のメモリにあり、GC からは小さく見える。大きいサムネイルをたくさん捨てたあとは、
            // 回収が遅れてメモリが膨らまないように、こちらから促す(処理は止めない)
            if (collect) GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        }
    }

    /// <summary>キャッシュに入れ、上限を超えた分を捨てる。捨てた分がたまって、GC を促したほうがよければ true。</summary>
    static bool Add(string path, int size, Bitmap img)
    {
        if (Map.TryGetValue((path, size), out var old)) Drop(old);
        long bytes = 4L * img.PixelSize.Width * img.PixelSize.Height;
        var lru = LruOf(size);
        Map[(path, size)] = lru.AddFirst(new Entry(path, size, img, bytes));
        if (lru == LargeLru) largeBytes += bytes;

        // 捨てた画像は Dispose しない(一覧の項目がまだ表示しているかもしれないので、GC に任せる)
        while (SmallLru.Count > SmallCapacity) Drop(SmallLru.Last!);
        while (largeBytes > LargeCapacity && LargeLru.Count > 1) Drop(LargeLru.Last!);

        if (droppedBytes < CollectEvery) return false;
        droppedBytes = 0;
        return true;
    }

    static void Drop(LinkedListNode<Entry> node)
    {
        var e = node.Value;
        Map.Remove((e.Path, e.Size));
        node.List!.Remove(node);
        if (e.Size == ListSize) return;
        largeBytes -= e.Bytes;
        droppedBytes += e.Bytes;
    }
}
