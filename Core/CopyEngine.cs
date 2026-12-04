using System.Diagnostics;

namespace FileCopier.Core;

public sealed record CopyExecutionOptions(OverwritePolicy Overwrite, bool Verbose, bool Quiet);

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

    public void Complete(CopySnapshot snapshot)
    {
    }
}

/// <summary>
/// 执行复制计划：
///   - 每个文件先写到同目录临时文件，再原子替换目标（不会留下半个文件）；
///   - 支持 always/never/newer 覆盖策略；
///   - 可重试的 IO 错误最多尝试 3 次；
///   - 单个文件失败不会中断整批；
///   - 每个计划项处理完才推进进度。
/// </summary>
public sealed class CopyEngine
{
    private const int MaxAttempts = 3;
    private const int MaxLiveFailureLines = 20;

    private int _tempCounter;

    public CopyOutcome Execute(
        CopyPlan plan,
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

            foreach (var item in plan.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (item.Kind == PlanItemKind.Directory)
                {
                    CreateDirectory(item, statistics, errors);
                }
                else
                {
                    CopyFile(item, options, statistics, progress, errors, cancellationToken);
                }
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

    private static void CreateDirectory(PlanItem item, Statistics statistics, ErrorLog errors)
    {
        try
        {
            var created = EnsureDirectory(item.Destination, statistics);
            if (created > 0 && item.IsEmptyDirectory)
            {
                statistics.EmptyDirectoriesCreated++;
            }
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            errors.Add(item.Source, item.Destination, ex);
            statistics.DirectoriesFailed++;
        }
    }

    private void CopyFile(
        PlanItem item,
        CopyExecutionOptions options,
        Statistics statistics,
        IProgressSink progress,
        ErrorLog errors,
        CancellationToken cancellationToken)
    {
        var destination = item.Destination;

        try
        {
            if (options.Overwrite == OverwritePolicy.Never && File.Exists(destination))
            {
                statistics.Skipped++;
                return;
            }

            if (options.Overwrite == OverwritePolicy.Newer
                && File.Exists(destination)
                && IsDestinationUpToDate(item))
            {
                statistics.Skipped++;
                return;
            }

            var parent = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(parent))
            {
                throw new IOException($"目标路径没有父目录：{destination}");
            }

            if (!Directory.Exists(parent))
            {
                EnsureDirectory(parent, statistics);
            }

            CopyAtomically(item, cancellationToken);

            statistics.Copied++;
            statistics.BytesCopied += item.Length;

            if (options.Verbose && !options.Quiet)
            {
                ConsoleUi.Success($"已复制: {item.Source}");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            errors.Add(item.Source, destination, ex);
            statistics.Failed++;

            if (!options.Quiet)
            {
                if (statistics.Failed <= MaxLiveFailureLines)
                {
                    ConsoleUi.Error($"失败: {item.Source} -> {destination} ({ex.Message})");
                }
                else if (statistics.Failed == MaxLiveFailureLines + 1)
                {
                    ConsoleUi.Warning("失败项过多，后续只写入日志。");
                }
            }
        }
        finally
        {
            progress.Report(statistics.ToSnapshot());
        }
    }

    private void CopyAtomically(PlanItem item, CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(item.Destination)
            ?? throw new IOException($"目标路径没有父目录：{item.Destination}");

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
                    File.Copy(item.Source, temp, overwrite: true);
                    File.SetLastWriteTimeUtc(temp, item.LastWriteTimeUtc);

                    if (File.Exists(item.Destination))
                    {
                        var attributes = File.GetAttributes(item.Destination);
                        if ((attributes & FileAttributes.ReadOnly) != 0)
                        {
                            File.SetAttributes(item.Destination, attributes & ~FileAttributes.ReadOnly);
                        }
                    }

                    File.Move(temp, item.Destination, overwrite: true);
                    return;
                }
                catch (Exception ex) when (IsRetryable(ex) && ++attempt < MaxAttempts)
                {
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

    private static bool IsDestinationUpToDate(PlanItem item)
    {
        try
        {
            return File.GetLastWriteTimeUtc(item.Destination) >= item.LastWriteTimeUtc;
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return false;
        }
    }

    private static bool IsRetryable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    /// <summary>创建目录并返回本次新建的目录层数（用于统计，而不是一次 CreateDirectory 只算 1 个）。</summary>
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

    private static bool IsFileSystemException(Exception exception) =>
        exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException;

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
