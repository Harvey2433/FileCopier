namespace FileCopier.Core;

public enum PlanItemKind
{
    Directory,
    File,
}

public sealed record PlanItem(
    string Source,
    string Destination,
    PlanItemKind Kind,
    long Length,
    DateTime LastWriteTimeUtc,
    bool IsEmptyDirectory);

/// <summary>两个不同来源映射到同一个目标；默认中止，避免静默覆盖。</summary>
public sealed record PlanConflict(string Destination, string ExistingSource, string IncomingSource);

public sealed class CopyPlan
{
    public CopyPlan(
        IReadOnlyList<PlanItem> items,
        IReadOnlyList<PlanConflict> conflicts,
        IReadOnlyList<GlobDiagnostic> diagnostics,
        int fileCount,
        int directoryCount,
        long totalBytes,
        int emptyDirectoryCount)
    {
        Items = items;
        Conflicts = conflicts;
        Diagnostics = diagnostics;
        FileCount = fileCount;
        DirectoryCount = directoryCount;
        TotalBytes = totalBytes;
        EmptyDirectoryCount = emptyDirectoryCount;
    }

    public IReadOnlyList<PlanItem> Items { get; }

    public IReadOnlyList<PlanConflict> Conflicts { get; }

    public IReadOnlyList<GlobDiagnostic> Diagnostics { get; }

    public int FileCount { get; }

    public int DirectoryCount { get; }

    public long TotalBytes { get; }

    public int EmptyDirectoryCount { get; }

    public bool HasErrors =>
        Conflicts.Count > 0 || Diagnostics.Any(d => d.Severity == GlobSeverity.Error);
}

/// <summary>内部累加器：负责去重与冲突检测，便于独立测试。</summary>
internal sealed class CopyPlanAccumulator
{
    private readonly Dictionary<string, DirectoryNode> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FileNode> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PlanConflict> _conflicts = [];

    public void AddDirectory(string source, string destination, bool isEmpty)
    {
        if (_files.TryGetValue(destination, out var file))
        {
            _conflicts.Add(new PlanConflict(destination, file.Source, source));
            return;
        }

        if (_directories.TryGetValue(destination, out var existing))
        {
            if (!string.Equals(existing.Source, source, StringComparison.OrdinalIgnoreCase))
            {
                _conflicts.Add(new PlanConflict(destination, existing.Source, source));
            }

            return;
        }

        _directories[destination] = new DirectoryNode(source, destination)
        {
            IsEmpty = isEmpty,
        };
    }

    public void AddFile(string source, string destination, long length, DateTime lastWriteTimeUtc)
    {
        if (_directories.TryGetValue(destination, out var directory))
        {
            _conflicts.Add(new PlanConflict(destination, directory.Source, source));
            return;
        }

        if (_files.TryGetValue(destination, out var existing))
        {
            if (!string.Equals(existing.Source, source, StringComparison.OrdinalIgnoreCase))
            {
                _conflicts.Add(new PlanConflict(destination, existing.Source, source));
            }

            return;
        }

        _files[destination] = new FileNode(source, destination, length, lastWriteTimeUtc);
    }

    public void MarkDirectoryEmpty(string destination)
    {
        if (_directories.TryGetValue(destination, out var node))
        {
            node.IsEmpty = true;
        }
    }

    public void MarkDirectoryNonEmpty(string destination)
    {
        if (_directories.TryGetValue(destination, out var node))
        {
            node.IsEmpty = false;
        }
    }

    public CopyPlan Build(IReadOnlyList<GlobDiagnostic> diagnostics)
    {
        var items = new List<PlanItem>(_directories.Count + _files.Count);

        foreach (var directory in _directories.Values
                     .OrderBy(d => d.Destination.Length)
                     .ThenBy(d => d.Destination, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new PlanItem(
                directory.Source,
                directory.Destination,
                PlanItemKind.Directory,
                0,
                default,
                directory.IsEmpty));
        }

        foreach (var file in _files.Values.OrderBy(f => f.Destination, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new PlanItem(
                file.Source,
                file.Destination,
                PlanItemKind.File,
                file.Length,
                file.LastWriteTimeUtc,
                false));
        }

        return new CopyPlan(
            items,
            _conflicts,
            diagnostics,
            _files.Count,
            _directories.Count,
            _files.Values.Sum(f => f.Length),
            _directories.Values.Count(d => d.IsEmpty));
    }

    private sealed class DirectoryNode(string source, string destination)
    {
        public string Source { get; } = source;

        public string Destination { get; } = destination;

        public bool IsEmpty { get; set; }
    }

    private sealed record FileNode(string Source, string Destination, long Length, DateTime LastWriteTimeUtc);
}
