using System.Diagnostics;
using System.Globalization;

namespace FileCopier.Core;

/// <summary>限频的实时进度：默认每 200ms 刷新一次行内进度，每秒刷新一次窗口标题。</summary>
public sealed class ProgressReporter : IProgressSink, IDisposable
{
    private readonly ScanPlan _plan;
    private readonly bool _quiet;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private long _lastReportMilliseconds = -1_000;
    private long _lastTitleMilliseconds = -1_000;
    private bool _completed;

    public ProgressReporter(ScanPlan plan, bool quiet)
    {
        _plan = plan;
        _quiet = quiet;
    }

    public void Report(CopySnapshot snapshot)
    {
        if (_quiet)
        {
            return;
        }

        var now = _watch.ElapsedMilliseconds;
        if (now - _lastReportMilliseconds < 200)
        {
            return;
        }

        _lastReportMilliseconds = now;

        var done = snapshot.Copied + snapshot.Skipped + snapshot.Failed;
        var elapsedSeconds = Math.Max(_watch.Elapsed.TotalSeconds, 0.001);
        var filesPerSecond = done / elapsedSeconds;

        var remaining = _plan.FileCount - done;
        TimeSpan? eta = null;

        if (done == 0 && snapshot.BytesCopied > 0 && _plan.TotalBytes > 0)
        {
            // 正在复制第一个大文件：用字节速率估算。
            var bytesPerSecond = snapshot.BytesCopied / elapsedSeconds;
            if (bytesPerSecond > 0)
            {
                eta = TimeSpan.FromSeconds(Math.Max(0, _plan.TotalBytes - snapshot.BytesCopied) / bytesPerSecond);
            }
        }
        else if (done > 0 && remaining > 0 && filesPerSecond > 0)
        {
            eta = TimeSpan.FromSeconds(remaining / filesPerSecond);
        }

        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"进度 {Formatting.Percent(done, _plan.FileCount)}  {done}/{_plan.FileCount}  {Formatting.Size(snapshot.BytesCopied)}/{Formatting.Size(_plan.TotalBytes)}  {filesPerSecond:0} 个/s  剩余 {(eta is null ? "--:--:--" : Formatting.Duration(eta.Value))}  失败 {snapshot.Failed}");

        ConsoleUi.Progress(line);

        if (now - _lastTitleMilliseconds >= 1_000)
        {
            _lastTitleMilliseconds = now;
            ConsoleUi.Title($"文件复制工具 - {line}");
        }
    }

    public void Complete(CopySnapshot snapshot)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        ConsoleUi.EndProgress();
    }

    public void Dispose()
    {
        if (!_completed)
        {
            _completed = true;
            ConsoleUi.EndProgress();
        }
    }
}
