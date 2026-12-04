namespace FileCopier.Core;

/// <summary>
/// 源路径 -> 目标路径的映射：
///   去掉卷根（C:\ 或 \\server\share\），保留其余相对路径拼到目标根下。
///   这样 C:\Data\a.txt 与 D:\Data\a.txt 会映射到同一个目标，由计划构建器检测冲突。
/// </summary>
public sealed class DestinationMapper
{
    public DestinationMapper(string destinationRoot)
    {
        Root = PathUtil.NormalizeDirectory(destinationRoot);
    }

    /// <summary>目标根目录（带尾部分隔符）。</summary>
    public string Root { get; }

    public bool TryMap(string source, out string destination, out string? error)
    {
        destination = string.Empty;
        error = null;

        string fullSource;
        try
        {
            fullSource = Path.GetFullPath(source);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            error = $"源路径无效：{ex.Message}";
            return false;
        }

        var volumeRoot = Path.GetPathRoot(fullSource);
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
            error = $"无法把源路径映射到目标根下：{source}";
            return false;
        }

        var mapped = Path.GetFullPath(Path.Combine(Root, relative));
        if (!PathUtil.IsUnderOrEqual(mapped, Root))
        {
            error = $"映射结果越出目标根：{mapped}";
            return false;
        }

        destination = mapped;
        return true;
    }
}
