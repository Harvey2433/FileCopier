using System.Diagnostics;
using System.Globalization;

namespace FileCopier.Core;

/// <summary>
/// 实时进度：v1 风格窗口标题（成功/跳过/失败/速度/剩余时间），
/// 以及可选的单行进度（批处理/非逐文件输出时使用）。
/// </summary>
public sealed class ProgressReporter : IProgressSink, IDisposable
{
    private readonly ScanPlan _plan;
    private readonly bool _quiet;
    private readonly bool _inline;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly Stopwatch _fileWatch = new();
    private long _lastReportMilliseconds = -1_000;
    private long _lastTitleMilliseconds = -1_000;
    private string? _currentFile;
    private long _currentFileSize;
    private long _currentFileStartBytes;
    private bool _completed;

    public ProgressReporter(ScanPlan plan, bool quiet, bool inline)
    {
        _plan = plan;
        _quiet = quiet;
        _inline = inline && !quiet;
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
        var remaining = Math.Max(0, _plan.FileCount - done);

        TimeSpan? eta = null;

        if (done == 0 && snapshot.BytesCopied > 0 && _plan.TotalBytes > 0)
        {
            var bytesPerSecond = snapshot.BytesCopied / elapsedSeconds;
            if (bytesPerSecond > 0)
            {
                eta = TimeSpan.FromSeconds(Math.Max(0, _plan.TotalBytes - snapshot.BytesCopied) / bytesPerSecond);
            }
        }
        else if (remaining > 0 && filesPerSecond > 0)
        {
            eta = TimeSpan.FromSeconds(remaining / filesPerSecond);
        }

        var etaText = eta is null ? "--:--:--" : Formatting.Duration(eta.Value);
        var percent = Formatting.Percent(done, _plan.FileCount);

        if (_currentFile is not null)
        {
            var fileBytes = Math.Max(0, snapshot.BytesCopied - _currentFileStartBytes);
            var fileSeconds = Math.Max(_fileWatch.Elapsed.TotalSeconds, 0.001);
            ConsoleUi.Progress(BuildCurrentFileLine(fileBytes, fileSeconds));
        }
        else if (_inline)
        {
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"进度 {percent}  {done}/{_plan.FileCount}  {Formatting.Size(snapshot.BytesCopied)}/{Formatting.Size(_plan.TotalBytes)}  {filesPerSecond:0} 个/s  剩余 {etaText}  失败 {snapshot.Failed}");
            ConsoleUi.Progress(line);
        }

        if (now - _lastTitleMilliseconds >= 1_000)
        {
            _lastTitleMilliseconds = now;
            var title = string.Create(
                CultureInfo.InvariantCulture,
                $"文件复制工具 - 正在处理 | 进度:{percent} | 已处理:{done}/{_plan.FileCount} | 速度:{filesPerSecond:0}个/s | 剩余:{etaText} | 已使用:{Formatting.Size(snapshot.BytesCopied)} | 成功:{snapshot.Copied} 跳过:{snapshot.Skipped} 失败:{snapshot.Failed} | by Maple Bamboo Team");
            ConsoleUi.Title(title);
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

    public void FileStarted(string source, long size, long bytesCompleted)
    {
        if (_quiet)
        {
            return;
        }

        _currentFile = source;
        _currentFileSize = size;
        _currentFileStartBytes = bytesCompleted;
        _fileWatch.Restart();
        _lastReportMilliseconds = _watch.ElapsedMilliseconds;
        ConsoleUi.Progress(BuildCurrentFileLine(0, seconds: 0));
    }

    public void FileCompleted()
    {
        if (_currentFile is null)
        {
            return;
        }

        _currentFile = null;
        _currentFileSize = 0;
        _currentFileStartBytes = 0;
        ConsoleUi.EndProgress();
    }

    private string BuildCurrentFileLine(long fileBytes, double seconds)
    {
        var source = _currentFile ?? string.Empty;
        var name = Path.GetFileName(source);
        if (name.Length > 40)
        {
            name = "..." + name[^37..];
        }

        var percent = Formatting.Percent(fileBytes, _currentFileSize);
        var speed = seconds > 0 ? fileBytes / seconds : 0;
        var remaining = Math.Max(0, _currentFileSize - fileBytes);
        var eta = speed > 0
            ? Formatting.Duration(TimeSpan.FromSeconds(remaining / speed))
            : "--:--:--";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"正在复制: {name}  {Formatting.Size(fileBytes)}/{Formatting.Size(_currentFileSize)} ({percent})  {Formatting.Size((long)speed)}/s  剩余 {eta}");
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
