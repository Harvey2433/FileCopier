using System.IO.Enumeration;

namespace FileCopier.Core;

public enum GlobSeverity
{
    Warning,
    Error,
}

public sealed record GlobDiagnostic(string Pattern, string Message, GlobSeverity Severity);

/// <summary>一次匹配结果；文件条目携带枚举时已拿到的元数据，避免再次 stat。</summary>
public sealed record GlobMatch(
    string Path,
    bool IsDirectory,
    FileAttributes Attributes,
    long Length,
    DateTime LastWriteTimeUtc);

public sealed record GlobResult(IReadOnlyList<GlobMatch> Matches, IReadOnlyList<GlobDiagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.Severity == GlobSeverity.Error);
}

/// <summary>
/// 按路径段流式展开通配符：
///   * 和 ? 只匹配单个路径段；
///   单独的 ** 段匹配零层或任意层目录；
///   支持中间段通配符（C:\Users\*\Desktop\*.txt）；
///   不做任何“匹配失败就复制基础目录”的兜底；
///   跳过重解析点目录、忽略不可访问目录。
/// </summary>
public static class GlobExpander
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>
    /// 流式枚举，调用方逐项消费；不会把百万条匹配全部放进内存。
    /// 诊断（含无法访问/重解析点）追加到 diagnostics；0 匹配由调用方报告。
    /// </summary>
    public static IEnumerable<GlobMatch> Enumerate(
        string pattern,
        string? excludedRoot,
        List<GlobDiagnostic> diagnostics,
        bool skipReparsePoints = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(diagnostics);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(pattern);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            diagnostics.Add(Error(pattern, $"路径无效：{ex.Message}"));
            yield break;
        }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            diagnostics.Add(Error(pattern, "无法确定路径根目录。"));
            yield break;
        }

        var normalizedRoot = PathUtil.WithTrailingSeparator(root);
        var remainder = fullPath[root.Length..].TrimStart(Separators);
        var segments = remainder.Length == 0
            ? Array.Empty<string>()
            : remainder.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

        string? excluded = null;
        if (!string.IsNullOrWhiteSpace(excludedRoot))
        {
            try
            {
                excluded = PathUtil.NormalizeDirectory(excludedRoot);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                diagnostics.Add(Warning(pattern, $"排除目录无效，已忽略：{ex.Message}"));
            }
        }

        bool IsExcluded(string path) => excluded is not null && PathUtil.IsUnderOrEqualNormalized(path, excluded);

        if (segments.Length == 0)
        {
            if (!Directory.Exists(root))
            {
                diagnostics.Add(Error(pattern, "路径不存在。"));
                yield break;
            }

            if (IsExcluded(root))
            {
                diagnostics.Add(Warning(pattern, "路径位于目标目录内，已跳过。"));
                yield break;
            }

            var rootMatch = TryCreateDirectoryMatch(root);
            if (rootMatch is not null)
            {
                yield return rootMatch;
            }

            yield break;
        }

        if (!segments.Any(ContainsWildcard))
        {
            var attributes = TryGetAttributes(fullPath);
            if (attributes is null)
            {
                diagnostics.Add(Error(pattern, "路径不存在。"));
                yield break;
            }

            if (IsExcluded(fullPath))
            {
                diagnostics.Add(Warning(pattern, "路径位于目标目录内，已跳过。"));
                yield break;
            }

            var isDirectory = (attributes.Value & FileAttributes.Directory) != 0;
            if (isDirectory && skipReparsePoints && (attributes.Value & FileAttributes.ReparsePoint) != 0)
            {
                diagnostics.Add(Warning(pattern, "目标是重解析点（junction/symlink），已跳过以避免循环。"));
                yield break;
            }

            var match = isDirectory
                ? TryCreateDirectoryMatch(fullPath)
                : TryCreateFileMatch(fullPath, attributes.Value);

            if (match is not null)
            {
                yield return match;
            }

            yield break;
        }

        if (!ContainsWildcard(segments[0]))
        {
            var first = Path.Combine(normalizedRoot, segments[0]);
            if (!Directory.Exists(first) && !File.Exists(first))
            {
                diagnostics.Add(Error(pattern, $"基础路径不存在：{first}"));
                yield break;
            }
        }

        var stack = new Stack<(string Directory, int Index)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnedReparse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        stack.Push((normalizedRoot, 0));

        while (stack.Count > 0)
        {
            var (directory, index) = stack.Pop();
            if (IsExcluded(directory))
            {
                continue;
            }

            var segment = segments[index];
            var isLast = index == segments.Length - 1;

            if (segment == "**")
            {
                if (!visited.Add($"**|{index}|{directory}"))
                {
                    continue;
                }

                if (isLast)
                {
                    if (Directory.Exists(directory))
                    {
                        var directoryMatch = TryCreateDirectoryMatch(directory);
                        if (directoryMatch is not null)
                        {
                            yield return directoryMatch;
                        }
                    }
                }
                else
                {
                    stack.Push((directory, index + 1));
                }

                foreach (var child in SafeEnumeration.Directories(directory, error =>
                             diagnostics.Add(Error(pattern, $"无法枚举目录 {directory}：{error.Message}"))))
                {
                    if (IsExcluded(child.FullPath))
                    {
                        continue;
                    }

                    if (skipReparsePoints && (child.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (warnedReparse.Add(child.FullPath))
                        {
                            diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{child.FullPath}"));
                        }

                        continue;
                    }

                    stack.Push((child.FullPath, index));
                }

                continue;
            }

            if (ContainsWildcard(segment))
            {
                foreach (var entry in SafeEnumeration.Entries(directory, error =>
                             diagnostics.Add(Error(pattern, $"无法枚举目录 {directory}：{error.Message}"))))
                {
                    if (!FileSystemName.MatchesSimpleExpression(segment, entry.Name, ignoreCase: true))
                    {
                        continue;
                    }

                    if (IsExcluded(entry.FullPath))
                    {
                        continue;
                    }

                    if (entry.IsDirectory && skipReparsePoints && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (warnedReparse.Add(entry.FullPath))
                        {
                            diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{entry.FullPath}"));
                        }

                        continue;
                    }

                    if (isLast)
                    {
                        yield return new GlobMatch(
                            entry.FullPath,
                            entry.IsDirectory,
                            entry.Attributes,
                            entry.IsDirectory ? 0 : entry.Length,
                            entry.IsDirectory ? default : entry.LastWriteTimeUtc);
                    }
                    else if (entry.IsDirectory)
                    {
                        stack.Push((entry.FullPath, index + 1));
                    }
                }

                continue;
            }

            var candidate = Path.Combine(directory, segment);
            if (IsExcluded(candidate))
            {
                continue;
            }

            var candidateAttributes = TryGetAttributes(candidate);
            if (candidateAttributes is null)
            {
                continue;
            }

            var candidateIsDirectory = (candidateAttributes.Value & FileAttributes.Directory) != 0;

            if (isLast)
            {
                if (candidateIsDirectory && skipReparsePoints
                    && (candidateAttributes.Value & FileAttributes.ReparsePoint) != 0)
                {
                    if (warnedReparse.Add(candidate))
                    {
                        diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{candidate}"));
                    }

                    continue;
                }

                var match = candidateIsDirectory
                    ? TryCreateDirectoryMatch(candidate)
                    : TryCreateFileMatch(candidate, candidateAttributes.Value);

                if (match is not null)
                {
                    yield return match;
                }
            }
            else if (candidateIsDirectory)
            {
                if (skipReparsePoints && (candidateAttributes.Value & FileAttributes.ReparsePoint) != 0)
                {
                    if (warnedReparse.Add(candidate))
                    {
                        diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{candidate}"));
                    }

                    continue;
                }

                stack.Push((candidate, index + 1));
            }
        }
    }

    /// <summary>测试/小结果集使用的物化版本。</summary>
    public static GlobResult Expand(string pattern, string? excludedRoot = null, bool skipReparsePoints = true)
    {
        var diagnostics = new List<GlobDiagnostic>();
        var matches = Enumerate(pattern, excludedRoot, diagnostics, skipReparsePoints).ToList();

        if (matches.Count == 0 && !diagnostics.Any(d => d.Severity == GlobSeverity.Error))
        {
            diagnostics.Add(Error(pattern, "没有匹配到任何项（不会回退复制父目录）。"));
        }

        matches.Sort((left, right) => string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase));
        return new GlobResult(matches, diagnostics);
    }

    private static GlobMatch? TryCreateFileMatch(string path, FileAttributes attributes)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            return new GlobMatch(path, false, attributes, info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (SafeEnumeration.IsEnumerationException(ex))
        {
            return null;
        }
    }

    private static GlobMatch? TryCreateDirectoryMatch(string path)
    {
        var attributes = TryGetAttributes(path);
        return attributes is null
            ? null
            : new GlobMatch(path, true, attributes.Value, 0, default);
    }

    private static FileAttributes? TryGetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (SafeEnumeration.IsEnumerationException(ex))
        {
            return null;
        }
    }

    private static bool ContainsWildcard(string segment) =>
        segment.Contains('*') || segment.Contains('?');

    private static GlobDiagnostic Error(string pattern, string message) =>
        new(pattern, message, GlobSeverity.Error);

    private static GlobDiagnostic Warning(string pattern, string message) =>
        new(pattern, message, GlobSeverity.Warning);
}
