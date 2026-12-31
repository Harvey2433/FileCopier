using FileCopier.Core;

namespace FileCopier.Cli;

public sealed record CliParseResult(AppOptions? Options, string? Error);

public static class CliParser
{
    public const string Usage = """
        用法:
          FileCopier.exe [选项]

        默认行为:
          读取 exe 同目录的 file.txt，把其中列出的文件/目录复制到 exe 同目录，
          并保留卷根之后的相对路径。

        选项:
          -l, --list <path>       清单文件（默认 <exe目录>\file.txt）
          -d, --dest <dir>        目标根目录（默认 <exe目录>）
              --overwrite <mode>  always | never | newer（默认 always）
              --dry-run           只预览复制计划，仅在指定 --log 时写日志
              --atomic            所有文件都先写临时文件再原子替换（更慢，最安全）
              --batch             批处理模式：不逐文件输出、不等待 Enter（仍打印摘要）
          -y, --yes               跳过大量文件/空间的确认
          -q, --quiet             只输出警告、错误和最终摘要
              --verbose           额外输出被跳过的文件（已复制文件默认输出）
              --no-color          禁用颜色
              --pause             结束后等待 Enter（交互式默认行为）
              --no-pause          结束后不等待 Enter
              --log <path>        日志文件（默认 <exe目录>\FileCopier.log）
              --no-log            不写日志
          -h, --help              显示帮助
          -V, --version           显示版本

        路径规则:
          * 和 ? 按路径段匹配；单独的 ** 段表示任意层目录。
          通配符没有匹配时不会回退复制父目录。
          以 # 或 ; 开头的行是注释；文件地址两端的引号会被去掉。

        退出码:
          0 成功    1 有失败项    2 参数/清单/计划错误    130 已取消
        """;

    public static CliParseResult Parse(string[] args)
    {
        string? list = null;
        string? dest = null;
        string? log = null;
        var overwrite = OverwritePolicy.Always;
        var dryRun = false;
        var assumeYes = false;
        var quiet = false;
        var verbose = false;
        var noColor = false;
        var noPause = false;
        var noLog = false;
        var atomic = false;
        var batch = false;
        var showHelp = false;
        var showVersion = false;

        for (var index = 0; index < args.Length; index++)
        {
            var raw = args[index];
            if (raw.Length == 0)
            {
                continue;
            }

            var name = raw;
            string? inline = null;
            var equals = raw.IndexOf('=');
            if (raw.StartsWith("--", StringComparison.Ordinal) && equals > 2)
            {
                name = raw[..equals];
                inline = raw[(equals + 1)..];
            }

            switch (name)
            {
                case "-h" or "--help":
                    showHelp = true;
                    break;

                case "-V" or "--version":
                    showVersion = true;
                    break;

                case "-l" or "--list":
                    if (!TryTakeValue(args, ref index, inline, name, out var listValue, out var listError))
                    {
                        return Fail(listError);
                    }

                    list = listValue;
                    break;

                case "-d" or "--dest":
                    if (!TryTakeValue(args, ref index, inline, name, out var destValue, out var destError))
                    {
                        return Fail(destError);
                    }

                    dest = destValue;
                    break;

                case "--overwrite":
                    if (!TryTakeValue(args, ref index, inline, name, out var overwriteValue, out var overwriteError))
                    {
                        return Fail(overwriteError);
                    }

                    var mode = overwriteValue.ToLowerInvariant();
                    if (mode is "always")
                    {
                        overwrite = OverwritePolicy.Always;
                    }
                    else if (mode is "never")
                    {
                        overwrite = OverwritePolicy.Never;
                    }
                    else if (mode is "newer")
                    {
                        overwrite = OverwritePolicy.Newer;
                    }
                    else
                    {
                        return Fail($"--overwrite 只接受 always、never、newer，收到：{overwriteValue}");
                    }

                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "--atomic":
                    atomic = true;
                    break;

                case "--batch":
                    batch = true;
                    assumeYes = true;
                    noPause = true;
                    break;

                case "-y" or "--yes":
                    assumeYes = true;
                    break;

                case "-q" or "--quiet":
                    quiet = true;
                    break;

                case "--verbose":
                    verbose = true;
                    break;

                case "--no-color":
                    noColor = true;
                    break;

                case "--pause":
                    noPause = false;
                    break;

                case "--no-pause":
                    noPause = true;
                    break;

                case "--log":
                    if (!TryTakeValue(args, ref index, inline, name, out var logValue, out var logError))
                    {
                        return Fail(logError);
                    }

                    log = logValue;
                    break;

                case "--no-log":
                    noLog = true;
                    break;

                default:
                    return Fail($"未知参数：{raw}（使用 --help 查看用法）");
            }
        }

        if (showHelp || showVersion)
        {
            return new CliParseResult(
                new AppOptions { ShowHelp = showHelp, ShowVersion = showVersion },
                null);
        }

        if (quiet && verbose)
        {
            return Fail("--quiet 与 --verbose 不能同时使用。");
        }

        if (noLog && log is not null)
        {
            return Fail("--log 与 --no-log 不能同时使用。");
        }

        string listPath;
        string destPath;
        string? logPath;
        var listSpecified = list is not null;
        var logDisabled = noLog || (dryRun && log is null);
        try
        {
            listPath = listSpecified
                ? Path.GetFullPath(list!)
                : FindDefaultListPath();
            destPath = dest is null
                ? Path.GetFullPath(AppContext.BaseDirectory)
                : Path.GetFullPath(dest);
            logPath = logDisabled
                ? null
                : log is null
                    ? Path.Combine(AppContext.BaseDirectory, "FileCopier.log")
                    : Path.GetFullPath(log);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return Fail($"路径参数无效：{ex.Message}");
        }

        if (File.Exists(destPath))
        {
            return Fail($"--dest 指向的是一个文件而不是目录：{destPath}");
        }

        var options = new AppOptions
        {
            ListPath = listPath,
            ListPathWasSpecified = listSpecified,
            DestinationRoot = destPath,
            Overwrite = overwrite,
            DryRun = dryRun,
            AssumeYes = assumeYes,
            Quiet = quiet,
            Verbose = verbose,
            NoColor = noColor,
            NoPause = noPause,
            Batch = batch,
            Atomic = atomic,
            LogDisabled = logDisabled,
            LogPath = logPath,
        };

        return new CliParseResult(options, null);
    }

    private static string FindDefaultListPath()
    {
        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        var currentDirectory = Path.GetFullPath(Environment.CurrentDirectory);
        var baseWithoutSeparator = baseDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(baseWithoutSeparator);

        var candidates = new List<string>(3)
        {
            Path.Combine(baseDirectory, "file.txt"),
            Path.Combine(currentDirectory, "file.txt"),
        };

        if (!string.IsNullOrEmpty(parent))
        {
            candidates.Add(Path.Combine(parent, "file.txt"));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate))
            {
                continue;
            }

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(baseDirectory, "file.txt");
    }

    private static bool TryTakeValue(
        string[] args,
        ref int index,
        string? inline,
        string name,
        out string value,
        out string error)
    {
        if (inline is { Length: > 0 })
        {
            value = inline;
            error = string.Empty;
            return true;
        }

        if (index + 1 < args.Length && !args[index + 1].StartsWith('-'))
        {
            index++;
            value = args[index];
            error = string.Empty;
            return true;
        }

        value = string.Empty;
        error = $"{name} 缺少参数值。";
        return false;
    }

    private static CliParseResult Fail(string message) => new(null, message);
}
