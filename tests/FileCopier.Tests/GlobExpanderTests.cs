using System.Diagnostics;
using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class GlobExpanderTests
{
    [Fact]
    public void Top_level_wildcard_matches_only_that_level()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "*.txt"));

        Assert.False(result.HasErrors);
        Assert.Single(result.Matches);
        Assert.Equal(fixture.File("root", "a.txt"), Paths(result)[0], ignoreCase: true);
    }

    [Fact]
    public void Question_mark_matches_single_character()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "?.txt"));

        Assert.Single(result.Matches);
        Assert.EndsWith("a.txt", Paths(result)[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Star_matches_files_and_directories()
    {
        using var fixture = new TreeFixture();

        var paths = Paths(GlobExpander.Expand(Path.Combine(fixture.Root, "*")));

        Assert.Equal(4, paths.Length);
        Assert.Contains(paths, p => p.EndsWith("sub", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, p => p.EndsWith("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Trailing_separator_does_not_change_semantics()
    {
        using var fixture = new TreeFixture();

        var paths = Paths(GlobExpander.Expand(
            Path.Combine(fixture.Root, "*") + Path.DirectorySeparatorChar));

        Assert.Equal(4, paths.Length);
    }

    [Fact]
    public void Middle_segment_wildcard_is_supported()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "*", "*.txt"));

        Assert.False(result.HasErrors);
        Assert.Single(result.Matches);
        Assert.EndsWith(Path.Combine("sub", "c.txt"), Paths(result)[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Double_star_matches_all_levels()
    {
        using var fixture = new TreeFixture();

        var paths = Paths(GlobExpander.Expand(Path.Combine(fixture.Root, "**", "*.txt")));

        Assert.Equal(3, paths.Length);
        Assert.Contains(paths, p => p.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, p => p.EndsWith("c.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, p => p.EndsWith("d.txt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Double_star_as_last_segment_returns_directories()
    {
        using var fixture = new TreeFixture();

        var paths = Paths(GlobExpander.Expand(Path.Combine(fixture.Root, "**")));

        Assert.Equal(4, paths.Length);
        Assert.Contains(paths, p => p.EndsWith("sub", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, p => p.EndsWith("deep", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Matches_carry_file_metadata()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "a.txt"));

        var match = Assert.Single(result.Matches);
        Assert.False(match.IsDirectory);
        Assert.Equal(1, match.Length);
        Assert.NotEqual(default, match.LastWriteTimeUtc);
    }

    [Fact]
    public void Zero_matches_is_an_error_and_never_falls_back()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "*.nomatch"));

        Assert.Empty(result.Matches);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("没有匹配", StringComparison.Ordinal));
    }

    [Fact]
    public void Zero_matches_in_middle_segment_never_falls_back_to_parent()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "*", "*.nomatch"));

        Assert.Empty(result.Matches);
        Assert.True(result.HasErrors);
    }

    [Fact]
    public void Missing_literal_path_is_an_error()
    {
        using var fixture = new TreeFixture();

        var result = GlobExpander.Expand(Path.Combine(fixture.Root, "missing.txt"));

        Assert.Empty(result.Matches);
        Assert.True(result.HasErrors);
    }

    [Fact]
    public void Excluded_root_is_not_returned_or_descended()
    {
        using var fixture = new TreeFixture();
        var excluded = Path.Combine(fixture.Root, "sub");

        var paths = Paths(GlobExpander.Expand(Path.Combine(fixture.Root, "**", "*"), excludedRoot: excluded));

        Assert.DoesNotContain(paths, p => p.Contains("sub", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Hidden_files_are_included()
    {
        using var fixture = new TreeFixture();
        var hidden = Path.Combine(fixture.Root, "hidden.dat");
        File.WriteAllText(hidden, "H");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);

        var paths = Paths(GlobExpander.Expand(Path.Combine(fixture.Root, "*")));

        Assert.Contains(paths, p => p.EndsWith("hidden.dat", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Reparse_point_loop_is_skipped()
    {
        using var fixture = new TreeFixture();
        var loop = Path.Combine(fixture.Root, "sub", "loop");

        if (!TryCreateJunction(loop, fixture.Root))
        {
            return;
        }

        try
        {
            var result = GlobExpander.Expand(Path.Combine(fixture.Root, "**", "*.txt"));

            Assert.Equal(3, result.Matches.Count);
            Assert.Contains(result.Diagnostics, d => d.Message.Contains("重解析点", StringComparison.Ordinal));
        }
        finally
        {
            try
            {
                Directory.Delete(loop);
            }
            catch (IOException)
            {
            }
        }
    }

    private static string[] Paths(GlobResult result) =>
        result.Matches.Select(match => match.Path).ToArray();

    private static bool TryCreateJunction(string link, string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });

            if (process is null)
            {
                return false;
            }

            process.WaitForExit(10_000);
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private sealed class TreeFixture : IDisposable
    {
        private readonly TempDir _temp = new();

        public TreeFixture()
        {
            Root = _temp.Dir("root");
            _temp.File("root/a.txt", "A");
            _temp.File("root/b.log", "B");
            _temp.File("root/sub/c.txt", "C");
            _temp.File("root/sub/deep/d.txt", "D");
            _temp.Dir("root/empty");
        }

        public string Root { get; }

        public string File(string relativeDirectory, string name) =>
            Path.Combine(_temp.Path, relativeDirectory, name);

        public void Dispose() => _temp.Dispose();
    }
}
