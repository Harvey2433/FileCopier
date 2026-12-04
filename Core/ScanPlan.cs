using System.IO.Enumeration;

namespace FileCopier.Core;

/// <summary>目标目录级工作单元；Pass 2 按目录枚举文件并复制，不为每个文件建对象。</summary>
public sealed record DirectoryJob(
    string SourceDirectory,
    string DestinationDirectory,
    bool AllFiles,
    IReadOnlyList<string> Patterns,
    int FileCount,
    long TotalBytes,
    bool IsEmpty);

/// <summary>不同来源目录映射到同一个目标目录；默认中止，避免静默覆盖。</summary>
public sealed record PlanConflict(string DestinationDirectory, string ExistingSource, string IncomingSource);

public sealed class ScanPlan
{
    public ScanPlan(
        IReadOnlyList<DirectoryJob> jobs,
        IReadOnlyList<PlanConflict> conflicts,
        IReadOnlyList<GlobDiagnostic> diagnostics,
        int fileCount,
        int directoryCount,
        long totalBytes,
        int emptyDirectoryCount)
    {
        Jobs = jobs;
        Conflicts = conflicts;
        Diagnostics = diagnostics;
        FileCount = fileCount;
        DirectoryCount = directoryCount;
        TotalBytes = totalBytes;
        EmptyDirectoryCount = emptyDirectoryCount;
    }

    public IReadOnlyList<DirectoryJob> Jobs { get; }

    public IReadOnlyList<PlanConflict> Conflicts { get; }

    public IReadOnlyList<GlobDiagnostic> Diagnostics { get; }

    public int FileCount { get; }

    public int DirectoryCount { get; }

    public long TotalBytes { get; }

    public int EmptyDirectoryCount { get; }

    public bool HasErrors =>
        Conflicts.Count > 0 || Diagnostics.Any(d => d.Severity == GlobSeverity.Error);
}

/// <summary>计划累加器：负责目录级冲突检测、去重和计数，便于独立测试。</summary>
internal sealed class ScanAccumulator
{
    private readonly Dictionary<string, JobBuilder> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GlobDiagnostic> _diagnostics = [];
    private readonly List<PlanConflict> _conflicts = [];

    public void AddDiagnostic(GlobDiagnostic diagnostic) => _diagnostics.Add(diagnostic);

    /// <summary>整个目录都复制（目录遍历或最后一段是 *）。</summary>
    public void AddAllFiles(
        string sourceDirectory,
        string destinationDirectory,
        int fileCount,
        long totalBytes,
        bool isEmpty)
    {
        var job = GetOrCreate(sourceDirectory, destinationDirectory);
        if (job is null)
        {
            return;
        }

        job.AllFiles = true;
        job.Patterns.Clear();
        job.FileCount = fileCount;
        job.TotalBytes = totalBytes;
        job.IsEmpty = isEmpty;
    }

    /// <summary>只复制文件名匹配 pattern 的文件；同一 pattern 重复出现时不再重复计数。</summary>
    public void AddPattern(
        string sourceDirectory,
        string destinationDirectory,
        string pattern,
        int fileCount,
        long totalBytes)
    {
        var job = GetOrCreate(sourceDirectory, destinationDirectory);
        if (job is null || job.AllFiles)
        {
            return;
        }

        if (!job.Patterns.Add(pattern))
        {
            return;
        }

        job.FileCount += fileCount;
        job.TotalBytes += totalBytes;
        job.IsEmpty = false;
    }

    public ScanPlan Build()
    {
        foreach (var job in _jobs.Values)
        {
            if (!job.AllFiles && job.Patterns.Count > 1)
            {
                Recount(job);
            }
        }

        var jobs = _jobs.Values
            .Select(job => new DirectoryJob(
                job.SourceDirectory,
                job.DestinationDirectory,
                job.AllFiles,
                job.AllFiles
                    ? Array.Empty<string>()
                    : job.Patterns.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(),
                job.FileCount,
                job.TotalBytes,
                job.IsEmpty))
            .OrderBy(job => job.SourceDirectory, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ScanPlan(
            jobs,
            _conflicts,
            _diagnostics,
            jobs.Sum(job => job.FileCount),
            jobs.Length,
            jobs.Sum(job => job.TotalBytes),
            jobs.Count(job => job.IsEmpty));
    }

    private JobBuilder? GetOrCreate(string sourceDirectory, string destinationDirectory)
    {
        if (_jobs.TryGetValue(destinationDirectory, out var existing))
        {
            if (!string.Equals(existing.SourceDirectory, sourceDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _conflicts.Add(new PlanConflict(
                    destinationDirectory,
                    existing.SourceDirectory,
                    sourceDirectory));
                return null;
            }

            return existing;
        }

        var job = new JobBuilder(sourceDirectory, destinationDirectory);
        _jobs[destinationDirectory] = job;
        return job;
    }

    private void Recount(JobBuilder job)
    {
        var fileCount = 0;
        long totalBytes = 0;

        foreach (var entry in SafeEnumeration.Entries(job.SourceDirectory, error =>
                 _diagnostics.Add(new GlobDiagnostic(
                     job.SourceDirectory,
                     $"统计目录失败：{error.Message}",
                     GlobSeverity.Warning))))
        {
            if (entry.IsDirectory)
            {
                continue;
            }

            if (!MatchesAny(job.Patterns, entry.Name))
            {
                continue;
            }

            fileCount++;
            totalBytes += entry.Length;
        }

        job.FileCount = fileCount;
        job.TotalBytes = totalBytes;
        job.IsEmpty = fileCount == 0;
    }

    private static bool MatchesAny(HashSet<string> patterns, string name)
    {
        foreach (var pattern in patterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class JobBuilder(string sourceDirectory, string destinationDirectory)
    {
        public string SourceDirectory { get; } = sourceDirectory;

        public string DestinationDirectory { get; } = destinationDirectory;

        public bool AllFiles { get; set; }

        public HashSet<string> Patterns { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int FileCount { get; set; }

        public long TotalBytes { get; set; }

        public bool IsEmpty { get; set; } = true;
    }
}
