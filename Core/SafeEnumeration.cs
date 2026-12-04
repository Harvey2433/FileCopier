using System.IO.Enumeration;

namespace FileCopier.Core;

/// <summary>枚举时一次性拿到的条目元数据，避免每个文件再发一次 stat。</summary>
internal readonly record struct FileEntry(
    string FullPath,
    string Name,
    bool IsDirectory,
    FileAttributes Attributes,
    long Length,
    DateTime LastWriteTimeUtc);

/// <summary>统一的目录枚举：忽略不可访问项、包含隐藏/系统项、不递归、随条目返回元数据。</summary>
internal static class SafeEnumeration
{
    internal static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    public static IEnumerable<FileEntry> Entries(string directory, Action<Exception>? onError = null)
    {
        FileSystemEnumerable<FileEntry>? enumerable = null;
        try
        {
            enumerable = new FileSystemEnumerable<FileEntry>(directory, Transform, Options);
        }
        catch (Exception ex) when (IsEnumerationException(ex))
        {
            onError?.Invoke(ex);
        }

        if (enumerable is null)
        {
            yield break;
        }

        using var enumerator = enumerable.GetEnumerator();
        while (true)
        {
            FileEntry current;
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
                onError?.Invoke(ex);
                break;
            }

            yield return current;
        }
    }

    public static IEnumerable<FileEntry> Directories(string directory, Action<Exception>? onError = null) =>
        Entries(directory, onError).Where(entry => entry.IsDirectory);

    public static bool IsEnumerationException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static FileEntry Transform(ref FileSystemEntry entry) =>
        new(
            entry.ToFullPath(),
            entry.FileName.ToString(),
            entry.IsDirectory,
            entry.Attributes,
            entry.Length,
            entry.LastWriteTimeUtc.UtcDateTime);
}
