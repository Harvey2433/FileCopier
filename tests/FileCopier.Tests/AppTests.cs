using FileCopier.Cli;
using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class AppTests
{
    [Fact]
    public void Missing_list_returns_usage_error()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.txt");

        Assert.Equal(2, App.Run(["--list", missing, "--no-pause", "--no-log"]));
    }

    [Fact]
    public void Copies_directory_without_duplicates()
    {
        using var temp = new TempDir();
        var root = temp.Dir("src");
        temp.File("src/a.txt", "A");
        temp.File("src/sub/b.txt", "BB");
        temp.Dir("src/empty");
        var list = temp.File("list.txt", root);
        var destination = Path.Combine(temp.Path, "out");

        var exit = App.Run(
        [
            "--list", list,
            "--dest", destination,
            "--yes",
            "--batch",
            "--no-log",
        ]);

        Assert.Equal(0, exit);

        var mapper = new DestinationMapper(destination);
        Assert.True(mapper.TryMap(root, out var mappedRoot, out var error), error);

        var files = Directory.GetFiles(mappedRoot, "*", SearchOption.AllDirectories);
        Assert.Equal(2, files.Length);
        Assert.Contains(files, f => f.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, f => f.EndsWith("b.txt", StringComparison.OrdinalIgnoreCase));
        Assert.True(Directory.Exists(Path.Combine(mappedRoot, "empty")));
    }

    [Fact]
    public void Dry_run_writes_nothing()
    {
        using var temp = new TempDir();
        var root = temp.Dir("src");
        temp.File("src/a.txt", "A");
        var list = temp.File("list.txt", root);
        var destination = Path.Combine(temp.Path, "out");
        var log = new FileInfo(Path.Combine(AppContext.BaseDirectory, "FileCopier.log"));
        var previousLength = log.Exists ? log.Length : -1;

        var exit = App.Run(
        [
            "--list", list,
            "--dest", destination,
            "--dry-run",
            "--yes",
            "--batch",
        ]);

        Assert.Equal(0, exit);
        Assert.False(Directory.Exists(destination));
        log.Refresh();
        Assert.Equal(previousLength, log.Exists ? log.Length : -1);
    }

    [Fact]
    public void Dry_run_honors_an_explicit_log()
    {
        using var temp = new TempDir();
        var list = temp.File("list.txt", temp.File("a.txt"));
        var destination = Path.Combine(temp.Path, "out");
        var log = Path.Combine(temp.Path, "preview.log");

        var exit = App.Run(
        [
            "--list", list,
            "--dest", destination,
            "--log", log,
            "--dry-run",
            "--batch",
        ]);

        Assert.Equal(0, exit);
        Assert.False(Directory.Exists(destination));
        Assert.Contains("dryRun=True", File.ReadAllText(log));
    }

    [Fact]
    public void Zero_match_plans_nothing_and_fails()
    {
        using var temp = new TempDir();
        var root = temp.Dir("src");
        temp.File("src/a.txt", "A");
        var list = temp.File("list.txt", Path.Combine(root, "*.nomatch"));

        var exit = App.Run(
        [
            "--list", list,
            "--dest", Path.Combine(temp.Path, "out"),
            "--yes",
            "--batch",
            "--no-log",
        ]);

        Assert.Equal(2, exit);
    }

    [Fact]
    public void Version_returns_success()
    {
        Assert.Equal(0, App.Run(["--version", "--no-pause"]));
    }

    [Fact]
    public void Unknown_argument_returns_usage_error()
    {
        Assert.Equal(2, App.Run(["--definitely-not-an-option"]));
    }
}

