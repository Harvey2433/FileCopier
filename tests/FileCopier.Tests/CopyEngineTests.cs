using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class CopyEngineTests
{
    private static readonly CopyExecutionOptions Always = new(OverwritePolicy.Always, Verbose: false, Quiet: true);

    [Fact]
    public void Copies_content_and_timestamp()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "hello");
        var other = temp.File("src/other.txt", "X");
        var timestamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, timestamp);

        var plan = BuildPlan(temp, source, out var destRoot);
        var errors = new ErrorLog(null);

        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);

        var destination = MapFile(destRoot, source);
        Assert.Equal("hello", File.ReadAllText(destination));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(destination));
        Assert.Equal(1, outcome.Copied);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(0, errors.Count);
        Assert.False(File.Exists(MapFile(destRoot, other)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!, ".~fc*"));
    }

    [Fact]
    public void Overwrite_never_keeps_existing_file()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "new");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = MapFile(destRoot, source);
        var engine = new CopyEngine();
        var errors = new ErrorLog(null);

        engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        File.WriteAllText(destination, "existing");

        var outcome = engine.Execute(
            plan,
            destRoot,
            Always with { Overwrite = OverwritePolicy.Never },
            NullProgressSink.Instance,
            errors,
            CancellationToken.None);

        Assert.Equal("existing", File.ReadAllText(destination));
        Assert.Equal(1, outcome.Skipped);
        Assert.Equal(0, outcome.Copied);
    }

    [Fact]
    public void Overwrite_newer_skips_equal_and_replaces_older()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = MapFile(destRoot, source);
        var engine = new CopyEngine();
        var errors = new ErrorLog(null);

        engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        File.WriteAllText(destination, "newer!");
        File.SetLastWriteTimeUtc(destination, DateTime.UtcNow.AddDays(1));

        var skipped = engine.Execute(
            plan,
            destRoot,
            Always with { Overwrite = OverwritePolicy.Newer },
            NullProgressSink.Instance,
            errors,
            CancellationToken.None);

        Assert.Equal("newer!", File.ReadAllText(destination));
        Assert.Equal(1, skipped.Skipped);

        File.SetLastWriteTimeUtc(destination, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var replaced = engine.Execute(
            plan,
            destRoot,
            Always with { Overwrite = OverwritePolicy.Newer },
            NullProgressSink.Instance,
            errors,
            CancellationToken.None);

        Assert.Equal("source", File.ReadAllText(destination));
        Assert.Equal(1, replaced.Copied);
    }

    [Fact]
    public void Overwrite_newer_replaces_when_size_differs_even_if_time_is_newer()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = MapFile(destRoot, source);
        var engine = new CopyEngine();
        var errors = new ErrorLog(null);

        engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        File.WriteAllText(destination, "much-longer-content");
        File.SetLastWriteTimeUtc(destination, DateTime.UtcNow.AddDays(1));

        var outcome = engine.Execute(
            plan,
            destRoot,
            Always with { Overwrite = OverwritePolicy.Newer },
            NullProgressSink.Instance,
            errors,
            CancellationToken.None);

        Assert.Equal("source", File.ReadAllText(destination));
        Assert.Equal(1, outcome.Copied);
    }

    [Fact]
    public void Readonly_destination_is_replaced()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = MapFile(destRoot, source);
        var engine = new CopyEngine();
        var errors = new ErrorLog(null);

        engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        File.SetAttributes(destination, File.GetAttributes(destination) | FileAttributes.ReadOnly);

        var outcome = engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);

        Assert.Equal(1, outcome.Copied);
        Assert.Equal(0, outcome.Failed);
        Assert.False((File.GetAttributes(destination) & FileAttributes.ReadOnly) != 0);
    }

    [Fact]
    public void Readonly_source_can_be_copied_and_recopied()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = MapFile(destRoot, source);
        var engine = new CopyEngine();
        var errors = new ErrorLog(null);

        var first = engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        Assert.Equal(1, first.Copied);
        Assert.Equal(0, first.Failed);
        Assert.Equal("source", File.ReadAllText(destination));
        Assert.True((File.GetAttributes(destination) & FileAttributes.ReadOnly) != 0);

        var second = engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        Assert.Equal(1, second.Copied);
        Assert.Equal(0, second.Failed);
        Assert.Equal("source", File.ReadAllText(destination));
    }

    [Fact]
    public void Failure_of_one_file_does_not_stop_the_batch()
    {
        using var temp = new TempDir();
        var root = temp.Dir("src");
        temp.File("src/a.txt", "A");
        temp.File("src/good.txt", "G");
        var destRoot = Path.Combine(temp.Path, "out");
        var mapper = new DestinationMapper(destRoot);
        var plan = ScanPlanner.Build([new SourceEntry(root, root)], mapper);

        Assert.True(mapper.TryMap(root, out var mappedDir, out var error), error);
        Directory.CreateDirectory(Path.Combine(mappedDir, "a.txt"));

        var errors = new ErrorLog(null);
        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);

        Assert.Equal(1, outcome.Failed);
        Assert.Equal(1, outcome.Copied);
        Assert.True(File.Exists(Path.Combine(mappedDir, "good.txt")));
        Assert.Single(errors.Items);
        Assert.Empty(Directory.GetFiles(destRoot, ".~fc*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Pre_canceled_token_stops_execution()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "S");
        var plan = BuildPlan(temp, source, out var destRoot);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => new CopyEngine().Execute(
            plan,
            destRoot,
            Always,
            NullProgressSink.Instance,
            new ErrorLog(null),
            cancellation.Token));
    }

    [Fact]
    public void Empty_source_directories_are_created()
    {
        using var temp = new TempDir();
        var root = temp.Dir("src");
        temp.Dir("src/empty");
        temp.File("src/a.txt", "A");
        var plan = BuildPlan(temp, root, out var destRoot);

        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, NullProgressSink.Instance, new ErrorLog(null), CancellationToken.None);

        var mapper = new DestinationMapper(destRoot);
        Assert.True(mapper.TryMap(Path.Combine(root, "empty"), out var emptyDestination, out var error), error);
        Assert.True(Directory.Exists(emptyDestination));
        Assert.Equal(1, outcome.EmptyDirectoriesCreated);
        Assert.Equal(1, outcome.Copied);
    }

    [Fact]
    public void Large_file_reports_progress_and_copies_completely()
    {
        using var temp = new TempDir();
        var size = 12 * 1024 * 1024;
        var source = Path.Combine(temp.Path, "src", "large.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, new byte[size]);

        var plan = BuildPlan(temp, source, out var destRoot);
        var progress = new RecordingProgressSink();

        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, progress, new ErrorLog(null), CancellationToken.None);

        var destination = MapFile(destRoot, source);
        Assert.Equal(size, new FileInfo(destination).Length);
        Assert.Equal(1, outcome.Copied);
        Assert.Contains(progress.Snapshots, snapshot => snapshot.BytesCopied > 0);
        Assert.Single(progress.StartedFiles);
        Assert.Equal(1, progress.CompletedFiles);
        Assert.Equal(size, outcome.BytesCopied);
    }

    [Fact]
    public void Native_copy_reports_bytes_and_writes_the_file()
    {
        using var temp = new TempDir();
        var size = 12 * 1024 * 1024;
        var source = Path.Combine(temp.Path, "native-source.bin");
        var destination = Path.Combine(temp.Path, "native-destination.bin");
        File.WriteAllBytes(source, new byte[size]);

        long last = 0;
        var callbacks = 0;
        var copied = NativeCopy.CopyFileWithProgress(
            source,
            destination,
            value =>
            {
                last = value;
                callbacks++;
            },
            CancellationToken.None);

        Assert.Equal(size, copied);
        Assert.Equal(size, new FileInfo(destination).Length);
        Assert.True(last > 0);
        Assert.True(callbacks >= 2);
    }

    private static ScanPlan BuildPlan(TempDir temp, string source, out string destRoot)
    {
        destRoot = Path.Combine(temp.Path, "out");
        var mapper = new DestinationMapper(destRoot);
        return ScanPlanner.Build([new SourceEntry(source, source)], mapper);
    }

    private static string MapFile(string destRoot, string source)
    {
        var mapper = new DestinationMapper(destRoot);
        Assert.True(mapper.TryMap(source, out var destination, out var error), error);
        return destination;
    }

    private sealed class RecordingProgressSink : IProgressSink
    {
        public List<CopySnapshot> Snapshots { get; } = [];

        public List<string> StartedFiles { get; } = [];

        public int CompletedFiles { get; private set; }

        public void Report(CopySnapshot snapshot)
        {
            lock (Snapshots)
            {
                Snapshots.Add(snapshot);
            }
        }

        public void FileStarted(string source, long size, long bytesCompleted)
        {
            lock (StartedFiles)
            {
                StartedFiles.Add(source);
            }
        }

        public void FileCompleted()
        {
            lock (StartedFiles)
            {
                CompletedFiles++;
            }
        }

        public void Complete(CopySnapshot snapshot) => Report(snapshot);
    }
}
