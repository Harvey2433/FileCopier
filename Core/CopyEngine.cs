using System.Diagnostics;
using System.IO.Enumeration;

namespace FileCopier.Core;

public sealed record CopyExecutionOptions(
    OverwritePolicy Overwrite,
    bool Verbose,
    bool Quiet,
    bool Atomic = false,
    bool ShowSkipped = false);

public readonly record struct CopySnapshot(
    int Copied,
    int Skipped,
    int Failed,
    long BytesCopied,
    int DirectoriesCreated,
    int EmptyDirectoriesCreated,
    int DirectoriesFailed);

public sealed record CopyOutcome(
    int Copied,
    int Skipped,
    int Failed,
    long BytesCopied,
    int DirectoriesCreated,
    int EmptyDirectoriesCreated,
    int DirectoriesFailed,
    TimeSpan Elapsed);

public interface IProgressSink
{
    void Report(CopySnapshot snapshot);

    void FileStarted(string source, long size, long bytesCompleted);

    void FileCompleted();

    void Complete(CopySnapshot snapshot);
}

public sealed class NullProgressSink : IProgressSink
{
    public static readonly NullProgressSink Instance = new();

    private NullProgressSink()
    {
    }

    public void Report(CopySnapshot snapshot)
    {
    }

    public void FileStarted(string source, long size, long bytesCompleted)
    {
    }

    public void FileCompleted()
    {
    }

    public void Complete(CopySnapshot snapshot)
    {
    }
}

/// <summary>
/// 执行扫描计划：
///   - 按目录工作单元重新枚举文件，不为每个文件建对象；
///   - 每个文件先写同目录临时文件，再原子替换目标；
///   - 大文件使用 CopyFileEx，支持中途进度和取消；
///   - always/never/newer 覆盖策略（newer 同时比较大小和时间）；
///   - 可重试的 IO 错误最多尝试 3 次；单个文件失败不中断整批。
/// </summary>
public sealed class CopyEngine
{
    private const int MaxAttempts = 3;
    private const int MaxLiveFailureLines = 20;
    private const long LargeFileThreshold = 8L * 1024 * 1024;

    private int _tempCounter;

    public CopyOutcome Execute(
        ScanPlan plan,
        string destinationRoot,
        CopyExecutionOptions options,
        IProgressSink? progress,
        ErrorLog errors,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(errors);
        progress ??= NullProgressSink.Instance;

        var statistics = new Statistics();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var root = PathUtil.NormalizeDirectory(destinationRoot);
            EnsureDirectory(root, statistics);

            foreach (var job in plan.Jobs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProcessJob(job, options, statistics, progress, errors, cancellationToken);
            }
        }
        finally
        {
            stopwatch.Stop();
        }

        var snapshot = statistics.ToSnapshot();
        progress.Complete(snapshot);

