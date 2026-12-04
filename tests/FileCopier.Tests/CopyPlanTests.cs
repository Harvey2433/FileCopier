using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class CopyPlanTests
{
    [Fact]
    public void Accumulator_detects_cross_source_collision()
    {
        var accumulator = new CopyPlanAccumulator();
        var now = DateTime.UtcNow;

        accumulator.AddFile(@"C:\a\x.txt", @"C:\dest\x.txt", 1, now);
        accumulator.AddFile(@"D:\a\x.txt", @"C:\dest\x.txt", 2, now);

        var plan = accumulator.Build(Array.Empty<GlobDiagnostic>());

        Assert.Single(plan.Conflicts);
        Assert.Equal(1, plan.FileCount);
        Assert.Equal(@"C:\a\x.txt", plan.Conflicts[0].ExistingSource);
        Assert.Equal(@"D:\a\x.txt", plan.Conflicts[0].IncomingSource);
    }

    [Fact]
    public void Accumulator_detects_file_directory_collision()
    {
        var accumulator = new CopyPlanAccumulator();

        accumulator.AddDirectory(@"C:\a", @"C:\dest\node", isEmpty: false);
        accumulator.AddFile(@"D:\a\x.txt", @"C:\dest\node", 1, DateTime.UtcNow);

        var plan = accumulator.Build(Array.Empty<GlobDiagnostic>());

        Assert.Single(plan.Conflicts);
        Assert.Equal(1, plan.DirectoryCount);
        Assert.Equal(0, plan.FileCount);
    }

    [Fact]
    public void Accumulator_dedupes_same_source()
    {
        var accumulator = new CopyPlanAccumulator();
        var now = DateTime.UtcNow;

        accumulator.AddFile(@"C:\a\x.txt", @"C:\dest\x.txt", 1, now);
        accumulator.AddFile(@"C:\a\x.txt", @"C:\dest\x.txt", 1, now);

        var plan = accumulator.Build(Array.Empty<GlobDiagnostic>());

        Assert.Empty(plan.Conflicts);
        Assert.Equal(1, plan.FileCount);
    }

    [Fact]
    public void Accumulator_tracks_empty_directories()
    {
        var accumulator = new CopyPlanAccumulator();

        accumulator.AddDirectory(@"C:\a\empty", @"C:\dest\empty", isEmpty: false);
        accumulator.MarkDirectoryEmpty(@"C:\dest\empty");

        var plan = accumulator.Build(Array.Empty<GlobDiagnostic>());

        Assert.Equal(1, plan.EmptyDirectoryCount);
    }

    [Fact]
    public void Build_plans_each_file_exactly_once()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        temp.File("root/b.log", "BB");
        temp.File("root/sub/c.txt", "CCC");
        temp.File("root/sub/deep/d.txt", "DDDD");
        temp.Dir("root/empty");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));

        var plan = CopyPlanBuilder.Build([new SourceEntry(root, root)], mapper);

        Assert.False(plan.HasErrors);
        Assert.Equal(4, plan.FileCount);
        Assert.Equal(4, plan.DirectoryCount);
        Assert.Equal(1, plan.EmptyDirectoryCount);
        Assert.Equal(10, plan.TotalBytes);
        Assert.Equal(plan.FileCount, plan.Items.Count(i => i.Kind == PlanItemKind.File));
        Assert.All(plan.Items, item => Assert.StartsWith(mapper.Root, item.Destination, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Overlapping_entries_do_not_duplicate_files()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        temp.File("root/sub/c.txt", "C");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));
        var sub = Path.Combine(root, "sub");

        var plan = CopyPlanBuilder.Build(
            [new SourceEntry(root, root), new SourceEntry(sub, sub)],
            mapper);

        Assert.Equal(2, plan.FileCount);
        Assert.Empty(plan.Conflicts);
    }

    [Fact]
    public void File_wildcard_plans_only_matching_files()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        temp.File("root/b.log", "B");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));
        var pattern = Path.Combine(root, "*.txt");

        var plan = CopyPlanBuilder.Build([new SourceEntry(pattern, pattern)], mapper);

        Assert.Equal(1, plan.FileCount);
        Assert.Equal(0, plan.DirectoryCount);
        Assert.Empty(plan.Conflicts);
    }

    [Fact]
    public void Zero_match_is_reported_and_plans_nothing()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));
        var pattern = Path.Combine(root, "*.nomatch");

        var plan = CopyPlanBuilder.Build([new SourceEntry(pattern, pattern)], mapper);

        Assert.Equal(0, plan.FileCount);
        Assert.True(plan.HasErrors);
    }

    [Fact]
    public void Destination_subtree_is_never_planned()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        temp.File("root/sub/c.txt", "C");
        var destination = Path.Combine(root, "out");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "leftover.txt"), "X");
        var mapper = new DestinationMapper(destination);

        var plan = CopyPlanBuilder.Build([new SourceEntry(root, root)], mapper);

        Assert.Equal(2, plan.FileCount);
        Assert.DoesNotContain(plan.Items, item =>
            item.Source.Contains(Path.Combine(root, "out"), StringComparison.OrdinalIgnoreCase));
    }
}

