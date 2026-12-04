namespace FileCopier.Core;

/// <summary>
/// 源路径 -> 目标路径的映射：
///   去掉卷根（C:\ 或 \\server\share\），保留其余相对路径拼到目标根下。
///   这样 C:\Data\a.txt 与 D:\Data\a.txt 会映射到同一个目标，由计划构建器检测冲突。
/// </summary>
public sealed class DestinationMapper
{
    private readonly Dictionary<char, string> _driveRoots = [];

    public DestinationMapper(string destinationRoot)
    {
        Root = PathUtil.NormalizeDirectory(destinationRoot);
    }

    /// <summary>目标根目录（带尾部分隔符）。</summary>
    public string Root { get; }

    public bool TryMap(string source, out string destination, out string? error)
    {
        string fullSource;
        try
        {
            fullSource = Path.GetFullPath(source);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            destination = string.Empty;
            error = $"源路径无效：{ex.Message}";
            return false;
        }

        return TryMapFullPath(fullSource, out destination, out error);
    }

    /// <summary>热路径：调用方保证 fullSource 已经是完整路径。</summary>
    public bool TryMapFullPath(string fullSource, out string destination, out string? error)
    {
        destination = string.Empty;
        error = null;

        if (!Path.IsPathFullyQualified(fullSource))
        {
            error = $"源路径不是完全限定路径：{fullSource}";
            return false;
        }

        var volumeRoot = GetVolumeRoot(fullSource);
        if (string.IsNullOrEmpty(volumeRoot))
        {
            error = "无法确定源路径的卷根。";
            return false;
        }

        var relative = Path.GetRelativePath(volumeRoot, fullSource);
        if (relative == ".")
        {
            destination = Root;
            return true;
        }

        if (Path.IsPathRooted(relative)
            || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            error = $"无法把源路径映射到目标根下：{fullSource}";
            return false;
        }

        // Root 以分隔符结尾、relative 不以分隔符开头，直接拼接即可，不需要第二次 GetFullPath。
        var mapped = string.Concat(Root, relative);
        if (!PathUtil.IsUnderOrEqualNormalized(mapped, Root))
        {
            error = $"映射结果越出目标根：{mapped}";
            return false;
        }

        destination = mapped;
        return true;
    }

    private string? GetVolumeRoot(string fullPath)
    {
        if (fullPath.Length >= 3
            && char.IsAsciiLetter(fullPath[0])
            && fullPath[1] == ':'
            && (fullPath[2] == Path.DirectorySeparatorChar || fullPath[2] == Path.AltDirectorySeparatorChar))
        {
            var key = char.ToUpperInvariant(fullPath[0]);
            if (!_driveRoots.TryGetValue(key, out var cached))
            {
                cached = fullPath[..3];
                _driveRoots[key] = cached;
            }

            return cached;
        }

        return Path.GetPathRoot(fullPath);
    }
}
