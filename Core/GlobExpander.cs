using System.IO.Enumeration;

namespace FileCopier.Core;

public enum GlobSeverity
{
    Warning,
    Error,
}

public sealed record GlobDiagnostic(string Pattern, string Message, GlobSeverity Severity);

public sealed record GlobResult(IReadOnlyList<string> Matches, IReadOnlyList<GlobDiagnostic> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.Severity == GlobSeverity.Error);
}

/// <summary>
/// 按路径段展开通配符：
///   * 和 ? 只匹配单个路径段；
///   单独的 ** 段匹配零层或任意层目录；
///   支持中间段通配符（C:\Users\*\Desktop\*.txt）；
///   不做任何“匹配失败就复制基础目录”的兜底；
///   跳过重解析点目录、忽略不可访问目录、对结果去重并排序。
/// </summary>
public static class GlobExpander
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static readonly EnumerationOptions EnumOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    public static GlobResult Expand(string pattern, string? excludedRoot = null, bool skipReparsePoints = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        var diagnostics = new List<GlobDiagnostic>();
        var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(pattern);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return Fail(pattern, $"路径无效：{ex.Message}");
        }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return Fail(pattern, "无法确定路径根目录。");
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
                diagnostics.Add(new GlobDiagnostic(pattern, $"排除目录无效，已忽略：{ex.Message}", GlobSeverity.Warning));
            }
        }

        bool IsExcluded(string path) => excluded is not null && PathUtil.IsUnderOrEqual(path, excluded);

        if (segments.Length == 0)
        {
            if (!Directory.Exists(root))
            {
                diagnostics.Add(Error(pattern, "路径不存在。"));
            }
            else if (IsExcluded(root))
            {
                diagnostics.Add(Warning(pattern, "路径位于目标目录内，已跳过。"));
            }
            else
            {
                matches.Add(NormalizeMatch(root));
            }

            return BuildResult(matches, diagnostics, pattern);
        }

        if (!segments.Any(ContainsWildcard))
        {
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                diagnostics.Add(Error(pattern, "路径不存在。"));
            }
            else if (IsExcluded(fullPath))
            {
                diagnostics.Add(Warning(pattern, "路径位于目标目录内，已跳过。"));
            }
            else if (Directory.Exists(fullPath) && skipReparsePoints && IsReparsePoint(fullPath))
            {
                diagnostics.Add(Warning(pattern, "目标是重解析点（junction/symlink），已跳过以避免循环。"));
            }
            else
            {
                matches.Add(NormalizeMatch(fullPath));
            }

            return BuildResult(matches, diagnostics, pattern);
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
                        matches.Add(NormalizeMatch(directory));
                    }
                }
                else
                {
                    stack.Push((directory, index + 1));
                }

                foreach (var child in EnumerateDirectories(directory, diagnostics, pattern))
                {
                    if (IsExcluded(child))
                    {
                        continue;
                    }

                    if (skipReparsePoints && IsReparsePoint(child))
                    {
                        if (warnedReparse.Add(child))
                        {
                            diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{child}"));
                        }

                        continue;
                    }

                    stack.Push((child, index));
                }

                continue;
            }

            if (ContainsWildcard(segment))
            {
                foreach (var entry in EnumerateEntries(directory, diagnostics, pattern))
                {
                    var name = Path.GetFileName(entry);
                    if (!FileSystemName.MatchesSimpleExpression(segment, name, ignoreCase: true))
                    {
                        continue;
                    }

                    if (IsExcluded(entry))
                    {
                        continue;
                    }

                    var attributes = TryGetAttributes(entry);
                    if (attributes is null)
                    {
                        continue;
                    }

                    var isDirectory = (attributes.Value & FileAttributes.Directory) != 0;
                    if (isDirectory && skipReparsePoints && (attributes.Value & FileAttributes.ReparsePoint) != 0)
                    {
                        if (warnedReparse.Add(entry))
                        {
                            diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{entry}"));
                        }

                        continue;
                    }

                    if (isLast)
                    {
                        matches.Add(NormalizeMatch(entry));
                    }
                    else if (isDirectory)
                    {
                        stack.Push((entry, index + 1));
                    }
                }

                continue;
            }

            var candidate = Path.Combine(directory, segment);
            if (IsExcluded(candidate))
            {
                continue;
            }

            if (isLast)
            {
                if (File.Exists(candidate))
                {
                    matches.Add(NormalizeMatch(candidate));
                }
                else if (Directory.Exists(candidate))
                {
                    if (skipReparsePoints && IsReparsePoint(candidate))
                    {
                        if (warnedReparse.Add(candidate))
                        {
                            diagnostics.Add(Warning(pattern, $"跳过重解析点目录：{candidate}"));
                        }
                    }
                    else
                    {
                        matches.Add(NormalizeMatch(candidate));
                    }
                }
            }
            else if (Directory.Exists(candidate))
            {
                if (skipReparsePoints && IsReparsePoint(candidate))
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

        return BuildResult(matches, diagnostics, pattern);
    }

    private static GlobResult BuildResult(
        HashSet<string> matches,
        List<GlobDiagnostic> diagnostics,
        string pattern)
    {
        if (matches.Count == 0 && !diagnostics.Any(d => d.Severity == GlobSeverity.Error))
        {
            diagnostics.Add(new GlobDiagnostic(
                pattern,
                "没有匹配到任何项（不会回退复制父目录）。",
                GlobSeverity.Error));
        }

        var sorted = matches
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new GlobResult(sorted, diagnostics);
    }

    private static GlobResult Fail(string pattern, string message) =>
        new([], [new GlobDiagnostic(pattern, message, GlobSeverity.Error)]);

    private static GlobDiagnostic Error(string pattern, string message) =>
        new(pattern, message, GlobSeverity.Error);

    private static GlobDiagnostic Warning(string pattern, string message) =>
        new(pattern, message, GlobSeverity.Warning);

    private static bool ContainsWildcard(string segment) =>
        segment.Contains('*') || segment.Contains('?');

    private static string NormalizeMatch(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || path.Length <= root.Length)
        {
            return path;
        }

        return PathUtil.WithoutTrailingSeparator(path);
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

    private static bool IsReparsePoint(string path)
    {
        var attributes = TryGetAttributes(path);
        return attributes is not null && (attributes.Value & FileAttributes.ReparsePoint) != 0;
    }

    private static IEnumerable<string> EnumerateEntries(
        string directory,
        List<GlobDiagnostic> diagnostics,
        string pattern)
    {
        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = Directory.EnumerateFileSystemEntries(directory, "*", EnumOptions).GetEnumerator();
        }
        catch (Exception ex) when (IsEnumerationException(ex))
        {
            diagnostics.Add(Warning(pattern, $"无法枚举目录 {directory}：{ex.Message}"));
        }

        if (enumerator is null)
        {
            yield break;
        }

        try
        {
            while (true)
            {
                string current;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        break;
                    }

                    current = enumerator.Current;
                }
                catch (Exception ex) when (IsEnumerationException(ex))
                {
                    diagnostics.Add(Warning(pattern, $"枚举目录 {directory} 时中断：{ex.Message}"));
                    break;
                }

                yield return current;
            }
        }
        finally
        {
            enumerator.Dispose();
        }
    }

    private static IEnumerable<string> EnumerateDirectories(
        string directory,
        List<GlobDiagnostic> diagnostics,
        string pattern)
    {
        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = Directory.EnumerateDirectories(directory, "*", EnumOptions).GetEnumerator();
        }
        catch (Exception ex) when (IsEnumerationException(ex))
        {
            diagnostics.Add(Warning(pattern, $"无法枚举目录 {directory}：{ex.Message}"));
        }

        if (enumerator is null)
        {
            yield break;
        }

        try
        {
            while (true)
            {
                string current;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        break;
                    }

                    current = enumerator.Current;
                }
                catch (Exception ex) when (IsEnumerationException(ex))
                {
                    diagnostics.Add(Warning(pattern, $"枚举目录 {directory} 时中断：{ex.Message}"));
                    break;
                }

                yield return current;
            }
        }
        finally
        {
            enumerator.Dispose();
        }
    }

    private static bool IsEnumerationException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
