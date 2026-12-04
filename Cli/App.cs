using System.Reflection;
using FileCopier.Core;

namespace FileCopier.Cli;

public static class App
{
    public static int Run(string[] args)
    {
        var parsed = CliParser.Parse(args);
        if (parsed.Error is not null)
        {
            ConsoleUi.Initialize(noColor: false);
            ConsoleUi.Error(parsed.Error);
            ConsoleUi.Line();
            ConsoleUi.Line(CliParser.Usage);
            return ExitCodes.Usage;
        }

        var options = parsed.Options!;
        ConsoleUi.Initialize(options.NoColor);

        if (options.ShowHelp)
        {
            ConsoleUi.Line(CliParser.Usage);
            return ExitCodes.Success;
        }

        if (options.ShowVersion)
        {
            ConsoleUi.Line(GetVersion());
            return ExitCodes.Success;
        }

        using var errors = new ErrorLog(options.LogDisabled ? null : options.LogPath);

        try
        {
            return Execute(options, errors);
        }
        catch (OperationCanceledException)
        {
            ConsoleUi.EndProgress();
            ConsoleUi.Warning("已取消。");
            errors.Note("用户取消");
            return ExitCodes.Canceled;
        }
        catch (FileListException ex)
        {
            ConsoleUi.Error(ex.Message);
            return ExitCodes.Usage;
        }
        catch (Exception ex)
        {
            ConsoleUi.EndProgress();
            ConsoleUi.Error($"致命错误：{ex.Message}");
            errors.Add("(fatal)", null, ex);
            return ExitCodes.Usage;
        }
        finally
        {
            if (!options.NoPause && !options.Quiet)
            {
                ConsoleUi.Pause();
            }
        }
    }

