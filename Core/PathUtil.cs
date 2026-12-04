namespace FileCopier.Core;

/// <summary>路径归一化与包含关系判断。所有比较都按 Windows 语义忽略大小写。</summary>
public static class PathUtil
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>返回带尾部分隔符的绝对目录路径；对于盘符根/UNC 根保持根语义。</summary>
    public static string NormalizeDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            throw new ArgumentException($"无法确定根目录：{path}", nameof(path));
        }

        var trimmed = full.TrimEnd(Separators);
        if (trimmed.Length == 0 || string.Equals(trimmed, root.TrimEnd(Separators), StringComparison.OrdinalIgnoreCase))
        {
            return WithTrailingSeparator(root);
        }

        return WithTrailingSeparator(trimmed);
    }

    public static string WithTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    public static string WithoutTrailingSeparator(string path) => path.TrimEnd(Separators);

    /// <summary>path 是否等于 directory 或位于 directory 之下。directory 会被自动归一化。</summary>
    public static bool IsUnderOrEqual(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDirectory = NormalizeDirectory(directory);

        return string.Equals(WithoutTrailingSeparator(fullPath), WithoutTrailingSeparator(fullDirectory), StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
    }

    public static bool AreSame(string left, string right) =>
        string.Equals(
            WithoutTrailingSeparator(Path.GetFullPath(left)),
            WithoutTrailingSeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    public static string? TryGetRoot(string path)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
