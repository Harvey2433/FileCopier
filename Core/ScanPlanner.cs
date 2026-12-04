namespace FileCopier.Core;

/// <summary>
/// 两遍流式计划：
///   Pass 1 只保留“目录工作单元 + 计数 + 目标目录冲突”，不保存每个文件；
///   Pass 2 由 CopyEngine 重新枚举目录并复制。
/// </summary>
public static class ScanPlanner
{
    public static ScanPlan Build(
        IEnumerable<SourceEntry> entries,
        DestinationMapper mapper,
        bool skipReparsePoints = true)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(mapper);

        var accumulator = new ScanAccumulator();
        var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnedReparse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var diagnostics = new List<GlobDiagnostic>();
            var groups = new Dictionary<string, PatternGroup>(StringComparer.OrdinalIgnoreCase);
            var lastSegment = PathUtil.GetLastSegment(entry.FullPath);
            var any = false;

            foreach (var match in GlobExpander.Enumerate(entry.FullPath, mapper.Root, diagnostics, skipReparsePoints))
            {
                any = true;

                if (match.IsDirectory)
                {
                    AddDirectoryTree(
                        match.Path,
                        mapper,
                        accumulator,
                        diagnostics,
                        walked,
                        warnedReparse,
                        skipReparsePoints);
                    continue;
                }

                if (PathUtil.IsUnderOrEqualNormalized(match.Path, mapper.Root))
                {
                    continue;
                }

                if (!mapper.TryMapFullPath(match.Path, out var destination, out var mapError))
                {
                    diagnostics.Add(new GlobDiagnostic(
                        match.Path,
                        mapError ?? "目标映射失败。",
                        GlobSeverity.Error));
                    continue;
                }

                var sourceDirectory = Path.GetDirectoryName(match.Path);
                var destinationDirectory = Path.GetDirectoryName(destination);
                if (string.IsNullOrEmpty(sourceDirectory) || string.IsNullOrEmpty(destinationDirectory))
                {
                    diagnostics.Add(new GlobDiagnostic(match.Path, "无法确定文件所在目录。", GlobSeverity.Error));
                    continue;
                }

                var pattern = string.IsNullOrEmpty(lastSegment) || lastSegment == "**"
                    ? Path.GetFileName(match.Path)
                    : lastSegment;

                var key = string.Concat(destinationDirectory, "\0", sourceDirectory, "\0", pattern);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = new PatternGroup(sourceDirectory, destinationDirectory, pattern);
                    groups[key] = group;
                }

                group.FileCount++;
                group.TotalBytes += match.Length;
            }

            foreach (var diagnostic in diagnostics)
            {
                accumulator.AddDiagnostic(diagnostic);
            }

            if (!any && !diagnostics.Any(d => d.Severity == GlobSeverity.Error))
            {
                accumulator.AddDiagnostic(new GlobDiagnostic(
                    entry.FullPath,
                    "没有匹配到任何项（不会回退复制父目录）。",
                    GlobSeverity.Error));
            }

            foreach (var group in groups.Values)
            {
                if (group.Pattern == "*")
                {
                    accumulator.AddAllFiles(
                        group.SourceDirectory,
                        group.DestinationDirectory,
                        group.FileCount,
                        group.TotalBytes,
                        isEmpty: false);
                }
                else
                {
                    accumulator.AddPattern(
                        group.SourceDirectory,
                        group.DestinationDirectory,
                        group.Pattern,
                        group.FileCount,
                        group.TotalBytes);
                }
            }
        }

        return accumulator.Build();
    }

    private static void AddDirectoryTree(
        string sourceRoot,
        DestinationMapper mapper,
        ScanAccumulator accumulator,
        List<GlobDiagnostic> diagnostics,
        HashSet<string> walked,
        HashSet<string> warnedReparse,
        bool skipReparsePoints)
    {
        if (PathUtil.IsUnderOrEqualNormalized(sourceRoot, mapper.Root))
        {
            diagnostics.Add(new GlobDiagnostic(sourceRoot, "位于目标目录内，已跳过。", GlobSeverity.Warning));
            return;
        }

        if (!mapper.TryMapFullPath(sourceRoot, out var destinationRoot, out var mapError))
        {
            diagnostics.Add(new GlobDiagnostic(sourceRoot, mapError ?? "目标映射失败。", GlobSeverity.Error));
            return;
        }

        var stack = new Stack<(string Source, string Destination)>();
        stack.Push((sourceRoot, destinationRoot));

        while (stack.Count > 0)
        {
            var (sourceDirectory, destinationDirectory) = stack.Pop();
            if (!walked.Add(sourceDirectory))
            {
                continue;
            }

            var fileCount = 0;
            long totalBytes = 0;
            var childCount = 0;
            var enumerationFailed = false;

            foreach (var entry in SafeEnumeration.Entries(sourceDirectory, error =>
                     {
                         enumerationFailed = true;
                         diagnostics.Add(new GlobDiagnostic(
                             sourceDirectory,
                             $"枚举目录失败：{error.Message}",
                             GlobSeverity.Error));
                     }))
            {
                childCount++;

                if (PathUtil.IsUnderOrEqualNormalized(entry.FullPath, mapper.Root))
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    if (skipReparsePoints && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (warnedReparse.Add(entry.FullPath))
                        {
                            diagnostics.Add(new GlobDiagnostic(
                                entry.FullPath,
                                "跳过重解析点目录。",
                                GlobSeverity.Warning));
                        }

                        continue;
                    }

                    if (!mapper.TryMapFullPath(entry.FullPath, out var childDestination, out var childError))
                    {
                        diagnostics.Add(new GlobDiagnostic(
                            entry.FullPath,
                            childError ?? "目标映射失败。",
                            GlobSeverity.Error));
                        continue;
                    }

                    stack.Push((entry.FullPath, childDestination));
                }
                else
                {
                    fileCount++;
                    totalBytes += entry.Length;
                }
            }

            accumulator.AddAllFiles(
                sourceDirectory,
                destinationDirectory,
                fileCount,
                totalBytes,
                isEmpty: !enumerationFailed && childCount == 0);
        }
    }

    private sealed class PatternGroup(string sourceDirectory, string destinationDirectory, string pattern)
    {
        public string SourceDirectory { get; } = sourceDirectory;

        public string DestinationDirectory { get; } = destinationDirectory;

        public string Pattern { get; } = pattern;

        public int FileCount { get; set; }

        public long TotalBytes { get; set; }
    }
}
