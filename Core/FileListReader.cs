namespace FileCopier.Core;

public sealed record SourceEntry(string Original, string FullPath);

public sealed record FileList(IReadOnlyList<SourceEntry> Entries, IReadOnlyList<string> Warnings);

public sealed class FileListException : Exception
{
    public FileListException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 读取 file.txt：去空白、去外层引号、跳过空行与 #/; 注释、去重，并拒绝相对路径。
/// 这里不做任何通配符展开或文件系统副作用。
/// </summary>
public static class FileListReader
{
    public static FileList Read(string path)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new FileListException($"无法读取清单文件 {path}：{ex.Message}", ex);
        }

        var entries = new List<SourceEntry>();
        var warnings = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            var value = Unquote(line);
            if (value.Length == 0)
            {
                continue;
            }

            string fullPath;
            try
            {
                if (!Path.IsPathFullyQualified(value))
                {
                    warnings.Add($"第 {index + 1} 行不是完全限定路径，已跳过：{line}");
                    continue;
                }

                fullPath = Path.GetFullPath(value);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                warnings.Add($"第 {index + 1} 行路径无效，已跳过：{line}（{ex.Message}）");
                continue;
            }

            if (!seen.Add(fullPath))
            {
                warnings.Add($"第 {index + 1} 行与前面的条目重复，已忽略：{value}");
                continue;
            }

            entries.Add(new SourceEntry(value, fullPath));
        }

        return new FileList(entries, warnings);
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].Trim();
        }

        return value;
    }
}
