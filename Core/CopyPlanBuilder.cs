namespace FileCopier.Core;

/// <summary>
/// 把清单条目展开成一份不可变的复制计划：
///   - 每个文件/目录只出现一次；
///   - 不同来源映射到同一目标时记录冲突；
///   - 源目录位于目标目录内、或目标目录位于源目录内时跳过目标子树；
///   - 跳过重解析点目录，避免 junction/symlink 循环。
/// </summary>
public static class CopyPlanBuilder
{
    public static CopyPlan Build(
        IEnumerable<SourceEntry> entries,
        DestinationMapper mapper,
        bool skipReparsePoints = true)
    {
        var accumulator = new CopyPlanAccumulator();
        var diagnostics = new List<GlobDiagnostic>();
        var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnedReparse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var result = GlobExpander.Expand(entry.FullPath, mapper.Root, skipReparsePoints);
            diagnostics.AddRange(result.Diagnostics);

            foreach (var match in result.Matches)
            {
                if (PathUtil.IsUnderOrEqual(match, mapper.Root))
                {
                    diagnostics.Add(new GlobDiagnostic(
                        match,
                        "位于目标目录内，已跳过。",
                        GlobSeverity.Warning));
                    continue;
                }

                AddMatch(match, mapper, accumulator, diagnostics, walked, warnedReparse, skipReparsePoints);
            }
        }

        return accumulator.Build(diagnostics);
    }

    private static void AddMatch(
        string path,
        DestinationMapper mapper,
        CopyPlanAccumulator accumulator,
        List<GlobDiagnostic> diagnostics,
        HashSet<string> walked,
        HashSet<string> warnedReparse,
        bool skipReparsePoints)
    {
        var attributes = TryGetAttributes(path);
        if (attributes is null)
        {
            diagnostics.Add(new GlobDiagnostic(path, "无法读取文件或目录属性。", GlobSeverity.Error));
            return;
        }

        if ((attributes.Value & FileAttributes.Directory) == 0)
        {
            AddFile(path, mapper, accumulator, diagnostics);
            return;
        }

        if (skipReparsePoints && (attributes.Value & FileAttributes.ReparsePoint) != 0)
        {
            if (warnedReparse.Add(path))
            {
                diagnostics.Add(new GlobDiagnostic(path, "跳过重解析点目录。", GlobSeverity.Warning));
            }

            return;
        }

        if (!mapper.TryMap(path, out var destination, out var error))
        {
            diagnostics.Add(new GlobDiagnostic(path, error ?? "目标映射失败。", GlobSeverity.Error));
            return;
        }

        accumulator.AddDirectory(path, destination, isEmpty: false);
        WalkDirectory(path, destination, mapper, accumulator, diagnostics, walked, warnedReparse, skipReparsePoints);
    }

    private static void WalkDirectory(
        string rootSource,
        string rootDestination,
        DestinationMapper mapper,
        CopyPlanAccumulator accumulator,
        List<GlobDiagnostic> diagnostics,
        HashSet<string> walked,
        HashSet<string> warnedReparse,
        bool skipReparsePoints)
    {
        var stack = new Stack<(string Source, string Destination)>();
        stack.Push((rootSource, rootDestination));

        while (stack.Count > 0)
        {
            var (sourceDirectory, destinationDirectory) = stack.Pop();
            if (!walked.Add(sourceDirectory))
            {
                continue;
            }

            var childCount = 0;
            var enumerationFailed = false;

            foreach (var child in SafeEnumeration.Entries(sourceDirectory, error =>
            {
                enumerationFailed = true;
                diagnostics.Add(new GlobDiagnostic(
                    sourceDirectory,
                    $"枚举目录失败：{error.Message}",
                    GlobSeverity.Warning));
            }))
            {
                childCount++;

                if (PathUtil.IsUnderOrEqual(child, mapper.Root))
                {
                    continue;
                }

                var attributes = TryGetAttributes(child);
                if (attributes is null)
                {
                    diagnostics.Add(new GlobDiagnostic(child, "无法读取属性，已跳过。", GlobSeverity.Warning));
                    continue;
                }

                if ((attributes.Value & FileAttributes.Directory) != 0)
                {
                    if (skipReparsePoints && (attributes.Value & FileAttributes.ReparsePoint) != 0)
                    {
                        if (warnedReparse.Add(child))
                        {
                            diagnostics.Add(new GlobDiagnostic(child, "跳过重解析点目录。", GlobSeverity.Warning));
                        }

                        continue;
                    }

                    if (!mapper.TryMap(child, out var childDestination, out var error))
                    {
                        diagnostics.Add(new GlobDiagnostic(child, error ?? "目标映射失败。", GlobSeverity.Error));
                        continue;
                    }

                    accumulator.AddDirectory(child, childDestination, isEmpty: false);
                    stack.Push((child, childDestination));
                }
                else
                {
                    AddFile(child, mapper, accumulator, diagnostics);
                }
            }

            if (enumerationFailed)
            {
                continue;
            }

            if (childCount == 0)
            {
                accumulator.MarkDirectoryEmpty(destinationDirectory);
            }
            else
            {
                accumulator.MarkDirectoryNonEmpty(destinationDirectory);
            }
        }
    }

    private static void AddFile(
        string source,
        DestinationMapper mapper,
        CopyPlanAccumulator accumulator,
        List<GlobDiagnostic> diagnostics)
    {
        if (!mapper.TryMap(source, out var destination, out var error))
        {
            diagnostics.Add(new GlobDiagnostic(source, error ?? "目标映射失败。", GlobSeverity.Error));
            return;
        }

        long length;
        DateTime lastWriteTimeUtc;
        try
        {
            var info = new FileInfo(source);
            if (!info.Exists)
            {
                diagnostics.Add(new GlobDiagnostic(source, "文件已不存在。", GlobSeverity.Error));
                return;
            }

            length = info.Length;
            lastWriteTimeUtc = info.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            diagnostics.Add(new GlobDiagnostic(source, $"读取文件信息失败：{ex.Message}", GlobSeverity.Error));
            return;
        }

        accumulator.AddFile(source, destination, length, lastWriteTimeUtc);
    }

    private static FileAttributes? TryGetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
