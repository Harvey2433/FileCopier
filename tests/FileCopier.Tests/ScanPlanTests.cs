using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class ScanPlanTests
{
    [Fact]
    public void Scans_each_file_exactly_once()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        temp.File("root/b.log", "BB");
        temp.File("root/sub/c.txt", "CCC");
        temp.File("root/sub/deep/d.txt", "DDDD");
        temp.Dir("root/empty");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));

        var plan = ScanPlanner.Build([new SourceEntry(root, root)], mapper);

        Assert.False(plan.HasErrors);
        Assert.Equal(4, plan.FileCount);
        Assert.Equal(4, plan.DirectoryCount);
        Assert.Equal(1, plan.EmptyDirectoryCount);
        Assert.Equal(10, plan.TotalBytes);
        Assert.Equal(4, plan.Jobs.Sum(job => job.FileCount));
        Assert.All(plan.Jobs, job =>
            Assert.StartsWith(mapper.Root, job.DestinationDirectory, StringComparison.OrdinalIgnoreCase));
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

        var plan = ScanPlanner.Build(
            [new SourceEntry(root, root), new SourceEntry(sub, sub)],
            mapper);

        Assert.Equal(2, plan.FileCount);
        Assert.Empty(plan.Conflicts);
    }

    [Fact]
    public void Wildcard_file_pattern_becomes_a_directory_job()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        temp.File("root/b.log", "B");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));
        var pattern = Path.Combine(root, "*.txt");

        var plan = ScanPlanner.Build([new SourceEntry(pattern, pattern)], mapper);

        var job = Assert.Single(plan.Jobs);
        Assert.False(job.AllFiles);
        Assert.Equal(["*.txt"], job.Patterns);
        Assert.Equal(1, job.FileCount);
        Assert.Equal(1, plan.FileCount);
    }

    [Fact]
    public void Zero_match_is_reported_and_plans_nothing()
    {
        using var temp = new TempDir();
        var root = temp.Dir("root");
        temp.File("root/a.txt", "A");
        var mapper = new DestinationMapper(Path.Combine(temp.Path, "out"));
        var pattern = Path.Combine(root, "*.nomatch");

        var plan = ScanPlanner.Build([new SourceEntry(pattern, pattern)], mapper);

        Assert.Empty(plan.Jobs);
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

        var plan = ScanPlanner.Build([new SourceEntry(root, root)], mapper);

        Assert.Equal(2, plan.FileCount);
        Assert.DoesNotContain(plan.Jobs, job =>
            job.SourceDirectory.Contains(Path.Combine(root, "out"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Directory_level_conflict_is_detected()
    {
        var accumulator = new ScanAccumulator();
        accumulator.AddAllFiles(@"C:\a", @"C:\dest", 1, 1, isEmpty: false);
        accumulator.AddAllFiles(@"D:\a", @"C:\dest", 1, 1, isEmpty: false);

        var plan = accumulator.Build();

        Assert.Single(plan.Conflicts);
        Assert.Single(plan.Jobs);
        Assert.Equal(@"C:\a", plan.Conflicts[0].ExistingSource);
        Assert.Equal(@"D:\a", plan.Conflicts[0].IncomingSource);
    }

    [Fact]
    public void Pattern_merge_recounts_the_union()
    {
        using var temp = new TempDir();
        var source = temp.Dir("src");
        temp.File("src/a.txt", "A");
        temp.File("src/b.log", "BB");
        var accumulator = new ScanAccumulator();
        accumulator.AddPattern(source, @"C:\dest", "*.txt", 1, 1);
        accumulator.AddPattern(source, @"C:\dest", "*.log", 1, 2);

        var job = Assert.Single(accumulator.Build().Jobs);

        Assert.Equal(2, job.FileCount);
        Assert.Equal(3, job.TotalBytes);
        Assert.Equal(2, job.Patterns.Count);
    }

    [Fact]
    public void Duplicate_pattern_does_not_double_count()
    {
        using var temp = new TempDir();
        var source = temp.Dir("src");
        temp.File("src/a.txt", "A");
        var accumulator = new ScanAccumulator();
        accumulator.AddPattern(source, @"C:\dest", "*.txt", 1, 1);
        accumulator.AddPattern(source, @"C:\dest", "*.txt", 1, 1);

        var job = Assert.Single(accumulator.Build().Jobs);

        Assert.Equal(1, job.FileCount);
    }
}
