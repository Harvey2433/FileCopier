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
        var timestamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, timestamp);

        var plan = BuildPlan(temp, source, out var destRoot);
        var errors = new ErrorLog(null);

        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);

        var destination = plan.Items.Single(i => i.Kind == PlanItemKind.File).Destination;
        Assert.Equal("hello", File.ReadAllText(destination));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(destination));
        Assert.Equal(1, outcome.Copied);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(0, errors.Count);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!, ".~fc*"));
    }

    [Fact]
    public void Overwrite_never_keeps_existing_file()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "new");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = plan.Items.Single(i => i.Kind == PlanItemKind.File).Destination;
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
    public void Overwrite_newer_skips_newer_destination_and_replaces_older()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = plan.Items.Single(i => i.Kind == PlanItemKind.File).Destination;
        var engine = new CopyEngine();
        var errors = new ErrorLog(null);

        engine.Execute(plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);
        File.WriteAllText(destination, "newer");
        File.SetLastWriteTimeUtc(destination, DateTime.UtcNow.AddDays(1));

        var skipped = engine.Execute(
            plan,
            destRoot,
            Always with { Overwrite = OverwritePolicy.Newer },
            NullProgressSink.Instance,
            errors,
            CancellationToken.None);

        Assert.Equal("newer", File.ReadAllText(destination));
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
    public void Readonly_destination_is_replaced()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = plan.Items.Single(i => i.Kind == PlanItemKind.File).Destination;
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
    public void Failure_of_one_file_does_not_stop_the_batch()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "S");
        var destRoot = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(destRoot);
        var blocked = Path.Combine(destRoot, "blocked");
        Directory.CreateDirectory(blocked);
        var good = Path.Combine(destRoot, "good.txt");

        var accumulator = new CopyPlanAccumulator();
        accumulator.AddFile(source, blocked, 1, DateTime.UtcNow);
        accumulator.AddFile(source, good, 1, DateTime.UtcNow);
        var plan = accumulator.Build(Array.Empty<GlobDiagnostic>());

        var errors = new ErrorLog(null);
        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, NullProgressSink.Instance, errors, CancellationToken.None);

        Assert.Equal(1, outcome.Failed);
        Assert.Equal(1, outcome.Copied);
        Assert.True(File.Exists(good));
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
    public void Readonly_source_can_be_copied_and_recopied()
    {
        using var temp = new TempDir();
        var source = temp.File("src/a.txt", "source");
        File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
        var plan = BuildPlan(temp, source, out var destRoot);
        var destination = plan.Items.Single(i => i.Kind == PlanItemKind.File).Destination;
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
    public void Empty_source_directories_are_created()
    {
        using var temp = new TempDir();
        var root = temp.Dir("src");
        temp.Dir("src/empty");
        temp.File("src/a.txt", "A");
        var plan = BuildPlan(temp, root, out var destRoot);

        var outcome = new CopyEngine().Execute(
            plan, destRoot, Always, NullProgressSink.Instance, new ErrorLog(null), CancellationToken.None);

        var emptyDestination = plan.Items.Single(i => i.Kind == PlanItemKind.Directory && i.IsEmptyDirectory).Destination;
        Assert.True(Directory.Exists(emptyDestination));
        Assert.Equal(1, outcome.EmptyDirectoriesCreated);
        Assert.Equal(1, outcome.Copied);
    }

    private static CopyPlan BuildPlan(TempDir temp, string source, out string destRoot)
    {
        destRoot = Path.Combine(temp.Path, "out");
        var mapper = new DestinationMapper(destRoot);
        return CopyPlanBuilder.Build([new SourceEntry(source, source)], mapper);
    }
}
