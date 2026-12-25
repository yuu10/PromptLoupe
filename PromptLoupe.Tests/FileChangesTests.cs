using static PromptLoupe.FileChanges;

namespace PromptLoupe.Tests;

public class FileChangesTests
{
    static readonly string Dir = Path.Combine(Path.GetTempPath(), "pl");
    static string P(params string[] parts) => Path.Combine(new[] { Dir }.Concat(parts).ToArray());
    static bool IsImage(string p) => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

    static List<Result> Run(string[] items, Change[] changes, params string[] existing)
    {
        var set = new HashSet<string>(existing);
        return Map(items, changes, set.Contains, IsImage, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleted_IsRemoved() =>
        Assert.Equal(new[] { new Result(P("a.png"), null) },
            Run(new[] { P("a.png"), P("b.png") }, new[] { new Change(P("a.png"), null) }, P("b.png")));

    [Fact]
    public void Renamed_IsReplaced() =>
        Assert.Equal(new[] { new Result(P("a.png"), P("c.png")) },
            Run(new[] { P("a.png") }, new[] { new Change(P("a.png"), P("c.png")) }, P("c.png")));

    [Fact]
    public void RenamedToNonImage_IsRemoved() =>
        Assert.Equal(new[] { new Result(P("a.png"), null) },
            Run(new[] { P("a.png") }, new[] { new Change(P("a.png"), P("a.txt")) }, P("a.txt")));

    [Fact]
    public void FolderDeleted_RemovesItemsInside() =>
        Assert.Equal(new[] { new Result(P("sub", "x.png"), null), new Result(P("sub", "deep", "y.png"), null) },
            Run(new[] { P("sub", "x.png"), P("sub", "deep", "y.png"), P("subway.png") },
                new[] { new Change(P("sub"), null) }, P("subway.png")));

    [Fact]
    public void FolderRenamed_MovesItemsInside() =>
        Assert.Equal(new[] { new Result(P("sub", "deep", "y.png"), P("new", "deep", "y.png")) },
            Run(new[] { P("sub", "deep", "y.png") }, new[] { new Change(P("sub"), P("new")) }, P("new", "deep", "y.png")));

    /// <summary>保存のときに、元のファイルを消して一時ファイルの名前を元に戻すアプリ。ファイルは残っているので、何もしない。</summary>
    [Fact]
    public void DeleteThenRestore_IsIgnored() =>
        Assert.Empty(Run(new[] { P("a.png") },
            new[] { new Change(P("a.png"), null), new Change(P("a.tmp"), P("a.png")) }, P("a.png")));

    [Fact]
    public void RenamedTwice_UsesLastName() =>
        Assert.Equal(new[] { new Result(P("a.png"), P("c.png")) },
            Run(new[] { P("a.png") }, new[] { new Change(P("a.png"), P("b.png")), new Change(P("b.png"), P("c.png")) }, P("c.png")));

    [Fact]
    public void Unrelated_IsIgnored() =>
        Assert.Empty(Run(new[] { P("a.png") }, new[] { new Change(P("z.png"), null) }, P("a.png")));

    [Fact]
    public void CaseInsensitive_OnWindows() =>
        Assert.Single(Map(new[] { P("A.png") }, new[] { new Change(P("a.png"), null) },
            _ => false, IsImage, StringComparison.OrdinalIgnoreCase));

    // ───── 増えた画像 ─────

    /// <summary>existing にあるものだけをファイルとみなす。フォルダの中の画像は、深さを見て existing から選ぶ。</summary>
    static List<string> RunAdded(string[] paths, int depth, params string[] existing) =>
        Added(paths, Dir, depth, p => IsImage(p) && existing.Contains(p),
            (dir, d) => existing.Where(f => IsImage(f) && FolderPath.RelativeParts(dir, f, StringComparison.Ordinal) is { Length: > 0 } r
                                            && (d < 0 || r.Length - 1 <= d)),
            StringComparison.Ordinal);

    [Fact]
    public void Added_PicksExistingImagesOnce() =>
        Assert.Equal(new[] { P("a.png") },
            RunAdded(new[] { P("a.png"), P("a.png"), P("b.txt"), P("gone.png") }, 0, P("a.png"), P("b.txt")));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(-1, 3)]
    public void Added_RespectsDepth(int depth, int expected)
    {
        string[] files = { P("a.png"), P("sub", "b.png"), P("sub", "deep", "c.png") };
        Assert.Equal(files.Take(expected), RunAdded(files, depth, files));
    }

    /// <summary>フォルダごと移動してきたときは、フォルダの通知しか来ないことがある。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(-1, 2)]
    public void Added_FolderExpandsToImagesInside(int depth, int expected)
    {
        string[] files = { P("sub", "b.png"), P("sub", "deep", "c.png") };
        Assert.Equal(files.Take(expected), RunAdded(new[] { P("sub") }, depth, files));
    }

    [Fact]
    public void Added_OutsideFolder_IsIgnored()
    {
        string other = Path.Combine(Path.GetTempPath(), "other", "a.png");
        Assert.Empty(RunAdded(new[] { other, Dir }, -1, other));
    }
}
