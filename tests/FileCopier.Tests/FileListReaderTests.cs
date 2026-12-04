using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class FileListReaderTests
{
    [Fact]
    public void Read_trims_unquotes_skips_comments_and_dedupes()
    {
        using var temp = new TempDir();
        var first = temp.File("a.txt");
        var second = temp.File("b.txt");
        var listPath = temp.File("file.txt", string.Join(
            "\n",
            $"""
               "{first}"
             """,
            "   ",
            "# comment",
            "; another comment",
            second,
            $"\"{first}\"",
            "relative\\path.txt"));

        var list = FileListReader.Read(listPath);

        Assert.Equal(2, list.Entries.Count);
        Assert.Equal(first, list.Entries[0].FullPath);
        Assert.Equal(second, list.Entries[1].FullPath);
        Assert.Contains(list.Warnings, w => w.Contains("重复", StringComparison.Ordinal));
        Assert.Contains(list.Warnings, w => w.Contains("完全限定", StringComparison.Ordinal));
    }

    [Fact]
    public void Read_keeps_wildcards_and_normalizes()
    {
        using var temp = new TempDir();
        var pattern = Path.Combine(temp.Path, "sub", "..", "*.txt");
        var listPath = temp.File("file.txt", pattern);

        var list = FileListReader.Read(listPath);

        Assert.Single(list.Entries);
        Assert.Equal(Path.Combine(temp.Path, "*.txt"), list.Entries[0].FullPath);
    }

    [Fact]
    public void Read_missing_file_throws_FileListException()
    {
        using var temp = new TempDir();
        var missing = Path.Combine(temp.Path, "missing.txt");

        Assert.Throws<FileListException>(() => FileListReader.Read(missing));
    }
}