    private static int Execute(AppOptions options, ErrorLog errors)
    {
        if (!File.Exists(options.ListPath))
        {
            ConsoleUi.Error($"未找到清单文件：{options.ListPath}");
            ConsoleUi.Line("可用 --list 指定清单路径。");
            return ExitCodes.Usage;
        }

        var list = FileListReader.Read(options.ListPath);
        foreach (var warning in list.Warnings)
        {
            ConsoleUi.Warning(warning);
        }

        if (list.Entries.Count == 0)
        {
            ConsoleUi.Error("清单中没有有效条目。");
            return ExitCodes.Usage;
        }

        DestinationMapper mapper;
        try
        {
            mapper = new DestinationMapper(options.DestinationRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            ConsoleUi.Error($"目标目录无效：{ex.Message}");
            return ExitCodes.Usage;
        }

        ConsoleUi.Line($"清单文件: {options.ListPath}");
        ConsoleUi.Line($"目标目录: {mapper.Root}");
        ConsoleUi.Line($"覆盖策略: {Describe(options.Overwrite)}");
        ConsoleUi.Line();

        errors.Note($"清单文件: {options.ListPath}");
        errors.Note($"目标目录: {mapper.Root}");
        errors.Note($"覆盖策略: {Describe(options.Overwrite)}，dryRun={options.DryRun}，quiet={options.Quiet}，verbose={options.Verbose}");

        var plan = ScanPlanner.Build(list.Entries, mapper);
        errors.Note($"计划: {plan.FileCount} 个文件，{plan.DirectoryCount} 个目录，{Formatting.Size(plan.TotalBytes)}");

        foreach (var diagnostic in plan.Diagnostics)
        {
            if (diagnostic.Severity == GlobSeverity.Error)
            {
                ConsoleUi.Error($"  {diagnostic.Pattern}: {diagnostic.Message}");
            }
            else
            {
                ConsoleUi.Warning($"  {diagnostic.Pattern}: {diagnostic.Message}");
            }
        }

        if (plan.Conflicts.Count > 0)
        {
            PrintConflicts(plan, errors);
            return ExitCodes.Usage;
        }

        ConsoleUi.Line(
            $"计划: {plan.FileCount} 个文件，{plan.DirectoryCount} 个目录（空目录 {plan.EmptyDirectoryCount}），共 {Formatting.Size(plan.TotalBytes)}");

        if (plan.Jobs.Count == 0)
        {
            ConsoleUi.Error("没有可复制的项（通配符不会回退复制父目录）。");
            return ExitCodes.Usage;
        }

        if (!CheckFreeSpace(plan, mapper.Root))
        {
            return ExitCodes.Usage;
        }

        if (options.DryRun)
        {
            PrintDryRun(plan, options);
            return plan.HasErrors ? ExitCodes.Failures : ExitCodes.Success;
        }

        var confirmation = Confirm(options, plan);
        if (confirmation == ConfirmationResult.MissingYes)
        {
            return ExitCodes.Usage;
        }

        if (confirmation == ConfirmationResult.Canceled)
        {
            ConsoleUi.Warning("已取消。");
            return ExitCodes.Canceled;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            ConsoleUi.Warning("正在取消，等待当前文件完成...");
            cancellation.Cancel();
        };

        Console.CancelKeyPress += handler;

        try
        {
            using var progress = new ProgressReporter(plan, options.Quiet);
            var engine = new CopyEngine();
            var outcome = engine.Execute(
                plan,
                mapper.Root,
                new CopyExecutionOptions(options.Overwrite, options.Verbose, options.Quiet, options.Atomic),
                progress,
                errors,
                cancellation.Token);

            PrintSummary(outcome, errors, options);

            var failed = errors.Count > 0
                || plan.HasErrors
                || outcome.Failed > 0
                || outcome.DirectoriesFailed > 0;

            return failed ? ExitCodes.Failures : ExitCodes.Success;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static void PrintConflicts(ScanPlan plan, ErrorLog errors)
    {
        ConsoleUi.Error($"发现 {plan.Conflicts.Count} 个目标冲突（不同来源目录映射到同一目标目录），已中止：");

        foreach (var conflict in plan.Conflicts.Take(20))
        {
            ConsoleUi.Line($"  {conflict.DestinationDirectory}");
            ConsoleUi.Line($"    已有: {conflict.ExistingSource}");
            ConsoleUi.Line($"    新增: {conflict.IncomingSource}", ConsoleColor.Gray);
        }

        if (plan.Conflicts.Count > 20)
        {
            ConsoleUi.Dim($"  ... 其余 {plan.Conflicts.Count - 20} 条见日志");
        }

        errors.Note($"目标冲突 {plan.Conflicts.Count} 个，已中止。");
    }

    private static void PrintDryRun(ScanPlan plan, AppOptions options)
    {
        ConsoleUi.Success("dry-run：未写入任何文件。");

        if (!options.Verbose)
        {
            return;
        }

        foreach (var job in plan.Jobs.Take(500))
        {
            var selector = job.AllFiles ? "*" : string.Join(", ", job.Patterns);
            ConsoleUi.Dim(
                $"[目录] {job.SourceDirectory} -> {job.DestinationDirectory}  ({job.FileCount} 个文件，{selector})");
        }

        if (plan.Jobs.Count > 500)
        {
            ConsoleUi.Dim($"... 其余 {plan.Jobs.Count - 500} 个目录已省略");
        }
    }

    private static bool CheckFreeSpace(ScanPlan plan, string destinationRoot)
    {
        try
        {
            var root = Path.GetPathRoot(PathUtil.NormalizeDirectory(destinationRoot));
            if (string.IsNullOrEmpty(root))
            {
                return true;
            }

            var drive = new DriveInfo(root);
            var required = plan.TotalBytes + (plan.TotalBytes / 20);
            if (required > drive.AvailableFreeSpace)
            {
                ConsoleUi.Error(
                    $"目标磁盘可用空间不足：需要约 {Formatting.Size(required)}，可用 {Formatting.Size(drive.AvailableFreeSpace)}。");
                return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // UNC 或无法读取容量的路径：跳过预检，由复制阶段报告真实错误。
        }

        return true;
    }

    private static ConfirmationResult Confirm(AppOptions options, ScanPlan plan)
    {
        var needsConfirmation = plan.FileCount >= options.ConfirmFileThreshold
            || plan.TotalBytes >= options.ConfirmByteThreshold;

        if (!needsConfirmation || options.AssumeYes)
        {
            return ConfirmationResult.Proceed;
        }

        if (Console.IsInputRedirected)
        {
            ConsoleUi.Error("文件数或数据量超过确认阈值，但标准输入已重定向；请加 --yes。");
            return ConfirmationResult.MissingYes;
        }

        ConsoleUi.Warning(
            $"即将复制 {plan.FileCount} 个文件，共 {Formatting.Size(plan.TotalBytes)}。");
        ConsoleUi.Line("按 Enter 继续，其他任意键取消...");
        return Console.ReadKey(intercept: true).Key == ConsoleKey.Enter
            ? ConfirmationResult.Proceed
            : ConfirmationResult.Canceled;
    }

    private static void PrintSummary(CopyOutcome outcome, ErrorLog errors, AppOptions options)
    {
        ConsoleUi.Line();
        ConsoleUi.Line("===== 复制结果 =====");
        ConsoleUi.Line($"复制文件: {outcome.Copied}");
        ConsoleUi.Line($"跳过文件: {outcome.Skipped}");
        ConsoleUi.Line($"失败文件: {outcome.Failed}");
        ConsoleUi.Line($"创建目录: {outcome.DirectoriesCreated}（空目录 {outcome.EmptyDirectoriesCreated}）");
        ConsoleUi.Line($"目录失败: {outcome.DirectoriesFailed}");
        ConsoleUi.Line($"数据量: {Formatting.Size(outcome.BytesCopied)}");
        ConsoleUi.Line($"耗时: {Formatting.Duration(outcome.Elapsed)}");

        var seconds = Math.Max(outcome.Elapsed.TotalSeconds, 0.001);
        ConsoleUi.Line($"平均速度: {outcome.Copied / seconds:0} 个/s，{Formatting.Size((long)(outcome.BytesCopied / seconds))}/s");

        errors.Note(
            $"结果: 复制={outcome.Copied} 跳过={outcome.Skipped} 失败={outcome.Failed} 目录新建={outcome.DirectoriesCreated} 目录失败={outcome.DirectoriesFailed} 用时={Formatting.Duration(outcome.Elapsed)}");

        if (errors.Count > 0)
        {
            ConsoleUi.Line();
            ConsoleUi.Error($"===== 失败项（{errors.Count}）=====");

            foreach (var error in errors.Items.Take(30))
            {
                ConsoleUi.Line($"{error.Source} -> {error.Destination ?? "(无)"}", ConsoleColor.Red);
                ConsoleUi.Line($"  {error.Kind}: {error.Message}", ConsoleColor.DarkRed);
            }

            if (errors.NotShown > 0)
            {
                ConsoleUi.Dim($"... 其余 {errors.NotShown} 条见日志");
            }
        }

        if (!options.LogDisabled && options.LogPath is not null)
        {
            ConsoleUi.Line();
            ConsoleUi.Dim($"日志: {options.LogPath}");
        }
    }

    private static string Describe(OverwritePolicy policy) => policy switch
    {
        OverwritePolicy.Always => "always（总是覆盖）",
        OverwritePolicy.Never => "never（目标存在则跳过）",
        OverwritePolicy.Newer => "newer（目标不旧于源则跳过）",
        _ => policy.ToString(),
    };

    private static string GetVersion()
    {
        var assembly = typeof(App).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = assembly.GetName().Version?.ToString(3) ?? "2.0.0";
        return string.IsNullOrWhiteSpace(informational)
            ? $"FileCopier {version}"
            : $"FileCopier {informational}";
    }

    private static class ExitCodes
    {
        public const int Success = 0;
        public const int Failures = 1;
        public const int Usage = 2;
        public const int Canceled = 130;
    }

    private enum ConfirmationResult
    {
        Proceed,
        Canceled,
        MissingYes,
    }
}
