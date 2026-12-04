using System.Diagnostics;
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

        if (!options.Quiet)
        {
            ConsoleUi.Title("文件复制工具 - 正在初始化 | by Maple Bamboo Team");
            ConsoleUi.Line("=== 文件复制程序准备就绪 ===", ConsoleColor.Cyan);
            ConsoleUi.Line();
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
            if (!options.NoPause && !options.Quiet && !options.Batch)
            {
                ConsoleUi.Pause("按下回车以退出");
            }
        }
    }

    private static int Execute(AppOptions options, ErrorLog errors)
    {
        var list = LoadOrCreateList(options, errors);
        if (list is null)
        {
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

        if (!options.Quiet)
        {
            ConsoleUi.Title("文件复制工具 - 正在扫描 | by Maple Bamboo Team");
            ConsoleUi.Line("正在扫描文件...");
        }

        errors.Note($"清单文件: {options.ListPath}");
        errors.Note($"目标目录: {mapper.Root}");
        errors.Note($"覆盖策略: {Describe(options.Overwrite)}，dryRun={options.DryRun}，quiet={options.Quiet}，verbose={options.Verbose}，batch={options.Batch}");

        var plan = ScanPlanner.Build(list.Entries, mapper);
        errors.Note($"计划: {plan.FileCount} 个文件，{plan.DirectoryCount} 个目录，{Formatting.Size(plan.TotalBytes)}");

        if (!options.Quiet)
        {
            ConsoleUi.Title($"文件复制工具 - 准备就绪 | 总文件: {plan.FileCount} | by Maple Bamboo Team");
            ConsoleUi.Line();
            ConsoleUi.Line(
                $"扫描完成: {plan.FileCount} 个文件，{plan.DirectoryCount} 个目录（空目录 {plan.EmptyDirectoryCount}），共 {Formatting.Size(plan.TotalBytes)}",
                ConsoleColor.Cyan);
            ConsoleUi.Line($"清单文件: {options.ListPath}");
            ConsoleUi.Line($"目标目录: {mapper.Root}");
            ConsoleUi.Line($"覆盖策略: {Describe(options.Overwrite)}");
            ConsoleUi.Line();
        }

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

        var confirmation = ConfirmStart(options, plan);
        if (confirmation == ConfirmationResult.MissingYes)
        {
            return ExitCodes.Usage;
        }

        if (confirmation == ConfirmationResult.Canceled)
        {
            ConsoleUi.Warning("已取消。");
            return ExitCodes.Canceled;
        }

        if (!options.Quiet)
        {
            ConsoleUi.Line();
            ConsoleUi.Line("开始复制", ConsoleColor.Cyan);
            ConsoleUi.Line();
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
            var showPerFile = options.Verbose || (!options.Quiet && !options.Batch);
            var inlineProgress = !options.Quiet && !showPerFile;

            using var progress = new ProgressReporter(plan, options.Quiet, inlineProgress);
            var engine = new CopyEngine();
            var outcome = engine.Execute(
                plan,
                mapper.Root,
                new CopyExecutionOptions(
                    options.Overwrite,
                    showPerFile,
                    options.Quiet,
                    options.Atomic,
                    options.Verbose),
                progress,
                errors,
                cancellation.Token);

            PrintSummary(outcome, errors, options, plan, list.Entries.Count, mapper.Root);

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

    private static FileList? LoadOrCreateList(AppOptions options, ErrorLog errors)
    {
        var path = options.ListPath;

        if (!File.Exists(path))
        {
            if (options.ListPathWasSpecified)
            {
                ConsoleUi.Error($"未找到清单文件：{path}");
                ConsoleUi.Line("可用 --list 指定清单路径。");
                return null;
            }

            if (!TryWriteTemplate(path))
            {
                ConsoleUi.Error($"未找到清单文件，且无法生成模板：{path}");
                return null;
            }

            ConsoleUi.Warning($"未找到清单文件，已生成模板：{path}");
            errors.Note($"生成清单模板: {path}");
        }

        var list = TryReadList(path);
        if (list is null)
        {
            return null;
        }

        if (list.Entries.Count > 0)
        {
            PrintListWarnings(list);
            return list;
        }

        ConsoleUi.Error($"清单中没有有效条目：{path}");
        ConsoleUi.Line("请在文件中写入至少一个完全限定路径（每行一个），或使用 --list 指定其他清单。");

        if (!CanOpenEditor(options))
        {
            return null;
        }

        ConsoleUi.Warning("正在打开记事本，请填写清单后保存并关闭记事本...");
        if (!OpenEditor(path))
        {
            return null;
        }

        list = TryReadList(path);
        if (list is null)
        {
            return null;
        }

        if (list.Entries.Count == 0)
        {
            ConsoleUi.Error("清单仍为空，已退出。");
            return null;
        }

        PrintListWarnings(list);
        return list;
    }

    private static FileList? TryReadList(string path)
    {
        try
        {
            return FileListReader.Read(path);
        }
        catch (FileListException ex)
        {
            ConsoleUi.Error(ex.Message);
            return null;
        }
    }

    private static void PrintListWarnings(FileList list)
    {
        foreach (var warning in list.Warnings)
        {
            ConsoleUi.Warning(warning);
        }
    }

    private static bool CanOpenEditor(AppOptions options) =>
        !options.Quiet
        && !options.Batch
        && !Console.IsInputRedirected
        && !Console.IsOutputRedirected;

    private static bool OpenEditor(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });

            if (process is null)
            {
                return false;
            }

            process.WaitForExit();
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ConsoleUi.Warning($"无法打开记事本：{ex.Message}");
            ConsoleUi.Line($"请手动编辑：{path}");
            return false;
        }
    }

    private static bool TryWriteTemplate(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return true;
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, FileListTemplate);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ConsoleUi.Warning($"无法生成模板：{ex.Message}");
            return false;
        }
    }

    private const string FileListTemplate = """
        # 文件复制工具清单
        # 每行一个完全限定路径（绝对路径），支持文件、目录和通配符。
        # 空行、以 # 或 ; 开头的行会被忽略；路径两端的引号会被去掉。
        #
        # 示例（把下面几行前面的 # 去掉并改成你的路径）：
        # E:\Data\*.txt
        # E:\Projects\**\*.dll
        # \\server\share\logs\*.err
        # D:\Photos\2024
        """;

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
        ConsoleUi.Success("dry-run: 未写入任何文件。");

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

    private static ConfirmationResult ConfirmStart(AppOptions options, ScanPlan plan)
    {
        if (options.AssumeYes || options.Batch)
        {
            return ConfirmationResult.Proceed;
        }

        if (Console.IsInputRedirected)
        {
            var needsConfirmation = plan.FileCount >= options.ConfirmFileThreshold
                || plan.TotalBytes >= options.ConfirmByteThreshold;

            if (needsConfirmation)
            {
                ConsoleUi.Error("文件数或数据量超过确认阈值，但标准输入已重定向；请加 --yes。");
                return ConfirmationResult.MissingYes;
            }

            return ConfirmationResult.Proceed;
        }

        if (options.Quiet)
        {
            return ConfirmationResult.Proceed;
        }

        ConsoleUi.Line();
        ConsoleUi.Warning($"即将复制 {plan.FileCount} 个文件，共 {Formatting.Size(plan.TotalBytes)}。");
        ConsoleUi.Line("按 Enter 开始复制，Esc 取消...");

        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    return ConfirmationResult.Proceed;
                }

                if (key.Key == ConsoleKey.Escape)
                {
                    return ConfirmationResult.Canceled;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // 没有可读控制台时直接开始，避免在宿主环境里卡住。
            return ConfirmationResult.Proceed;
        }
    }

    private static void PrintSummary(
        CopyOutcome outcome,
        ErrorLog errors,
        AppOptions options,
        ScanPlan plan,
        int listEntries,
        string destinationRoot)
    {
        ConsoleUi.Line();
        ConsoleUi.Line("===== 复制结果 =====", ConsoleColor.Cyan);
        ConsoleUi.Line($"复制文件总数: {outcome.Copied}");
        ConsoleUi.Line($"跳过文件总数: {outcome.Skipped}");
        ConsoleUi.Line($"失败文件总数: {outcome.Failed}");
        ConsoleUi.Line($"创建目录总数: {outcome.DirectoriesCreated}（空目录 {outcome.EmptyDirectoriesCreated}）");
        ConsoleUi.Line($"目录失败总数: {outcome.DirectoriesFailed}");
        ConsoleUi.Line($"总耗时: {Formatting.Duration(outcome.Elapsed)}");
        ConsoleUi.Line($"总文件大小: {Formatting.Size(outcome.BytesCopied)}");

        var seconds = Math.Max(outcome.Elapsed.TotalSeconds, 0.001);

        ConsoleUi.Line();
        ConsoleUi.Line("===== 处理统计 =====", ConsoleColor.Cyan);
        ConsoleUi.Line($"清单条目数: {listEntries}");
        ConsoleUi.Line($"计划文件数: {plan.FileCount}");
        ConsoleUi.Line($"计划目录数: {plan.DirectoryCount}");
        ConsoleUi.Line($"平均速度: {outcome.Copied / seconds:0} 个/s，{Formatting.Size((long)(outcome.BytesCopied / seconds))}/s");
        ConsoleUi.Line($"目标目录: {destinationRoot}");

        errors.Note(
            $"结果: 复制={outcome.Copied} 跳过={outcome.Skipped} 失败={outcome.Failed} 目录新建={outcome.DirectoriesCreated} 目录失败={outcome.DirectoriesFailed} 用时={Formatting.Duration(outcome.Elapsed)}");

        if (errors.Count > 0)
        {
            ConsoleUi.Line();
            ConsoleUi.Line("===== 异常统计 =====", ConsoleColor.Cyan);
            ConsoleUi.Line($"共发现 {errors.Count} 个错误发生在处理过程中：", ConsoleColor.Yellow);
            ConsoleUi.Line();
            ConsoleUi.Line("===== 错误日志 =====", ConsoleColor.Cyan);

            var index = 1;
            foreach (var error in errors.Items.Take(30))
            {
                ConsoleUi.Line($"[错误 #{index++}]", ConsoleColor.Red);
                ConsoleUi.Line($"├ 完整路径: {error.Source}");
                if (error.Destination is not null)
                {
                    ConsoleUi.Line($"├ 目标路径: {error.Destination}");
                }

                ConsoleUi.Line($"└ 错误原因: {error.Message}（{error.Kind}）");
                ConsoleUi.Line(new string('─', 60), ConsoleColor.DarkGray);
            }

            if (errors.NotShown > 0)
            {
                ConsoleUi.Dim($"... 其余 {errors.NotShown} 条见日志");
            }
        }
        else if (plan.HasErrors)
        {
            ConsoleUi.Warning("计划阶段存在错误（见上方诊断），本次结果可能不完整。");
        }
        else
        {
            ConsoleUi.Success("未发现已捕获的异常。");
        }

        if (!options.LogDisabled && options.LogPath is not null)
        {
            ConsoleUi.Line();
            ConsoleUi.Dim($"日志: {options.LogPath}");
        }

        ConsoleUi.Line();
        ConsoleUi.Dim("by Maple Bamboo Team");

        if (!options.Quiet)
        {
            ConsoleUi.Title("文件复制工具 - 运行结束 | by Maple Bamboo Team");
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
        var version = assembly.GetName().Version?.ToString(3) ?? "2.2.0";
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
