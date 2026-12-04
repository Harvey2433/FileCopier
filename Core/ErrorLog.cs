using System.Text;

namespace FileCopier.Core;

public sealed record CopyError(
    string Source,
    string? Destination,
    string Kind,
    string Message,
    DateTimeOffset Timestamp);

/// <summary>
/// 结构化错误记录：内存中只保留有限条用于结束报告，所有条目都即时写入 UTF-8 日志。
/// 相同 (类型, 源, 目标, 消息) 只保留一条，避免十万个锁定文件把内存和屏幕刷爆。
/// </summary>
public sealed class ErrorLog : IDisposable
{
    private const int MaxInMemory = 500;

    private readonly List<CopyError> _items = [];
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly StreamWriter? _writer;
    private readonly object _gate = new();
    private bool _disposed;

    public ErrorLog(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            _writer = new StreamWriter(
                new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true,
            };

            WriteLine($"===== {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} 运行开始 =====");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ConsoleUi.Warning($"无法写入日志文件 {path}：{ex.Message}");
        }
    }

    public int Count { get; private set; }

    public int NotShown => Math.Max(0, Count - _items.Count);

    public IReadOnlyList<CopyError> Items => _items;

    public void Add(string source, string? destination, Exception exception) =>
        Add(new CopyError(source, destination, exception.GetType().Name, exception.Message, DateTimeOffset.Now));

    public void Add(CopyError error)
    {
        lock (_gate)
        {
            Count++;

            var key = string.Join('|', error.Kind, error.Source, error.Destination ?? string.Empty, error.Message);
            if (_items.Count < MaxInMemory && _seen.Add(key))
            {
                _items.Add(error);
            }

            WriteLine($"{error.Timestamp:yyyy-MM-dd HH:mm:ss} [ERROR] {FormatTarget(error)} | {error.Kind}: {error.Message}");
        }
    }

    public void Note(string message)
    {
        lock (_gate)
        {
            WriteLine($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} [INFO] {message}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            WriteLine("===== 运行结束 =====");
            _writer?.Dispose();
        }
    }

    private static string FormatTarget(CopyError error) =>
        error.Destination is null ? error.Source : $"{error.Source} -> {error.Destination}";

    private void WriteLine(string line)
    {
        if (_writer is null)
        {
            return;
        }

        try
        {
            _writer.WriteLine(line);
        }
        catch (IOException)
        {
            // 日志写入失败不应影响复制本身。
        }
    }
}
