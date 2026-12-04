using System.IO.Enumeration;

namespace FileCopier.Core;

/// <summary>统一的目录枚举：忽略不可访问项、包含隐藏/系统项、不递归。</summary>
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

    public static IEnumerable<string> Entries(string directory, Action<Exception>? onError = null) =>
        Enumerate(() => Directory.EnumerateFileSystemEntries(directory, "*", Options).GetEnumerator(), onError);

    public static IEnumerable<string> Directories(string directory, Action<Exception>? onError = null) =>
        Enumerate(() => Directory.EnumerateDirectories(directory, "*", Options).GetEnumerator(), onError);

    public static bool IsEnumerationException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static IEnumerable<string> Enumerate(Func<IEnumerator<string>> factory, Action<Exception>? onError)
    {
        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = factory();
        }
        catch (Exception ex) when (IsEnumerationException(ex))
        {
            onError?.Invoke(ex);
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
                    onError?.Invoke(ex);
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
}
