using FileCopier.Cli;
using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class CliParserTests
{
    [Fact]
    public void Parse_help_and_version()
    {
        var help = CliParser.Parse(["--help"]);
        Assert.NotNull(help.Options);
        Assert.True(help.Options.ShowHelp);

        var version = CliParser.Parse(["-V"]);
        Assert.NotNull(version.Options);
        Assert.True(version.Options.ShowVersion);
    }

    [Fact]
    public void Parse_batch_sets_non_interactive_defaults()
    {
        var result = CliParser.Parse(["--batch"]);
        var options = Assert.IsType<AppOptions>(result.Options);

        Assert.True(options.Batch);
        Assert.True(options.AssumeYes);
        Assert.True(options.NoPause);
    }

    [Fact]
    public void Parse_full_options()
    {
        using var temp = new TempDir();
        var list = temp.File("list.txt");
        var dest = temp.Dir("out");
        var log = Path.Combine(temp.Path, "run.log");

        var result = CliParser.Parse(
        [
            "--list", list,
            $"--dest={dest}",
            "--overwrite", "newer",
            "--dry-run",
            "--atomic",
            "--yes",
            "--verbose",
            "--no-color",
            "--no-pause",
            "--log", log,
        ]);

        Assert.Null(result.Error);
        var options = Assert.IsType<AppOptions>(result.Options);
        Assert.Equal(Path.GetFullPath(list), options.ListPath);
        Assert.True(options.ListPathWasSpecified);
        Assert.Equal(Path.GetFullPath(dest), options.DestinationRoot);
        Assert.Equal(OverwritePolicy.Newer, options.Overwrite);
        Assert.True(options.DryRun);
        Assert.True(options.Atomic);
        Assert.True(options.AssumeYes);
        Assert.True(options.Verbose);
        Assert.True(options.NoColor);
        Assert.True(options.NoPause);
        Assert.False(options.LogDisabled);
        Assert.Equal(Path.GetFullPath(log), options.LogPath);
    }

    [Fact]
    public void Parse_defaults_are_fully_qualified_and_not_explicit()
    {
        var result = CliParser.Parse([]);
        var options = Assert.IsType<AppOptions>(result.Options);

        Assert.True(Path.IsPathFullyQualified(options.ListPath));
        Assert.Equal("file.txt", Path.GetFileName(options.ListPath), ignoreCase: true);
        Assert.False(options.ListPathWasSpecified);
        Assert.Equal(Path.GetFullPath(AppContext.BaseDirectory), options.DestinationRoot);
        Assert.Equal(OverwritePolicy.Always, options.Overwrite);
        Assert.False(options.LogDisabled);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "FileCopier.log"), options.LogPath);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--overwrite", "sometimes")]
    [InlineData("--list")]
    [InlineData("--quiet", "--verbose")]
    [InlineData("--log", "a.log", "--no-log")]
    public void Parse_rejects_invalid_arguments(params string[] args)
    {
        var result = CliParser.Parse(args);
        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void Parse_rejects_file_as_destination()
    {
        using var temp = new TempDir();
        var file = temp.File("not-a-dir.txt");

        var result = CliParser.Parse(["--dest", file]);

        Assert.Null(result.Options);
        Assert.Contains("文件", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_relative_dest_is_resolved()
    {
        var result = CliParser.Parse(["--dest", "some-relative-dir"]);
        var options = Assert.IsType<AppOptions>(result.Options);

        Assert.True(Path.IsPathFullyQualified(options.DestinationRoot));
        Assert.EndsWith("some-relative-dir", options.DestinationRoot, StringComparison.OrdinalIgnoreCase);
    }
}