        return new CopyOutcome(
            snapshot.Copied,
            snapshot.Skipped,
            snapshot.Failed,
            snapshot.BytesCopied,
            snapshot.DirectoriesCreated,
            snapshot.EmptyDirectoriesCreated,
            snapshot.DirectoriesFailed,
            stopwatch.Elapsed);
    }

    private void ProcessJob(
        DirectoryJob job,
        CopyExecutionOptions options,
        Statistics statistics,
        IProgressSink progress,
        ErrorLog errors,
        CancellationToken cancellationToken)
    {
        int created;
        try
        {
            created = EnsureDirectory(job.DestinationDirectory, statistics);
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            errors.Add(job.SourceDirectory, job.DestinationDirectory, ex);
            statistics.DirectoriesFailed++;
            return;
        }

        var seen = 0;
        var enumerationFailed = false;

        if (!job.AllFiles && AreAllLiteral(job.Patterns))
        {
            ProcessLiteralFiles(job, options, statistics, progress, errors, cancellationToken, ref seen);
        }
        else
        {
            foreach (var entry in SafeEnumeration.Entries(job.SourceDirectory, error =>
                     {
                         enumerationFailed = true;
                         errors.Add(job.SourceDirectory, null, error);
                     }))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (entry.IsDirectory)
                {
                    continue;
                }

                if (!job.AllFiles && !MatchesAny(job.Patterns, entry.Name))
                {
                    continue;
                }

                seen++;
                CopyFile(entry, job.DestinationDirectory, options, statistics, progress, errors, cancellationToken);
            }
        }

        if (enumerationFailed)
        {
            statistics.DirectoriesFailed++;
        }

        if (!enumerationFailed && seen != job.FileCount)
        {
            var message = $"目录内容在扫描后发生变化：{job.SourceDirectory}（计划 {job.FileCount}，实际 {seen}）";
            if (!options.Quiet)
            {
                ConsoleUi.Warning(message);
            }

            errors.Note(message);
        }

        if (created > 0 && job.IsEmpty && seen == 0)
        {
            statistics.EmptyDirectoriesCreated++;
        }
    }

    private void ProcessLiteralFiles(
        DirectoryJob job,
        CopyExecutionOptions options,
        Statistics statistics,
        IProgressSink progress,
        ErrorLog errors,
        CancellationToken cancellationToken,
        ref int seen)
    {
        foreach (var pattern in job.Patterns)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var source = Path.Combine(job.SourceDirectory, pattern);

            FileInfo info;
            try
            {
                info = new FileInfo(source);
                if (!info.Exists)
                {
                    continue;
                }
            }
            catch (Exception ex) when (IsFileSystemException(ex))
            {
                errors.Add(source, null, ex);
                continue;
            }

            seen++;
            var entry = new FileEntry(
                source,
                pattern,
                false,
                info.Attributes,
                info.Length,
                info.LastWriteTimeUtc);

            CopyFile(entry, job.DestinationDirectory, options, statistics, progress, errors, cancellationToken);
        }
    }

    private void CopyFile(
        FileEntry entry,
        string destinationDirectory,
        CopyExecutionOptions options,
        Statistics statistics,
        IProgressSink progress,
        ErrorLog errors,
        CancellationToken cancellationToken)
    {
        var destination = Path.Combine(destinationDirectory, entry.Name);
        var bytesBefore = statistics.BytesCopied;
        var showFileProgress = false;

        try
        {
            if (options.Overwrite == OverwritePolicy.Never && File.Exists(destination))
            {
                statistics.Skipped++;
                ReportSkipped(entry, options);
                return;
            }

            if (options.Overwrite == OverwritePolicy.Newer && IsDestinationUpToDate(destination, entry))
            {
                statistics.Skipped++;
                ReportSkipped(entry, options);
                return;
            }

            showFileProgress = entry.Length >= LargeFileThreshold;
            if (showFileProgress)
            {
                progress.FileStarted(entry.FullPath, entry.Length, bytesBefore);
            }

            var copied = CopyAtomically(
                entry,
                destination,
                transferred =>
                {
                    statistics.BytesCopied = bytesBefore + transferred;
                    progress.Report(statistics.ToSnapshot());
                },
                options.Atomic,
                cancellationToken);

            statistics.Copied++;
            statistics.BytesCopied = bytesBefore + copied;

            if (options.Verbose && !options.Quiet)
            {
                ConsoleUi.Success($"已复制: {entry.FullPath}");
            }
        }
        catch (OperationCanceledException)
        {
            statistics.BytesCopied = bytesBefore;
            throw;
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            statistics.BytesCopied = bytesBefore;
            errors.Add(entry.FullPath, destination, ex);
            statistics.Failed++;

            if (!options.Quiet)
            {
                if (statistics.Failed <= MaxLiveFailureLines)
                {
                    ConsoleUi.Error($"失败: {entry.FullPath} -> {destination} ({ex.Message})");
                }
                else if (statistics.Failed == MaxLiveFailureLines + 1)
                {
                    ConsoleUi.Warning("失败项过多，后续只写入日志。");
                }
            }
        }
        finally
        {
            if (showFileProgress)
            {
                progress.FileCompleted();
            }

            progress.Report(statistics.ToSnapshot());
        }
    }

    private static void ReportSkipped(FileEntry entry, CopyExecutionOptions options)
    {
        if (options.ShowSkipped && !options.Quiet)
        {
            ConsoleUi.Dim($"跳过: {entry.FullPath}");
        }
    }

    private long CopyAtomically(
        FileEntry entry,
        string destination,
        Action<long> onProgress,
        bool atomic,
        CancellationToken cancellationToken)
    {
        // 新文件 + 小文件：直接写目标，省掉“临时文件 + rename”的一次元数据操作。
        // 覆盖已有文件、以及大文件（需要进度/原子替换）仍走临时文件。
        if (!atomic && entry.Length < LargeFileThreshold && !File.Exists(destination))
        {
            try
            {
                File.Copy(entry.FullPath, destination, overwrite: false);
                return entry.Length;
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                // 目标不存在时的直接写入失败：退回到带重试的原子路径。
            }
        }

        var parent = Path.GetDirectoryName(destination)
            ?? throw new IOException($"目标路径没有父目录：{destination}");

        var temp = Path.Combine(
            parent,
            $".~fc{Environment.ProcessId}-{Interlocked.Increment(ref _tempCounter)}.tmp");

        var attempt = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    long copied;
                    if (entry.Length >= LargeFileThreshold)
                    {
                        copied = NativeCopy.CopyFileWithProgress(
                            entry.FullPath,
                            temp,
                            onProgress,
                            cancellationToken);
                    }
                    else
                    {
                        File.Copy(entry.FullPath, temp, overwrite: true);
                        copied = entry.Length;
                    }

                    try
                    {
                        File.Move(temp, destination, overwrite: true);
                    }
                    catch (UnauthorizedAccessException) when (File.Exists(destination))
                    {
                        TryClearReadOnly(destination);
                        File.Move(temp, destination, overwrite: true);
                    }

                    return copied;
                }
                catch (Exception ex) when (IsRetryable(ex) && ++attempt < MaxAttempts)
                {
                    if (File.Exists(destination))
                    {
                        TryClearReadOnly(destination);
                    }

                    TryDelete(temp);
                    cancellationToken.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(150 * attempt));
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static bool IsDestinationUpToDate(string destination, FileEntry entry)
    {
        try
        {
            var info = new FileInfo(destination);
            return info.Exists
                && info.Length == entry.Length
                && info.LastWriteTimeUtc >= entry.LastWriteTimeUtc;
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return false;
        }
    }

    private static bool MatchesAny(IReadOnlyList<string> patterns, string name)
    {
        foreach (var pattern in patterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AreAllLiteral(IReadOnlyList<string> patterns)
    {
        if (patterns.Count == 0)
        {
            return false;
        }

        foreach (var pattern in patterns)
        {
            if (pattern.Contains('*') || pattern.Contains('?'))
            {
                return false;
            }
        }

        return true;
    }

    private static int EnsureDirectory(string path, Statistics statistics)
    {
        if (Directory.Exists(path))
        {
            return 0;
        }

        var created = new Stack<string>();
        var current = path;

        while (!Directory.Exists(current))
        {
            created.Push(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        Directory.CreateDirectory(path);
        statistics.DirectoriesCreated += created.Count;
        return created.Count;
    }

    private static void TryClearReadOnly(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsRetryable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    private static bool IsFileSystemException(Exception exception) =>
        exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException;

    private sealed class Statistics
    {
        public int Copied { get; set; }

        public int Skipped { get; set; }

        public int Failed { get; set; }

        public long BytesCopied { get; set; }

        public int DirectoriesCreated { get; set; }

        public int EmptyDirectoriesCreated { get; set; }

        public int DirectoriesFailed { get; set; }

        public CopySnapshot ToSnapshot() =>
            new(Copied, Skipped, Failed, BytesCopied, DirectoriesCreated, EmptyDirectoriesCreated, DirectoriesFailed);
    }
}
